import Foundation
import KBEngine
#if os(Windows)
import WinSDK
#endif

#if os(Windows)
/// Secrets in the Windows Credential Manager, as generic credentials with the target `MindWheel/<name>` (kb's
/// docs/engine-host.md). They stay in the engine: never sent to the shell.
public final class CredentialSecretStore: SecretStore, @unchecked Sendable {
    public static let prefix = "MindWheel/"

    public init() {}

    private static func target(_ name: String) -> [WCHAR] { Array((prefix + name).utf16) + [0] }

    public func secret(_ name: String) -> String? {
        var target = Self.target(name)
        var found: PCREDENTIALW?
        guard CredReadW(&target, DWORD(CRED_TYPE_GENERIC), 0, &found), let cred = found else { return nil }
        defer { CredFree(cred) }
        let size = Int(cred.pointee.CredentialBlobSize)
        guard size > 0, let blob = cred.pointee.CredentialBlob else { return nil }
        return String(decoding: UnsafeBufferPointer(start: blob, count: size), as: UTF8.self)
    }

    public func setSecret(_ value: String?, name: String) {
        var target = Self.target(name)
        guard let value, !value.isEmpty else {
            _ = CredDeleteW(&target, DWORD(CRED_TYPE_GENERIC), 0)
            return
        }
        var bytes = Array(value.utf8)
        var user = Array("MindWheel".utf16) + [0]
        target.withUnsafeMutableBufferPointer { t in
            user.withUnsafeMutableBufferPointer { u in
                bytes.withUnsafeMutableBufferPointer { b in
                    var cred = CREDENTIALW()
                    cred.Type = DWORD(CRED_TYPE_GENERIC)
                    cred.TargetName = t.baseAddress
                    cred.UserName = u.baseAddress
                    cred.CredentialBlobSize = DWORD(b.count)
                    cred.CredentialBlob = b.baseAddress
                    cred.Persist = DWORD(CRED_PERSIST_LOCAL_MACHINE)
                    _ = CredWriteW(&cred, 0)
                }
            }
        }
    }

    public func hasSecret(_ name: String) -> Bool { secret(name) != nil }
}
#endif

/// Secrets in a file only the user can read, in the data folder: for running the engine host on macOS and Linux
/// (tests, development). Windows uses `CredentialSecretStore`.
public final class FileSecretStore: SecretStore, @unchecked Sendable {
    private let url: URL
    private let lock = NSLock()

    public init(url: URL) {
        self.url = url
    }

    private func load() -> [String: String] {
        guard let data = try? Data(contentsOf: url) else { return [:] }
        return (try? JSONDecoder().decode([String: String].self, from: data)) ?? [:]
    }

    public func secret(_ name: String) -> String? { lock.withLock { load()[name] } }

    public func setSecret(_ value: String?, name: String) {
        lock.withLock {
            var all = load()
            all[name] = value?.isEmpty == false ? value : nil
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            #if !os(Windows)
            if !FileManager.default.fileExists(atPath: url.path) {
                FileManager.default.createFile(atPath: url.path, contents: nil, attributes: [.posixPermissions: 0o600])
            }
            #endif
            if let data = try? JSONEncoder().encode(all) { try? data.write(to: url) }
        }
    }

    public func hasSecret(_ name: String) -> Bool { secret(name) != nil }
}
