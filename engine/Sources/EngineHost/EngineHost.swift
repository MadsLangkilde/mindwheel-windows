import Foundation
import KBCore
import KBEngine
#if os(Windows)
import ucrt
#endif

/// The engine host: one `MindWheelEngine` on a knowledge base, served on a loopback WebSocket to the desktop shell
/// (and to the phones the shell forwards), with `engine.json` saying where. The contract is kb's docs/engine-host.md.
@MainActor
public final class EngineHost {
    /// Preferences the shell can read and change with `settings.get`/`settings.set`.
    public static let backgroundKey = "desktop.keepWorkingInBackground"
    /// How long the engine waits after the last desktop client left before it exits.
    public var idleExit: TimeInterval = 5
    /// How long an engine started by a shell waits for that shell to connect.
    public var firstConnectGrace: TimeInterval = 30

    public let options: HostOptions
    public let engine: MindWheelEngine
    public let shell: ShellServices
    public let phones: ForwardedPhoneTransport
    public let server: WebSocketServer
    /// The MCP endpoint the engine's Claude Code sessions reach the actions through.
    public let actionEndpoint: LoopbackActionEndpoint
    public let token: String
    public let fileURL: URL
    /// Called with the exit status when the engine decides to stop (idle, parent gone). `main` exits the process.
    public var onExit: (Int32) -> Void = { exit($0) }

    private var idleTask: Task<Void, Never>?
    private var parentTask: Task<Void, Never>?
    private var stopped = false
    public private(set) var desktopsSeen = 0

    public init(options: HostOptions) {
        if let data = options.data, !data.isEmpty { Self.setEnvironment("MINDWHEEL_DATA", data) }
        if let claude = options.claude, !claude.isEmpty { Self.setEnvironment("MINDWHEEL_CLAUDE", claude) }
        Self.installPlatformWatcher()
        self.options = options
        token = EngineFile.newToken()
        fileURL = EngineFile.url()
        let phones = ForwardedPhoneTransport()
        self.phones = phones
        let platform = Self.platform(options: options, transport: phones)
        let root = options.root()
        let open = Self.openInstance(root: root)
        engine = MindWheelEngine(rootPath: root.path, rootOverride: root.override, platform: platform,
                                remoteFolder: AppPaths.file("remote"))
        engine.instance = open
        if let data = options.data, !data.isEmpty {
            engine.isolate(in: AppPaths.instanceFolder ?? URL(fileURLWithPath: data, isDirectory: true))
        }
        shell = ShellServices(remote: engine.remote)
        phones.attach(shell)
        engine.platform.presenter = shell
        engine.platform.notifier = shell
        engine.platform.speech = shell
        engine.platform.updater = ShellUpdater(shell: shell, runningVersion: options.appVersion)
        server = WebSocketServer(port: options.port)
        actionEndpoint = LoopbackActionEndpoint(layer: engine.actions)
        engine.platform.actionEndpoint = actionEndpoint
        wire()
    }

    /// The instance the knowledge base is (engine-host.md, Instances): its own data folder for sessions, factories,
    /// the crew, scans and testing, set before anything reads it. The remote identity and phones stay shared.
    static func openInstance(root: (path: String, override: Bool)) -> MindWheelInstance? {
        let list = InstanceList.load()
        let open = root.override ? list.instance(root: KBConfig.rootURL(for: root.path)) : list.open
        if !root.override, !list.isRecorded() { try? list.save() }
        if let open, open.id != MindWheelInstance.mainID {
            let folder = open.dataFolder(in: AppPaths.data)
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            AppPaths.instanceFolder = folder
        }
        return open
    }

    static func setEnvironment(_ name: String, _ value: String) {
        #if os(Windows)
        _ = _putenv_s(name, value)
        #else
        setenv(name, value, 1)
        #endif
    }

    static func platform(options: HostOptions, transport: CompanionTransport) -> EnginePlatform {
        #if os(Windows)
        let secrets: SecretStore = CredentialSecretStore()
        let (name, word) = ("Windows", "PC")
        #else
        let secrets: SecretStore = FileSecretStore(url: AppPaths.file("secrets.json"))
        #if os(macOS)
        let (name, word) = ("macOS", "Mac")
        #else
        let (name, word) = ("Linux", "computer")
        #endif
        #endif
        return EnginePlatform(name: name, machineWord: word, secrets: secrets, transport: transport, defaults: options.defaults,
                              pluginRoot: { options.pluginRoot() })
    }

