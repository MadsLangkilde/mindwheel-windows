import Foundation
@testable import EngineHost
import Testing

struct SHA1Tests {
    @Test func knownDigests() {
        func hex(_ s: String) -> String { SHA1.hash(Array(s.utf8)).map { String(format: "%02x", $0) }.joined() }
        #expect(hex("") == "da39a3ee5e6b4b0d3255bfef95601890afd80709")
        #expect(hex("abc") == "a9993e364706816aba3e25717850c26c9cd0d89d")
        #expect(hex(String(repeating: "a", count: 1000)) == "291e9a6c66994949b57ba5e650361e98fc36b1ba")
    }

    @Test func acceptKeyMatchesTheRFC() {
        #expect(WebSocketRequest.acceptKey(for: "dGhlIHNhbXBsZSBub25jZQ==") == "s3pPLMBiTxaQ9kYGzzhZRbK+xOo=")
    }
}

struct WebSocketFrameTests {
    @Test func roundTripsEveryLengthMaskedAndNot() throws {
        for n in [0, 5, 125, 126, 1000, 65535, 65536, 200_000] {
            let payload = (0..<n).map { UInt8($0 % 251) }
            for mask in [nil, [UInt8]([1, 2, 3, 4])] {
                let bytes = WebSocketFrame(opcode: .binary, payload: payload).encoded(mask: mask)
                let (frame, used) = try #require(try WebSocketFrame.parse(bytes, requireMask: false, maxPayload: 1 << 20))
                #expect(used == bytes.count)
                #expect(frame.payload == payload)
                #expect(frame.opcode == .binary)
                #expect(try WebSocketFrame.parse(Array(bytes.dropLast()), requireMask: false, maxPayload: 1 << 20) == nil)
            }
        }
    }

    @Test func serverRefusesUnmaskedAndOversizedFrames() {
        let unmasked = WebSocketFrame(opcode: .text, payload: Array("hi".utf8)).encoded()
        #expect(throws: WebSocketFrame.ParseError.unmasked) { try WebSocketFrame.parse(unmasked, requireMask: true, maxPayload: 10) }
        let big = WebSocketFrame(opcode: .text, payload: [UInt8](repeating: 1, count: 100)).encoded(mask: [0, 0, 0, 0])
        #expect(throws: WebSocketFrame.ParseError.tooBig) { try WebSocketFrame.parse(big, requireMask: true, maxPayload: 10) }
        let longPing = WebSocketFrame(opcode: .ping, payload: [UInt8](repeating: 1, count: 126)).encoded(mask: [0, 0, 0, 0])
        #expect(throws: WebSocketFrame.ParseError.badControl) { try WebSocketFrame.parse(longPing, requireMask: true, maxPayload: 1000) }
    }

    @Test func joinsFragmentsAroundAPing() throws {
        var a = WebSocketAssembler(requireMask: true)
        let m: [UInt8] = [9, 8, 7, 6]
        var bytes = WebSocketFrame(fin: false, opcode: .text, payload: Array("hel".utf8)).encoded(mask: m)
        bytes += WebSocketFrame(opcode: .ping, payload: [1]).encoded(mask: m)
        bytes += WebSocketFrame(fin: true, opcode: .continuation, payload: Array("lo".utf8)).encoded(mask: m)
        bytes += WebSocketFrame(opcode: .close, payload: []).encoded(mask: m)
        // Fed a byte at a time, as a slow socket would.
        var events: [WebSocketAssembler.Event] = []
        for b in bytes { events += try a.feed([b]) }
        #expect(events == [.ping([1]), .text("hello"), .close])
    }

    @Test func parsesTheUpgradeRequest() throws {
        let head = "GET /phone HTTP/1.1\r\nHost: x\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: abc\r\nAuthorization: Bearer t0k\r\n"
        let r = try #require(WebSocketRequest.parse(head))
        #expect(r.path == "/phone")
        #expect(r.bearer == "t0k")
        #expect(WebSocketRequest.parse("GET / HTTP/1.1\r\nHost: x\r\n") == nil)
        #expect(WebSocketRequest.parse("POST / HTTP/1.1\r\nUpgrade: websocket\r\nSec-WebSocket-Key: a\r\n") == nil)
    }
}

@Suite(.serialized)
struct WebSocketServerTests {
    final class Echo: @unchecked Sendable {
        let server = WebSocketServer()
        let lock = NSLock()
        var closedOnServer = 0

        init() throws {
            server.shouldAccept = { $0.path != "/nope" }
            server.onConnection = { [unowned self] c in
                c.start(onText: { c.sendText("echo:" + $0) }, onBinary: { c.sendBinary($0 + Data([0xFF])) },
                        onClose: { [unowned self] in self.lock.withLock { self.closedOnServer += 1 } })
            }
            try server.start()
        }
    }

    @Test func bothSidesSeeTheClose() async throws {
        let echo = try Echo()
        defer { echo.server.stop() }
        #expect(echo.server.port > 0)
        let first = try TestClient(port: echo.server.port)
        let second = try TestClient(port: echo.server.port)
        first.close()
        try await first.waitClosed()
        second.close()
        try await second.waitClosed()
        let deadline = Date().addingTimeInterval(5)
        while echo.lock.withLock({ echo.closedOnServer }) < 2, Date() < deadline { try await Task.sleep(nanoseconds: 20_000_000) }
        #expect(echo.lock.withLock { echo.closedOnServer } == 2)
    }

    @Test func echoRoundTrip() async throws {
        let echo = try Echo()
        defer { echo.server.stop() }
        let conn = try WebSocketClient.connect(port: echo.server.port)
        let box = Box()
        conn.start(onText: { t in box.add(t) }, onBinary: { d in box.add("bin:\(Array(d))") }, onClose: {})
        conn.sendText("hello")
        conn.sendBinary(Data([1, 2]))
        conn.sendText(String(repeating: "x", count: 70_000))
        try await box.wait(count: 3)
        #expect(box.items[0] == "echo:hello")
        #expect(box.items[1] == "bin:[1, 2, 255]")
        #expect(box.items[2] == "echo:" + String(repeating: "x", count: 70_000))
        conn.close()
    }

    @Test func refusesPathsItDoesNotServe() throws {
        let echo = try Echo()
        defer { echo.server.stop() }
        #expect(throws: (any Error).self) { try WebSocketClient.connect(port: echo.server.port, path: "/nope") }
    }

    @Test func stopsListening() throws {
        let echo = try Echo()
        let port = echo.server.port
        echo.server.stop()
        #expect(throws: (any Error).self) { try WebSocketClient.connect(port: port) }
    }
}

final class Box: @unchecked Sendable {
    private let lock = NSLock()
    private var list: [String] = []

    func add(_ s: String) { lock.withLock { list.append(s) } }

    var items: [String] { lock.withLock { list } }

    func wait(count: Int, timeout: TimeInterval = 5) async throws {
        let deadline = Date().addingTimeInterval(timeout)
        while items.count < count {
            guard Date() < deadline else { throw Timeout(what: "\(count) messages") }
            try await Task.sleep(nanoseconds: 10_000_000)
        }
    }
}
