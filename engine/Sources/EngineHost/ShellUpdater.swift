import Foundation
import KBCore
import KBEngine

/// The engine's `AppUpdating` on Windows (kb's docs/engine-host.md, Updating MindWheel): the shell does the work, as
/// the Mac's app does it there. It reads the release feed, downloads the setup file, checks its SHA-256 and signature,
/// runs it silently and restarts MindWheel; each step comes back as `platform.update.progress`, which `EngineHost`
/// hands to `engine.appUpdates`, so an update started in the window reaches the phones too.
@MainActor
public final class ShellUpdater: AppUpdating {
    private unowned let shell: ShellServices
    nonisolated public let runningVersion: String?

    public init(shell: ShellServices, runningVersion: String?) {
        self.shell = shell
        self.runningVersion = runningVersion
    }

    public func checkForUpdate() async throws -> AppUpdateCheck {
        let r = try await shell.call("platform.update.check", timeout: 60)
        return Self.check(r, running: runningVersion)
    }

    public func installUpdate(version: String, progress: @escaping @MainActor (AppUpdateProgress) -> Void) {
        Task { [weak self] in
            guard let self else { return }
            do {
                _ = try await self.shell.call("platform.update.install", ["version": .string(version)])
            } catch let e as RemoteError {
                progress(AppUpdateProgress(version: version, phase: .failed, message: e.message))
            } catch {
                progress(AppUpdateProgress(version: version, phase: .failed, message: error.localizedDescription))
            }
        }
    }

    /// The shell's answer to `platform.update.check` as the engine wants it.
    nonisolated static func check(_ r: JSONValue, running: String?) -> AppUpdateCheck {
        let latest: ReleaseFeed.Release? = r["latest"]?["version"]?.string.map { version in
            let notes: [String]
            if case .array(let list)? = r["latest"]?["notes"] { notes = list.compactMap(\.string) } else { notes = [] }
            return ReleaseFeed.Release(version: version, beta: r["latest"]?["beta"]?.bool ?? false, title: r["latest"]?["title"]?.string, notes: notes)
        }
        return AppUpdateCheck(running: r["running"]?.string ?? running, latest: latest, canInstall: r["canInstall"]?.bool ?? false,
                              reason: r["reason"]?.string)
    }

    /// A `platform.update.progress` event's data; nil when it isn't one.
    nonisolated static func progress(_ data: JSONValue) -> AppUpdateProgress? {
        guard let version = data["version"]?.string, !version.isEmpty,
              let phase = data["phase"]?.string.flatMap(AppUpdatePhase.init(rawValue:)) else { return nil }
        let fraction: Double?
        if case .number(let f)? = data["fraction"] { fraction = f } else { fraction = nil }
        return AppUpdateProgress(version: version, phase: phase, fraction: fraction, message: data["message"]?.string ?? "")
    }
}
