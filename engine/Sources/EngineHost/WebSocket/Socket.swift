import Foundation
#if os(Windows)
import WinSDK
#elseif canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif

#if os(Windows)
typealias NativeSocket = SOCKET
private let invalidSocket = INVALID_SOCKET
#else
typealias NativeSocket = Int32
private let invalidSocket: Int32 = -1
#endif

public struct SocketError: Error, CustomStringConvertible {
    public let description: String
}

/// A blocking TCP socket on 127.0.0.1: Darwin and Glibc sockets, or Winsock on Windows. Reads happen on one thread
/// per connection; writes may come from any thread.
final class TCPSocket: @unchecked Sendable {
    private let fd: NativeSocket
    private let lock = NSLock()
    private var closed = false

    private init(_ fd: NativeSocket) {
        self.fd = fd
        #if canImport(Darwin)
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))
        #endif
    }

    static func startup() {
        #if os(Windows)
        struct Once { nonisolated(unsafe) static var done = false }
        guard !Once.done else { return }
        var data = WSADATA()
        _ = WSAStartup(WORD(0x0202), &data)
        Once.done = true
        #else
        signal(SIGPIPE, SIG_IGN)
        #endif
    }

    private static func loopback(port: UInt16) -> sockaddr_in {
        var addr = sockaddr_in()
        #if canImport(Darwin)
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        #endif
        addr.sin_family = numericCast(AF_INET)
        addr.sin_port = port.bigEndian
        #if os(Windows)
        addr.sin_addr.S_un.S_addr = UInt32(0x7F00_0001).bigEndian
        #else
        addr.sin_addr.s_addr = UInt32(0x7F00_0001).bigEndian
        #endif
        return addr
    }

    private static func newSocket() throws -> NativeSocket {
        startup()
        #if os(Linux)
        let fd = socket(AF_INET, Int32(SOCK_STREAM.rawValue), 0)
        #else
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        #endif
        guard fd != invalidSocket else { throw SocketError(description: "Couldn't make a socket.") }
        return fd
    }

    /// Listens on 127.0.0.1 only; `port` 0 takes any free one.
    static func listen(port: UInt16) throws -> TCPSocket {
        let fd = try newSocket()
        #if !os(Windows)
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, socklen_t(MemoryLayout<Int32>.size))
        #endif
        var addr = loopback(port: port)
        let bound = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(fd, $0, numericCast(MemoryLayout<sockaddr_in>.size)) }
        }
        guard bound == 0 else {
            close(fd)
            throw SocketError(description: "Port \(port) on 127.0.0.1 is taken.")
        }
        #if os(Windows)
        guard WinSDK.listen(fd, 64) == 0 else { close(fd); throw SocketError(description: "Couldn't listen.") }
        #elseif canImport(Darwin)
        guard Darwin.listen(fd, 64) == 0 else { close(fd); throw SocketError(description: "Couldn't listen.") }
        #else
        guard Glibc.listen(fd, 64) == 0 else { close(fd); throw SocketError(description: "Couldn't listen.") }
        #endif
        return TCPSocket(fd)
    }

    static func connect(port: UInt16) throws -> TCPSocket {
        let fd = try newSocket()
        var addr = loopback(port: port)
        let ok = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                #if os(Windows)
                WinSDK.connect(fd, $0, numericCast(MemoryLayout<sockaddr_in>.size))
                #elseif canImport(Darwin)
                Darwin.connect(fd, $0, numericCast(MemoryLayout<sockaddr_in>.size))
                #else
                Glibc.connect(fd, $0, numericCast(MemoryLayout<sockaddr_in>.size))
                #endif
            }
        }
        guard ok == 0 else {
            close(fd)
            throw SocketError(description: "Nothing listens on 127.0.0.1:\(port).")
        }
        return TCPSocket(fd)
    }

    var localPort: UInt16 {
        var addr = sockaddr_in()
        #if os(Windows)
        var len = Int32(MemoryLayout<sockaddr_in>.size)
        #else
        var len = socklen_t(MemoryLayout<sockaddr_in>.size)
        #endif
        _ = withUnsafeMutablePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(fd, $0, &len) }
        }
        return UInt16(bigEndian: addr.sin_port)
    }

    /// Waits for the next connection; nil once the socket is closed.
    func accept() -> TCPSocket? {
        #if os(Windows)
        let c = WinSDK.accept(fd, nil, nil)
        #elseif canImport(Darwin)
        let c = Darwin.accept(fd, nil, nil)
        #else
        let c = Glibc.accept(fd, nil, nil)
        #endif
        return c == invalidSocket ? nil : TCPSocket(c)
    }

    /// Reads what is there (up to `max` bytes); empty at the end of the stream or on an error.
    func read(max: Int = 65536) -> [UInt8] {
        var buffer = [UInt8](repeating: 0, count: max)
        let n = buffer.withUnsafeMutableBytes { raw -> Int in
            #if os(Windows)
            Int(recv(fd, raw.baseAddress!.assumingMemoryBound(to: CChar.self), Int32(max), 0))
            #else
            recv(fd, raw.baseAddress!, max, 0)
            #endif
        }
        return n > 0 ? Array(buffer.prefix(n)) : []
    }

    /// Writes all of `bytes`; false once the connection is gone.
    @discardableResult
    func write(_ bytes: [UInt8]) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        guard !closed else { return false }
        var sent = 0
        while sent < bytes.count {
            let n = bytes.withUnsafeBytes { raw -> Int in
                let p = raw.baseAddress!.advanced(by: sent)
                #if os(Windows)
                return Int(send(fd, p.assumingMemoryBound(to: CChar.self), Int32(bytes.count - sent), 0))
                #elseif os(Linux)
                return send(fd, p, bytes.count - sent, Int32(MSG_NOSIGNAL))
                #else
                return send(fd, p, bytes.count - sent, 0)
                #endif
            }
            guard n > 0 else { return false }
            sent += n
        }
        return true
    }

    /// Ends the connection both ways and frees the socket; a blocked `read` or `accept` returns.
    func close() {
        lock.lock()
        let was = closed
        closed = true
        lock.unlock()
        guard !was else { return }
        #if os(Windows)
        _ = shutdown(fd, Int32(SD_BOTH))
        #else
        _ = shutdown(fd, Int32(SHUT_RDWR))
        #endif
        Self.close(fd)
    }

    private static func close(_ fd: NativeSocket) {
        #if os(Windows)
        _ = closesocket(fd)
        #elseif canImport(Darwin)
        _ = Darwin.close(fd)
        #else
        _ = Glibc.close(fd)
        #endif
    }
}
