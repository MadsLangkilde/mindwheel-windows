import Foundation
import KBCore
import KBEngine

/// The platform services the desktop shell provides (kb's docs/engine-host.md, "Platform services"): the engine asks
/// with `platform.*` requests, the shell answers and sends events back. Without a shell connected, each service
/// fails with `unavailable` and the engine falls back (no voice on this machine, notifications only to phones).
@MainActor
public final class ShellServices: @preconcurrency SpeechServices, @preconcurrency Notifier, Presenter {
    /// What the engine may ask a shell for; sent in the desktop `hello` answer as `services`.
    public static let services = [
        "platform.speech.start", "platform.speech.stop", "platform.speak", "platform.speak.stop", "platform.voices",
        "platform.audio.capture", "platform.screen.text", "platform.notify", "platform.pickFolder", "platform.open",
        "platform.phones.listen", "platform.phones.stop", "platform.network.addresses",
        "platform.update.check", "platform.update.install",
    ]

    private let remote: RemoteServer
    private var speechEvents: ((SpeechEvent) -> Void)?
    private var speaking: [String: (Bool) -> Void] = [:]
    private var cachedVoices: [SpeechVoice] = []
    /// A toast's action was clicked (`platform.notify.clicked`).
    public var onNotifyClicked: ((String) -> Void)?
    /// Meeting transcription lines while `platform.audio.capture` is on.
    public var onTranscript: ((JSONValue) -> Void)?
    /// The shell saw the network change (`platform.network.changed`).
    public var onNetworkChanged: ((String, Bool) -> Void)?
    /// A step of an update of MindWheel the shell runs (`platform.update.progress`), started by a phone or in the window.
    public var onUpdateProgress: ((AppUpdateProgress) -> Void)?

    public init(remote: RemoteServer) {
        self.remote = remote
    }

    /// The shell that answers: the one that signed in last.
    public var shell: RemoteClient? { remote.desktops.last }

    public var isConnected: Bool { shell != nil }

    /// Asks the shell; `unavailable` when none is connected.
    public func call(_ method: String, _ params: JSONValue = [:], timeout: TimeInterval = 30) async throws -> JSONValue {
        guard let shell else { throw RemoteError.unavailable("MindWheel's window isn't open, so \(method) can't be done now.") }
        return try await remote.request(shell, method, params, timeout: timeout)
    }

    /// Asks without waiting for the answer (speaking, stopping): errors are logged only.
    private func fire(_ method: String, _ params: JSONValue = [:]) {
        Task { [weak self] in
            do { _ = try await self?.call(method, params) } catch { ClaudeChat.log("shell: \(method) failed: \(error.localizedDescription)") }
        }
    }

    /// Events the shell sent; `EngineHost` routes them here.
    public func received(_ name: String, _ data: JSONValue) {
        switch name {
        case "platform.speech.partial": speechEvents?(.partial(data["text"]?.string ?? ""))
        case "platform.speech.final": speechEvents?(.final(data["text"]?.string ?? ""))
        case "platform.speech.level":
            if case .number(let rms)? = data["rms"] { speechEvents?(.level(rms)) }
        case "platform.speech.error": speechEvents?(.error(data["message"]?.string ?? "Speech recognition failed."))
        case "platform.speak.done":
            if let id = data["id"]?.string, let done = speaking.removeValue(forKey: id) { done(data["interrupted"]?.bool ?? false) }
        case "platform.notify.clicked": onNotifyClicked?(data["action"]?.string ?? "")
        case "platform.transcript": onTranscript?(data)
        case "platform.network.changed": onNetworkChanged?(data["key"]?.string ?? "", data["up"]?.bool ?? true)
        case "platform.update.progress": if let p = ShellUpdater.progress(data) { onUpdateProgress?(p) }
        default: break
        }
    }

    /// A shell signed in: read what it offers once, so `voices()` can answer at once.
    public func shellConnected() {
        Task { [weak self] in
            guard let self, let result = try? await self.call("platform.voices"), case .array(let list)? = result["voices"] else { return }
            self.cachedVoices = list.map {
                SpeechVoice(id: $0["id"]?.string ?? "", name: $0["name"]?.string ?? "", language: $0["language"]?.string ?? "",
                            natural: $0["natural"]?.bool ?? false)
            }
        }
    }

    /// The shell left: whatever it was doing for the engine ends.
    public func shellDisconnected() {
        speechEvents?(.error("MindWheel's window closed."))
        speechEvents = nil
        let waiting = speaking
        speaking = [:]
        for done in waiting.values { done(true) }
    }

    // MARK: SpeechServices

    public func startListening(language: String, conversation: Bool, echoCancellation: Bool,
                               events: @escaping (SpeechEvent) -> Void) throws {
        guard isConnected else { throw RemoteError.unavailable("Open MindWheel to talk to it on this PC.") }
        speechEvents = events
        fire("platform.speech.start", ["language": .string(language), "mode": .string(conversation ? "conversation" : "dictation"),
                                       "aec": .bool(echoCancellation)])
    }

    public func stopListening() {
        speechEvents = nil
        if isConnected { fire("platform.speech.stop") }
    }

    public func speak(_ text: String, voice: String?, rate: Double?, done: @escaping (Bool) -> Void) {
        guard isConnected else { done(true); return }
        let id = UUID().uuidString.lowercased()
        speaking[id] = done
        var p: [String: JSONValue] = ["text": .string(text), "id": .string(id)]
        if let voice { p["voice"] = .string(voice) }
        if let rate { p["rate"] = .number(rate) }
        fire("platform.speak", .object(p))
    }

    public func stopSpeaking() {
        if isConnected { fire("platform.speak.stop") }
    }

    public func voices() -> [SpeechVoice] { cachedVoices }

    // MARK: Notifier

    public func notify(title: String, body: String, action: String?) {
        guard isConnected else { return }
        var p: [String: JSONValue] = ["title": .string(title), "body": .string(body)]
        if let action { p["action"] = .string(action) }
        fire("platform.notify", .object(p))
    }

    // MARK: Presenter

    /// Brings the shell to the front on a screen: the `desktop.show` event.
    public func show(screen: String, id: String?) throws {
        guard isConnected else { throw ActionError("Open MindWheel on this PC first.") }
        remote.broadcastDesktop("desktop.show", ["screen": .string(screen), "id": id.map(JSONValue.string) ?? .null])
    }

    // MARK: Other services

    /// `platform.pickFolder`: the folder the user picked, nil when they cancelled.
    public func pickFolder(title: String) async throws -> String? {
        let r = try await call("platform.pickFolder", ["title": .string(title)], timeout: 600)
        return r["cancelled"]?.bool == true ? nil : r["path"]?.string
    }

    /// `platform.open`: a URL or a file in its default app.
    public func open(_ target: String) async throws {
        let isURL = target.contains("://")
        _ = try await call("platform.open", [isURL ? "url" : "path": .string(target)])
    }
}
