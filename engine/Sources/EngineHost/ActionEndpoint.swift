import Foundation
import KBCore
import KBEngine

/// The action layer as an MCP server on 127.0.0.1 for the Claude Code sessions the engine starts (the voice brain,
/// the assistant): plain HTTP POST `/mcp` with a bearer token made at start, answered by `MCPHTTP` like the Mac's
/// `LocalActionServer`.
@MainActor
public final class LoopbackActionEndpoint: ActionEndpoint {
    public let token = EngineFile.newToken()
    private let mcp: MCPActions
    private var listener: TCPSocket?
    public private(set) var port: UInt16?

    public init(layer: ActionLayer) {
        mcp = MCPActions(layer: layer, channel: .model)
    }

    public func start() throws {
        guard listener == nil else { return }
        let l = try TCPSocket.listen(port: 0)
        listener = l
        port = l.localPort
        let thread = Thread { [weak self] in
            while let socket = l.accept() {
                guard let self else { socket.close(); return }
                let t = Thread { self.serve(socket) }
                t.start()
            }
        }
        thread.name = "LoopbackActionEndpoint.accept"
        thread.start()
    }

    public func stop() {
        guard let l = listener, let port else { return }
        listener = nil
        self.port = nil
        l.close()
        (try? TCPSocket.connect(port: port))?.close()
    }

    public func mcpConfig() async -> String? {
        if listener == nil { try? start() }
        return port.map { MCPActions.config(port: Int($0), token: token) }
    }

    /// One connection's requests, answered in order on the main actor.
    private nonisolated func serve(_ socket: TCPSocket) {
        var buffer = Data()
        while true {
            let chunk = socket.read()
            if chunk.isEmpty { break }
            buffer.append(contentsOf: chunk)
            while let request = HTTPRequest.take(from: &buffer) {
                let done = DispatchSemaphore(value: 0)
                let box = ReplyBox()
                Task { @MainActor [weak self] in
                    if let self { box.data = await MCPHTTP.respond(request, token: self.token, mcp: self.mcp) }
                    done.signal()
                }
                done.wait()
                guard let reply = box.data, socket.write(Array(reply)) else { socket.close(); return }
            }
            if buffer.count > 8 << 20 { break }
        }
        socket.close()
    }
}

private final class ReplyBox: @unchecked Sendable {
    var data: Data?
}
