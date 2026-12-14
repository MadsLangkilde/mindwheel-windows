import Foundation
@testable import EngineHost
import KBCore
import KBEngine

struct Timeout: Error, CustomStringConvertible {
    let what: String
    var description: String { "Timed out waiting for \(what)" }
}

/// A WebSocket client for the tests: sends requests and waits for their answers, keeps events, and can answer the
/// engine's own requests (a fake desktop shell).
final class TestClient: @unchecked Sendable {
    let conn: WebSocketConnection
    private let lock = NSLock()
    private var messages: [JSONValue] = []
    private var binaries: [Data] = []
    private var closed = false
    private var nextID = 0
    /// Answers requests from the engine (`platform.*`); nil leaves them unanswered.
    var answer: ((String, JSONValue) -> JSONValue?)?
    /// Requests the engine sent, in order.
    private(set) var received: [(method: String, params: JSONValue)] = []

    init(port: UInt16, path: String = "/", headers: [String: String] = [:]) throws {
        conn = try WebSocketClient.connect(port: port, path: path, headers: headers)
        conn.start(onText: { [weak self] text in self?.got(text) },
                   onBinary: { [weak self] data in self?.lock.withLock { self?.binaries.append(data) } },
                   onClose: { [weak self] in self?.lock.withLock { self?.closed = true } })
    }

    private func got(_ text: String) {
        guard let v = try? JSONDecoder().decode(JSONValue.self, from: Data(text.utf8)) else { return }
        if let method = v["method"]?.string, let id = v["id"]?.string {
            let params = v["params"] ?? [:]
            lock.withLock { received.append((method, params)) }
            if let result = answer?(method, params) {
                conn.sendText(RemoteMessage.response(id: id, result: result).encoded())
            }
            return
        }
        lock.withLock { messages.append(v) }
    }

    var isClosed: Bool { lock.withLock { closed } }

    func sendRaw(_ text: String) { conn.sendText(text) }

    func emit(_ event: String, _ data: JSONValue) { conn.sendText(RemoteMessage.event(name: event, data: data).encoded()) }

    /// Sends a request and waits for the whole answer (`result` or `error`).
    func call(_ method: String, _ params: JSONValue = [:], timeout: TimeInterval = 10) async throws -> JSONValue {
        let id = lock.withLock { () -> String in
            nextID += 1
            return "t\(nextID)"
        }
        conn.sendText(RemoteMessage.request(id: id, method: method, params: params).encoded())
        return try await wait("answer to \(method)", timeout: timeout) { $0["id"]?.string == id }
    }

    /// The result of a request; throws when it failed.
    func result(_ method: String, _ params: JSONValue = [:]) async throws -> JSONValue {
        let answer = try await call(method, params)
        if let e = answer["error"] { throw RemoteError(code: e["code"]?.string ?? "", message: e["message"]?.string ?? "") }
        return answer["result"] ?? .null
    }

    func event(_ name: String, timeout: TimeInterval = 10) async throws -> JSONValue {
        try await wait("event \(name)", timeout: timeout) { $0["event"]?.string == name }["data"] ?? .null
    }

    func requestFromEngine(_ method: String, timeout: TimeInterval = 10) async throws -> JSONValue {
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            if let r = lock.withLock({ received.first { $0.method == method } }) { return r.params }
            try await Task.sleep(nanoseconds: 20_000_000)
        }
        throw Timeout(what: "the engine to ask \(method)")
    }

    func waitClosed(timeout: TimeInterval = 5) async throws {
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            if isClosed { return }
            try await Task.sleep(nanoseconds: 20_000_000)
        }
        throw Timeout(what: "the connection to close")
    }

    private func wait(_ what: String, timeout: TimeInterval, _ match: @escaping (JSONValue) -> Bool) async throws -> JSONValue {
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            let found = lock.withLock { () -> JSONValue? in
                guard let i = messages.firstIndex(where: match) else { return nil }
                return messages.remove(at: i)
            }
            if let found { return found }
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        throw Timeout(what: what)
    }

    func close() { conn.close() }
}

/// A knowledge base and a data folder in the temporary directory, removed afterwards.
final class TempKB {
    let root: URL
    let data: URL
    let defaults: UserDefaults
    private let suite: String

    init() throws {
        let base = FileManager.default.temporaryDirectory.appendingPathComponent("mindwheel-engine-tests-\(UUID().uuidString)")
        root = base.appendingPathComponent("kb")
        data = base.appendingPathComponent("data")
        suite = "mindwheel-engine-tests-\(UUID().uuidString)"
        defaults = UserDefaults(suiteName: suite)!
        try write("kb.json", """
        {"version": 1, "projects": [
          {"id": "alpha", "title": "Alpha App", "paths": []},
          {"id": "beta", "title": "Beta"}
        ]}
        """)
        try write("projects/alpha/overview.md", "---\ntitle: Alpha\n---\nWhat alpha is.\n")
        try write("projects/alpha/decisions/2026-03-01-use-ble-5.md",
                  "---\ntitle: Use BLE 5\ndate: 2026-03-01\nsummary: Faster transfers\ntags: [ble]\n---\nNew.\n")
        try write("projects/alpha/facts/zeta.md", "---\ntitle: Zeta fact\n---\nCredit-bound transfer.\n")
        try write("projects/beta/facts/credit.md", "---\ntitle: Credits\n---\n")
    }

    func write(_ path: String, _ text: String) throws {
        let url = root.appendingPathComponent(path)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try text.write(to: url, atomically: true, encoding: .utf8)
    }

    func options(stay: Bool = true) -> HostOptions {
        var o = HostOptions()
        o.kb = root.path
        o.data = data.path
        o.stay = stay
        o.defaults = defaults
        o.plugin = "/nonexistent-plugin"
        return o
    }

    deinit {
        UserDefaults().removePersistentDomain(forName: suite)
        try? FileManager.default.removeItem(at: root.deletingLastPathComponent())
    }
}

/// Engines of finished tests: their background work (looking at the machine's tools for testing) still holds them
/// unowned, as a running engine's does for the life of the process.
@MainActor var finishedHosts: [EngineHost] = []

/// Starts a host on a temp knowledge base for one test and stops it after.
@MainActor
func withHost(stay: Bool = true, _ body: (EngineHost, TempKB) async throws -> Void) async throws {
    let kb = try TempKB()
    let host = EngineHost(options: kb.options(stay: stay))
    host.onExit = { _ in }
    finishedHosts.append(host)
    try host.start()
    defer { host.stop() }
    try await body(host, kb)
}