    /// Windows: `ReadDirectoryChangesW` instead of the portable polling watcher.
    static func installPlatformWatcher() {
        #if os(Windows)
        FileWatchers.factory = { path, debounce, queue, handler in
            DirectoryChangesWatcher(path: path, debounce: debounce, callbackQueue: queue, handler: handler)
        }
        #endif
    }

    private func wire() {
        let remote = engine.remote
        remote.desktopToken = token
        remote.desktopServices = ShellServices.services
        remote.onDesktop = { [weak self] _, connected in self?.desktopChanged(connected) }
        remote.onClientEvent = { [weak self] _, name, data in self?.shell.received(name, data) }
        shell.onUpdateProgress = { [weak self] p in self?.engine.appUpdates.report(p) }
        let token = token
        server.shouldAccept = { request in
            switch request.path.split(separator: "?").first.map(String.init) ?? "/" {
            case "/", "/desktop": return true
            case "/phone": return request.bearer == token
            default: return false
            }
        }
        server.onConnection = { [weak self] conn in
            Task { @MainActor in self?.route(conn) }
        }
        // Meeting audio and screenshots belong to meetings, which this platform doesn't run yet (engine-host.md).
        engine.onBinaryFrame = { _, _ in }
        engine.settings = (get: { [weak self] in self?.settings() ?? [:] },
                           set: { [weak self] key, value in try self?.setSetting(key, value) })
        engine.onRestart = { [weak self] _ in
            self?.restartSoon(root: nil)
            return nil
        }
        engine.onSwitchInstance = { [weak self] target in
            guard let self else { return }
            var list = self.engine.instanceList()
            list.current = target.id
            do { try list.save(configURL: self.engine.configURL) } catch { return }
            self.restartSoon(root: target.root)
        }
    }

