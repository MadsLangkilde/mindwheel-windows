import Foundation

/// RFC 6455 frames and the opening handshake: just what a loopback server for one desktop shell (and the phones it
/// forwards) needs. Text, binary, ping/pong and close; fragmented messages are joined.
public enum WebSocketOpcode: UInt8, Sendable {
    case continuation = 0x0, text = 0x1, binary = 0x2, close = 0x8, ping = 0x9, pong = 0xA

    var isControl: Bool { rawValue & 0x8 != 0 }
}

public struct WebSocketFrame: Equatable, Sendable {
    public var fin: Bool
    public var opcode: WebSocketOpcode
    public var payload: [UInt8]

    public init(fin: Bool = true, opcode: WebSocketOpcode, payload: [UInt8]) {
        self.fin = fin
        self.opcode = opcode
        self.payload = payload
    }

    /// The frame's bytes. Clients must mask (`mask` 4 random bytes); servers must not.
    public func encoded(mask: [UInt8]? = nil) -> [UInt8] {
        var out: [UInt8] = [(fin ? 0x80 : 0) | opcode.rawValue]
        let maskBit: UInt8 = mask == nil ? 0 : 0x80
        let n = payload.count
        if n < 126 {
            out.append(maskBit | UInt8(n))
        } else if n <= 0xFFFF {
            out.append(maskBit | 126)
            out += [UInt8(n >> 8), UInt8(n & 0xFF)]
        } else {
            out.append(maskBit | 127)
            for i in (0..<8).reversed() { out.append(UInt8((UInt64(n) >> (UInt64(i) * 8)) & 0xFF)) }
        }
        if let mask {
            out += mask
            out += payload.enumerated().map { $0.element ^ mask[$0.offset % 4] }
        } else {
            out += payload
        }
        return out
    }

    public enum ParseError: Error, Equatable {
        case tooBig
        case unmasked
        case badOpcode(UInt8)
        case badControl
    }

    /// Parses one frame from the start of `buffer`: the frame and how many bytes it took, nil when more bytes are
    /// needed. `requireMask`: a server refuses unmasked client frames.
    public static func parse(_ buffer: [UInt8], requireMask: Bool, maxPayload: Int) throws -> (WebSocketFrame, Int)? {
        guard buffer.count >= 2 else { return nil }
        let b0 = buffer[0], b1 = buffer[1]
        guard let opcode = WebSocketOpcode(rawValue: b0 & 0x0F) else { throw ParseError.badOpcode(b0 & 0x0F) }
        let fin = b0 & 0x80 != 0
        let masked = b1 & 0x80 != 0
        if requireMask && !masked { throw ParseError.unmasked }
        var length = UInt64(b1 & 0x7F)
        var offset = 2
        if length == 126 {
            guard buffer.count >= 4 else { return nil }
            length = UInt64(buffer[2]) << 8 | UInt64(buffer[3])
            offset = 4
        } else if length == 127 {
            guard buffer.count >= 10 else { return nil }
            length = buffer[2..<10].reduce(0) { $0 << 8 | UInt64($1) }
            offset = 10
        }
        if opcode.isControl && (length > 125 || !fin) { throw ParseError.badControl }
        guard length <= UInt64(maxPayload) else { throw ParseError.tooBig }
        var mask: [UInt8] = []
        if masked {
            guard buffer.count >= offset + 4 else { return nil }
            mask = Array(buffer[offset..<offset + 4])
            offset += 4
        }
        let end = offset + Int(length)
        guard buffer.count >= end else { return nil }
        var payload = Array(buffer[offset..<end])
        if masked { for i in payload.indices { payload[i] ^= mask[i % 4] } }
        return (WebSocketFrame(fin: fin, opcode: opcode, payload: payload), end)
    }
}

/// The HTTP request that opens a WebSocket: its path and headers (names lower case).
public struct WebSocketRequest: Sendable, Equatable {
    public var path: String
    public var headers: [String: String]

    public init(path: String, headers: [String: String]) {
        self.path = path
        self.headers = headers
    }

    /// The `Bearer` token of `Authorization`, if any.
    public var bearer: String? {
        guard let auth = headers["authorization"], auth.lowercased().hasPrefix("bearer ") else { return nil }
        return String(auth.dropFirst(7)).trimmingCharacters(in: .whitespaces)
    }

    /// Parses the head of an HTTP request (up to the blank line). nil when it isn't a WebSocket upgrade.
    public static func parse(_ head: String) -> WebSocketRequest? {
        let lines = head.components(separatedBy: "\r\n")
        let first = lines.first?.split(separator: " ") ?? []
        guard first.count >= 3, first[0] == "GET" else { return nil }
        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":") else { continue }
            let name = line[..<colon].trimmingCharacters(in: .whitespaces).lowercased()
            headers[name] = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
        }
        guard headers["upgrade"]?.lowercased() == "websocket", headers["sec-websocket-key"] != nil else { return nil }
        return WebSocketRequest(path: String(first[1]), headers: headers)
    }

    public static func acceptKey(for key: String) -> String {
        let digest = SHA1.hash(Array((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").utf8))
        return Data(digest).base64EncodedString()
    }

    public func switchingProtocols() -> String {
        "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
            + "Sec-WebSocket-Accept: \(Self.acceptKey(for: headers["sec-websocket-key"] ?? ""))\r\n\r\n"
    }

    public static func refusal(_ status: String) -> String {
        "HTTP/1.1 \(status)\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"
    }
}

/// Joins a message's frames and answers what the protocol needs (pong, close). Used by both ends.
struct WebSocketAssembler {
    enum Event: Equatable {
        case text(String)
        case binary([UInt8])
        case ping([UInt8])
        case close
    }

    var requireMask: Bool
    var maxMessage: Int
    private var buffer: [UInt8] = []
    private var message: [UInt8] = []
    private var messageOpcode: WebSocketOpcode?

    init(requireMask: Bool, maxMessage: Int = 64 << 20) {
        self.requireMask = requireMask
        self.maxMessage = maxMessage
    }

    /// Adds bytes read from the socket and returns the complete events in them. Throws on a protocol error.
    mutating func feed(_ bytes: [UInt8]) throws -> [Event] {
        buffer += bytes
        var events: [Event] = []
        while let (frame, used) = try WebSocketFrame.parse(buffer, requireMask: requireMask, maxPayload: maxMessage) {
            buffer.removeFirst(used)
            switch frame.opcode {
            case .ping: events.append(.ping(frame.payload))
            case .pong: break
            case .close: events.append(.close)
            case .text, .binary:
                guard messageOpcode == nil else { throw WebSocketFrame.ParseError.badOpcode(frame.opcode.rawValue) }
                if frame.fin {
                    events.append(Self.event(frame.opcode, frame.payload))
                } else {
                    messageOpcode = frame.opcode
                    message = frame.payload
                }
            case .continuation:
                guard let op = messageOpcode else { throw WebSocketFrame.ParseError.badOpcode(0) }
                message += frame.payload
                guard message.count <= maxMessage else { throw WebSocketFrame.ParseError.tooBig }
                if frame.fin {
                    events.append(Self.event(op, message))
                    message = []
                    messageOpcode = nil
                }
            }
        }
        return events
    }

    private static func event(_ op: WebSocketOpcode, _ payload: [UInt8]) -> Event {
        op == .text ? .text(String(decoding: payload, as: UTF8.self)) : .binary(payload)
    }
}
