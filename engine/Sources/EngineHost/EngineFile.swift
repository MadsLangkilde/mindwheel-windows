import Foundation
import KBCore
#if os(Windows)
import WinSDK
#elseif canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif

/// `engine.json` in the data folder: how the shell finds a running engine (kb's docs/engine-host.md).
public struct EngineFile: Codable, Equatable, Sendable {
    /// The engine-host contract's version; the shell refuses a file with a newer one.
    public static let currentVersion = 1

    public var port: Int
    public var token: String
    public var pid: Int32
    public var version: Int

    public init(port: Int, token: String, pid: Int32 = ProcessInfo.processInfo.processIdentifier, version: Int = EngineFile.currentVersion) {
        self.port = port
        self.token = token
        self.pid = pid
        self.version = version
    }

    public static func url(in folder: URL = AppPaths.data) -> URL { folder.appendingPathComponent("engine.json") }

    /// 32 random bytes as lower-case hex.
    public static func newToken() -> String {
        var rng = SystemRandomNumberGenerator()
        return (0..<32).map { _ in String(format: "%02x", UInt8.random(in: 0...255, using: &rng)) }.joined()
    }

    /// Writes the file readable by the user only (POSIX mode 0600; on Windows `%APPDATA%` is the user's own).
    public func write(to url: URL) throws {
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let enc = JSONEncoder()
        enc.outputFormatting = [.sortedKeys]
        let data = try enc.encode(self)
        let temp = url.deletingLastPathComponent().appendingPathComponent(".engine.json.\(pid)")
        #if os(Windows)
        try data.write(to: temp)
        #else
        FileManager.default.createFile(atPath: temp.path, contents: nil, attributes: [.posixPermissions: 0o600])
        try data.write(to: temp)
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: temp.path)
        #endif
        if FileManager.default.fileExists(atPath: url.path) { try FileManager.default.removeItem(at: url) }
        try FileManager.default.moveItem(at: temp, to: url)
    }

    public static func read(_ url: URL) -> EngineFile? {
        guard let data = try? Data(contentsOf: url) else { return nil }
        return try? JSONDecoder().decode(EngineFile.self, from: data)
    }

    /// Removes the file if it is still this process's.
    public static func remove(_ url: URL, pid: Int32 = ProcessInfo.processInfo.processIdentifier) {
        guard read(url)?.pid == pid else { return }
        try? FileManager.default.removeItem(at: url)
    }
}

/// Whether a process is still running: the shell that started the engine (`--parent`), or the engine in engine.json.
public enum ProcessAlive {
    public static func check(_ pid: Int32) -> Bool {
        guard pid > 0 else { return false }
        #if os(Windows)
        guard let h = OpenProcess(DWORD(SYNCHRONIZE), false, DWORD(pid)) else { return false }
        defer { CloseHandle(h) }
        return WaitForSingleObject(h, 0) == DWORD(WAIT_TIMEOUT)
        #else
        return kill(pid, 0) == 0 || errno == EPERM
        #endif
    }
}