    /// Starts again (`app.restart`, `instance.switch`) once the answer is out. A connected shell starts the engine
    /// again itself when the connection drops; without one, the engine starts its successor, with the same command
    /// line, once it has let go of engine.json and its port.
    func restartSoon(root: String?) {
        let shellWillStart = !engine.remote.desktops.isEmpty && root == nil
        let arguments = options.restartArguments(root: root)
        Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 500_000_000)
            guard let self else { return }
            self.stop()
            if !shellWillStart { self.startSuccessor(arguments) }
            self.onExit(0)
        }
    }

    /// Tests replace it; it starts this executable again.
    public var startSuccessor: ([String]) -> Void = { arguments in
        let p = Process()
        p.executableURL = Bundle.main.executableURL ?? URL(fileURLWithPath: CommandLine.arguments.first ?? "mindwheel-engine")
        p.arguments = arguments
        p.standardInput = FileHandle.nullDevice
        p.standardOutput = FileHandle.nullDevice
        p.standardError = FileHandle.nullDevice
        try? p.run()
    }

    private func route(_ conn: WebSocketConnection) {
        if conn.request.path.hasPrefix("/phone") {
            phones.deliver(conn)
        } else {
            engine.remote.acceptLocal(conn)
        }
    }

    /// Loads the knowledge base, listens, writes engine.json and starts the background work.
    public func start() throws {
        if let running = EngineFile.read(fileURL), running.pid != ProcessInfo.processInfo.processIdentifier,
           ProcessAlive.check(running.pid) {
            throw SettingError(errorDescription: "Another engine (pid \(running.pid)) already serves this data folder on port \(running.port).")
        }
        engine.reload()
        engine.startWatching()
        engine.resolveTools()
        // Build mode runs here: crew orders (`kb crew …`), the factories and the sessions' done checks.
        engine.sessions.startTicking()
        try server.start()
        try actionEndpoint.start()
        Task { await engine.sessions.prepareActionEndpoint() }
        try EngineFile(port: Int(server.port), token: token).write(to: fileURL)
        if options.phones { options.defaults.set(true, forKey: RemoteServer.enabledKey) }
        if options.defaults.bool(forKey: RemoteServer.enabledKey) { engine.remote.start() }
        if let parent = options.parent { watchParent(parent) }
        if options.parent != nil { scheduleIdleExit(after: firstConnectGrace) }
    }

    public func stop() {
        guard !stopped else { return }
        stopped = true
        idleTask?.cancel()
        parentTask?.cancel()
        engine.remote.stop()
        engine.sessions.stopTicking()
        engine.stopWatching()
        server.stop()
        actionEndpoint.stop()
        EngineFile.remove(fileURL)
    }

    public var port: UInt16 { server.port }

    /// Keeps running without a desktop client: "Keep working in the background", or `--stay`.
    public var keepsRunning: Bool { options.stay || options.defaults.bool(forKey: Self.backgroundKey) }

    private func desktopChanged(_ connected: Bool) {
        if connected {
            desktopsSeen += 1
            idleTask?.cancel()
            idleTask = nil
            shell.shellConnected()
            phones.shellChanged(connected: true)
        } else if engine.remote.desktops.isEmpty {
            shell.shellDisconnected()
            phones.shellChanged(connected: false)
            scheduleIdleExit(after: idleExit)
        }
    }

    private func scheduleIdleExit(after delay: TimeInterval) {
        idleTask?.cancel()
        idleTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(delay * 1_000_000_000))
            guard !Task.isCancelled, let self else { return }
            self.exitIfIdle()
        }
    }

    /// Exits when no desktop client is connected, unless the engine keeps working in the background.
    func exitIfIdle() {
        guard !stopped, engine.remote.desktops.isEmpty, !keepsRunning else { return }
        stop()
        onExit(0)
    }

    private func watchParent(_ pid: Int32) {
        parentTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 2_000_000_000)
                guard let self else { return }
                if !ProcessAlive.check(pid) {
                    self.exitIfIdle()
                    return
                }
            }
        }
    }

    // MARK: Settings the shell may change

    /// The desktop's `settings.get`/`settings.set` keys (engine-host.md): name, kind, the preference it is kept
    /// under and its value when unset.
    static let settingKeys: [(key: String, kind: String, stored: String, unset: JSONValue)] = [
        ("desktop.keepWorkingInBackground", "bool", backgroundKey, false),
        ("desktop.startAtLogin", "bool", "desktop.startAtLogin", false),
        ("desktop.toasts", "bool", "desktop.toasts", true),
        ("desktop.onboardingDone", "bool", "desktop.onboardingDone", false),
        ("remote.enabled", "bool", RemoteServer.enabledKey, false),
        ("remote.port", "int", RemoteServer.portKey, .number(Double(RemoteServer.defaultPort))),
        ("user.name", "string", "myName", .null),
        ("plugin.path", "string", "pluginRoot", .null),
    ]

    func settings() -> JSONValue {
        let d = options.defaults
        var o: [String: JSONValue] = [:]
        for (key, kind, stored, unset) in Self.settingKeys {
            guard d.object(forKey: stored) != nil else { o[key] = unset; continue }
            switch kind {
            case "bool": o[key] = .bool(d.bool(forKey: stored))
            case "int": o[key] = .number(Double(d.integer(forKey: stored)))
            default: o[key] = d.string(forKey: stored).map(JSONValue.string) ?? unset
            }
        }
        o["knowledgeBase.path"] = .string(engine.rootURL.path)
        return .object(o)
    }

    struct SettingError: LocalizedError {
        let errorDescription: String?
    }

    func setSetting(_ key: String, _ value: JSONValue) throws {
        let d = options.defaults
        if key == "knowledgeBase.path" {
            guard let path = value.string, !path.isEmpty else { throw SettingError(errorDescription: "Choose a folder for the knowledge base.") }
            let expanded = KBConfig.expandTilde(path)
            var isDir: ObjCBool = false
            if !FileManager.default.fileExists(atPath: expanded, isDirectory: &isDir) {
                try FileManager.default.createDirectory(atPath: expanded, withIntermediateDirectories: true)
            } else if !isDir.boolValue {
                throw SettingError(errorDescription: "\(path) is a file, not a folder.")
            }
            try engine.changeRoot(to: KBConfig.abbreviateTilde(expanded), save: options.kb == nil)
            engine.reload()
            engine.startWatching()
            engine.remote.broadcast("projects.changed")
            return
        }
        guard let entry = Self.settingKeys.first(where: { $0.key == key }) else {
            throw SettingError(errorDescription: "There is no setting \(key).")
        }
        switch (entry.kind, value) {
        case ("bool", .bool(let b)): d.set(b, forKey: entry.stored)
        case ("int", .number(let n)): d.set(Int(n), forKey: entry.stored)
        case ("string", .string(let s)): d.set(s, forKey: entry.stored)
        case (_, .null): d.removeObject(forKey: entry.stored)
        default: throw SettingError(errorDescription: "\(key) takes a \(entry.kind).")
        }
        if entry.stored == RemoteServer.enabledKey {
            if d.bool(forKey: entry.stored) { engine.remote.start() } else { engine.remote.stop() }
        }
        if entry.stored == RemoteServer.portKey, engine.remote.isRunning { engine.remote.restart() }
    }
}
