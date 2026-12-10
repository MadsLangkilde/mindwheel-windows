import Foundation
import KBEngine

/// A plain WebSocket server on 127.0.0.1 (no TLS: only processes of this user's session reach it, and the engine's
/// token keeps them honest). One thread accepts; each connection reads on its own thread.
public final class WebSocketServer: @unchecked Sendable {
    /// Whether to take a connection, from its upgrade request (path, token). Called on the connection's thread.
    public var shouldAccept: (WebSocketRequest) -> Bool = { _ in true }
    /// A connection that finished its handshake. Call `start` on it to receive messages.
    public var onConnection: (WebSocketConnection) -> Void = { _ in }

    private let requestedPort: UInt16
    private var listener: TCPSocket?
    private let lock = NSLock()
    public private(set) var port: UInt16 = 0

    public init(port: UInt16 = 0) {
        requestedPort = port
    }

    public func start() throws {
        let l = try TCPSocket.listen(port: requestedPort)
        lock.withLock {
            listener = l
            port = l.localPort
        }
        let thread = Thread { [weak self] in
            while let socket = l.accept() {
                guard let self else { socket.close(); return }
                let t = Thread { self.handshake(socket) }
                t.start()
            }
        }
        thread.name = "WebSocketServer.accept"
        thread.start()
    }

    public func stop() {
        let l = lock.withLock { () -> TCPSocket? in
            defer { listener = nil }
            return listener
        }
        guard let l else { return }
        l.close()
        // Some systems keep `accept` blocked after close; a last connection wakes it.
        (try? TCPSocket.connect(port: port))?.close()
    }

    private func handshake(_ socket: TCPSocket) {
        guard let (head, rest) = Self.readHead(socket), let request = WebSocketRequest.parse(head) else {
            socket.write(Array(WebSocketRequest.refusal("400 Bad Request").utf8))
            socket.close()
            return
        }
        guard shouldAccept(request) else {
            socket.write(Array(WebSocketRequest.refusal("401 Unauthorized").utf8))
            socket.close()
            return
        }
        guard socket.write(Array(request.switchingProtocols().utf8)) else {
            socket.close()
            return
        }
        onConnection(WebSocketConnection(socket: socket, request: request, leftover: rest, isClient: false))
    }

    /// Reads up to the blank line that ends an HTTP head (16 KB at most): the head and the bytes after it.
    static func readHead(_ socket: TCPSocket) -> (String, [UInt8])? {
        var buffer: [UInt8] = []
        while buffer.count < 16384 {
            let chunk = socket.read(max: 4096)
            if chunk.isEmpty { return nil }
            buffer += chunk
            if buffer.count >= 4, let i = (0...(buffer.count - 4)).first(where: {
                buffer[$0] == 13 && buffer[$0 + 1] == 10 && buffer[$0 + 2] == 13 && buffer[$0 + 3] == 10
            }) {
                return (String(decoding: buffer[..<i], as: UTF8.self), Array(buffer[(i + 4)...]))
            }
        }
        return nil
    }
}

/// One WebSocket, either end. Messages arrive on the connection's own thread once `start` is called.
public final class WebSocketConnection: CompanionConnection, @unchecked Sendable {
    public let request: WebSocketRequest
    private let socket: TCPSocket
    private let isClient: Bool
    private var leftover: [UInt8]
    private let lock = NSLock()
    private var started = false
    private var ended = false
    private var closeSent = false
    private var onClose: (@Sendable () -> Void)?

    init(socket: TCPSocket, request: WebSocketRequest, leftover: [UInt8], isClient: Bool) {
        self.socket = socket
        self.request = request
        self.leftover = leftover
        self.isClient = isClient
    }

    public func start(onText: @escaping @Sendable (String) -> Void, onBinary: @escaping @Sendable (Data) -> Void,
                      onClose: @escaping @Sendable () -> Void) {
        let go = lock.withLock { () -> Bool in
            guard !started else { return false }
            started = true
            self.onClose = onClose
            return !ended
        }
        guard go else { return }
        let thread = Thread { [self] in
            var assembler = WebSocketAssembler(requireMask: !isClient)
            var bytes = leftover
            leftover = []
            loop: while true {
                if !bytes.isEmpty {
                    do {
                        for event in try assembler.feed(bytes) {
                            switch event {
                            case .text(let t): onText(t)
                            case .binary(let b): onBinary(Data(b))
                            case .ping(let p): send(.pong, p)
                            case .close: break loop
                            }
                        }
                    } catch {
                        break loop
                    }
                }
                bytes = socket.read()
                if bytes.isEmpty { break }
            }
            close()
            finish()
        }
        thread.name = "WebSocketConnection.read"
        thread.start()
    }

    public func sendText(_ text: String) { send(.text, Array(text.utf8)) }

    public func sendBinary(_ data: Data) { send(.binary, Array(data)) }

    /// Says goodbye (a close frame) and ends the connection; `onClose` follows.
    public func close() {
        let first = lock.withLock { () -> Bool in
            defer { closeSent = true }
            return !closeSent
        }
        if first { send(.close, [0x03, 0xE8], force: true) }
        socket.close()
        let unstarted = lock.withLock { !started }
        if unstarted { finish() }
    }

    private func send(_ op: WebSocketOpcode, _ payload: [UInt8], force: Bool = false) {
        if !force, lock.withLock({ closeSent }) { return }
        let mask: [UInt8]? = isClient ? (0..<4).map { _ in UInt8.random(in: 0...255) } : nil
        socket.write(WebSocketFrame(opcode: op, payload: payload).encoded(mask: mask))
    }

    private func finish() {
        let callback = lock.withLock { () -> (@Sendable () -> Void)? in
            guard !ended else { return nil }
            ended = true
            defer { onClose = nil }
            return onClose
        }
        callback?()
    }
}

/// The client end: the desktop shell's role, used by the tests and the smoke probe.
public enum WebSocketClient {
    public static func connect(port: UInt16, path: String = "/", headers: [String: String] = [:]) throws -> WebSocketConnection {
        let socket = try TCPSocket.connect(port: port)
        let key = Data((0..<16).map { _ in UInt8.random(in: 0...255) }).base64EncodedString()
        var head = "GET \(path) HTTP/1.1\r\nHost: 127.0.0.1:\(port)\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
            + "Sec-WebSocket-Key: \(key)\r\nSec-WebSocket-Version: 13\r\n"
        for (k, v) in headers.sorted(by: { $0.key < $1.key }) { head += "\(k): \(v)\r\n" }
        socket.write(Array((head + "\r\n").utf8))
        guard let (response, rest) = WebSocketServer.readHead(socket) else {
            socket.close()
            throw SocketError(description: "The server closed the connection.")
        }
        let status = response.components(separatedBy: "\r\n").first ?? ""
        guard status.contains(" 101 "), response.contains(WebSocketRequest.acceptKey(for: key)) else {
            socket.close()
            throw SocketError(description: "The server refused: \(status)")
        }
        return WebSocketConnection(socket: socket, request: WebSocketRequest(path: path, headers: headers), leftover: rest, isClient: true)
    }
}
