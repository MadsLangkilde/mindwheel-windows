import Foundation
import KBCore
import KBEngine

/// Phones on Windows (kb's docs/engine-host.md, "Phones on Windows: the shell's TLS front"): the shell listens for
/// phones with TLS and the certificate phones pin, and forwards each phone's WebSocket to the engine over loopback
/// (`/phone`, with the engine's token). Everything above the socket (pairing, hello, platform, push) is the
/// engine's `RemoteServer`, as on the Mac.
@MainActor
public final class ForwardedPhoneTransport: CompanionTransport {
    private weak var shell: ShellServices?
    private weak var current: ForwardedListener?
    private var networkChanged: (@MainActor (String, Bool) -> Void)?

    public init() {}

    func attach(_ shell: ShellServices) {
        self.shell = shell
        shell.onNetworkChanged = { [weak self] key, up in self?.networkChanged?(key, up) }
    }

    public nonisolated var machineName: String {
        let env = ProcessInfo.processInfo.environment
        if let name = env["COMPUTERNAME"], !name.isEmpty { return name }
        let host = ProcessInfo.processInfo.hostName
        return host.components(separatedBy: ".").first.flatMap { $0.isEmpty ? nil : $0 } ?? "PC"
    }

    public func listen(port: Int, folder: URL) throws -> CompanionListening {
        let l = ForwardedListener(port: port, shell: shell)
        current = l
        return l
    }

    public func watchNetwork(_ changed: @escaping @MainActor (String, Bool) -> Void) { networkChanged = changed }

    public func stopWatchingNetwork() { networkChanged = nil }

    public nonisolated func addresses() async -> (addresses: [String], tailscaleName: String?) {
        guard let r = try? await askAddresses() else { return ([], nil) }
        return (r["addresses"]?.strings ?? [], r["tailscaleName"]?.string)
    }

    private func askAddresses() async throws -> JSONValue? {
        try await shell?.call("platform.network.addresses")
    }

    /// A phone connection the shell forwarded; dropped when phone access is off.
    func deliver(_ connection: CompanionConnection) {
        guard let l = current, l.isListening else {
            connection.close()
            return
        }
        l.onConnection?(connection)
    }

    /// The shell came or went: a listener waiting for it asks again, one that relied on it fails and retries.
    func shellChanged(connected: Bool) {
        guard let l = current else { return }
        if connected { l.askShell() } else { l.lostShell() }
    }
}

/// Phone access through the shell: asks the shell to listen (`platform.phones.listen`) and takes the phones it forwards.
@MainActor
final class ForwardedListener: CompanionListening {
    let port: Int
    private weak var shell: ShellServices?
    private(set) var fingerprint = ""
    var onState: ((CompanionListenerState) -> Void)?
    var onConnection: ((CompanionConnection) -> Void)?
    private(set) var isListening = false
    private var cancelled = false

    init(port: Int, shell: ShellServices?) {
        self.port = port
        self.shell = shell
    }

    func start() { askShell() }

    func askShell() {
        guard !cancelled else { return }
        guard let shell, shell.isConnected else {
            onState?(.waiting("Phones connect through MindWheel's window; open it on this PC."))
            return
        }
        Task { [weak self] in
            do {
                let r = try await shell.call("platform.phones.listen", ["port": .number(Double(self?.port ?? 0))])
                guard let self, !self.cancelled else { return }
                self.fingerprint = r["fingerprint"]?.string ?? ""
                self.isListening = true
                self.onState?(.ready)
            } catch {
                self?.onState?(.failed(error.localizedDescription))
            }
        }
    }

    func lostShell() {
        guard isListening else { return }
        isListening = false
        onState?(.waiting("Phones connect through MindWheel's window; open it on this PC."))
    }

    func cancel() {
        cancelled = true
        isListening = false
        guard let shell, shell.isConnected else { return }
        Task { _ = try? await shell.call("platform.phones.stop") }
    }
}
