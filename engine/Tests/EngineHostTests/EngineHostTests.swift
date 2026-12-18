import Foundation
@testable import EngineHost
import KBCore
import KBEngine
import Testing

struct HostOptionsTests {
    @Test func parsesTheCommandLine() throws {
        let o = try HostOptions.parse(["--kb", "/tmp/kb", "--parent", "42", "--port", "5000", "--data", "/tmp/d", "--claude", "/tmp/stub-claude", "--stay", "--phones"])
        #expect(o.kb == "/tmp/kb")
        #expect(o.parent == 42)
        #expect(o.port == 5000)
        #expect(o.data == "/tmp/d")
        #expect(o.claude == "/tmp/stub-claude")
        #expect(o.stay && o.phones)
        #expect(o.root().path == "/tmp/kb")
        #expect(throws: (any Error).self) { try HostOptions.parse(["--port", "x"]) }
        #expect(throws: (any Error).self) { try HostOptions.parse(["--kb"]) }
        #expect(throws: (any Error).self) { try HostOptions.parse(["--what"]) }
    }

    @Test func startsAgainOnAnotherKnowledgeBase() throws {
        let o = try HostOptions.parse(["--kb", "/tmp/kb", "--parent", "42", "--stay"])
        #expect(o.restartArguments() == ["--kb", "/tmp/kb", "--parent", "42", "--stay"])
        #expect(o.restartArguments(root: "/tmp/other") == ["--parent", "42", "--stay", "--kb", "/tmp/other"])
        let plain = try HostOptions.parse(["--parent", "42"])
        #expect(plain.restartArguments(root: "~/work") == ["--parent", "42"])
    }
}

@Suite(.serialized)
@MainActor
struct EngineHostTests {
    @Test func writesEngineJSONForTheUserOnlyAndRemovesItOnStop() async throws {
        let kb = try TempKB()
        let host = EngineHost(options: kb.options())
        finishedHosts.append(host)
        try host.start()
        let file = try #require(EngineFile.read(host.fileURL))
        #expect(host.fileURL.path.hasPrefix(kb.data.path))
        #expect(file.port == Int(host.port))
        #expect(file.pid == ProcessInfo.processInfo.processIdentifier)
        #expect(file.version == 1)
        #expect(file.token.count == 64 && file.token.allSatisfy(\.isHexDigit))
        let mode = try FileManager.default.attributesOfItem(atPath: host.fileURL.path)[.posixPermissions] as? Int
        #expect(mode == 0o600)
        host.stop()
        #expect(!FileManager.default.fileExists(atPath: host.fileURL.path))
        #expect(EngineFile.newToken() != EngineFile.newToken())
    }

    @Test func desktopHelloNeedsTheToken() async throws {
        try await withHost { host, _ in
            let stranger = try TestClient(port: host.port)
            let refused = try await stranger.call("hello", ["token": "nope", "client": "desktop", "platform": "windows"])
            #expect(refused["error"]?["code"]?.string == "unauthorized")
            let early = try await stranger.call("entries.list", ["scope": "alpha", "section": "facts"])
            #expect(early["error"]?["code"]?.string == "unauthorized")
            // A phone's device-token hello with the engine token isn't a desktop either.
            let phoneStyle = try await stranger.call("hello", ["token": .string(host.token)])
            #expect(phoneStyle["error"]?["code"]?.string == "unauthorized")

            let shell = try TestClient(port: host.port)
            let hello = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
            #expect(hello["desktop"]?.bool == true)
            #expect(hello["services"]?.strings.contains("platform.speak") == true)
            #expect(hello["scopes"]?.array?.count == 2)
            #expect(host.engine.remote.desktops.count == 1)
            #expect(host.engine.remote.connected.isEmpty)

            // Phones must come through the shell's front with the token.
            #expect(throws: (any Error).self) { try WebSocketClient.connect(port: host.port, path: "/phone") }
            #expect(throws: (any Error).self) {
                try WebSocketClient.connect(port: host.port, path: "/phone", headers: ["Authorization": "Bearer wrong"])
            }
        }
    }

    @Test func aDesktopClientReadsStructureAndEntries() async throws {
        try await withHost { host, kb in
            let shell = try TestClient(port: host.port)
            _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])

            let structure = try await shell.result("app.structure", ["scope": "alpha"])
            #expect(structure["scope"]?.string == "alpha")
            let plan = try #require(structure["modes"]?.array?.first)
            let ids = plan["sections"]?.array?.compactMap { $0["id"]?.string } ?? []
            #expect(Array(ids.prefix(3)) == ["today", "reminders", "goals"])
            #expect(ids.contains("overview") && ids.contains("facts") && ids.contains("pullRequests"))
            let facts = plan["sections"]?.array?.first { $0["id"]?.string == "facts" }
            #expect(facts?["icon"]?.string == "lightbulb")

            let entries = try await shell.result("entries.list", ["scope": "alpha", "section": "decisions"])
            let first = try #require(entries["entries"]?.array?.first)
            #expect(first["title"]?.string == "Use BLE 5")
            #expect(first["tags"]?.strings == ["ble"])

            // A change on disk reaches the desktop as index.changed.
            try kb.write("projects/alpha/facts/new.md", "---\ntitle: New fact\n---\n")
            _ = try await shell.event("index.changed", timeout: 10)
            let facts2 = try await shell.result("entries.list", ["scope": "alpha", "section": "facts"])
            #expect(facts2["entries"]?.array?.contains { $0["title"]?.string == "New fact" } == true)

            // Saving through the engine, then reading it back.
            _ = try await shell.result("entry.save", ["id": "alpha/facts/zeta", "frontmatter": ["summary": "Saved from the desktop"],
                                                      "body": "Changed.\n"])
            let got = try await shell.result("entry.get", ["id": "alpha/facts/zeta"])
            #expect(got["frontmatter"]?["summary"]?.string == "Saved from the desktop")
            #expect(got["body"]?.string == "Changed.\n")

            let state = try await shell.result("desktop.state")
            #expect(state["mode"]?.string == "plan")
            #expect(state["scope"]?.string != nil)
            _ = try await shell.result("desktop.mode", ["mode": "build"])
            #expect(host.engine.mode == "build")

            let run = try await shell.result("action.run", ["name": "facts.list", "params": ["scope": "alpha"]])
            #expect(run["status"]?.string == "done")
            #expect(run["data"]?["entries"]?.array?.count == 2)

            // Mac-only features say so instead of "unknown".
            let voice = try await shell.call("meeting.start", [:])
            #expect(voice["error"]?["code"]?.string == "unavailable")
            let meeting = try await shell.result("action.run", ["name": "meeting.mac.start", "params": [:]])
            #expect(meeting["status"]?.string == "failed")
            #expect(meeting["speech"]?.string?.contains("isn't available on") == true)
            let unknown = try await shell.call("no.such.method")
            #expect(unknown["error"]?["code"]?.string == "unknown_method")

            let settings = try await shell.result("settings.set", ["key": "user.name", "value": "Ann"])
            #expect(settings["value"]?.string == "Ann")
            #expect(host.engine.myNames() == ["Ann"])
        }
    }

    @Test func buildModeRunsInTheEngine() async throws {
        try await withHost { host, kb in
            let shell = try TestClient(port: host.port)
            _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
            #expect(host.engine.sessions.isTicking)
            #expect(host.engine.sessions.storeURL.path.hasPrefix(kb.data.path))

            let empty = try await shell.result("sessions.list")
            #expect(empty["sessions"]?.array?.isEmpty == true)
            let made = try await shell.result("session.new", ["title": "Try it", "scope": "alpha", "space": "build"])
            let id = try #require(made["id"]?.string)
            let got = try await shell.result("session.get", ["id": .string(id)])
            #expect(got["session"]?["space"]?.string == "build")

            // A lead from an action shows on the desktop.
            let lead = try await shell.result("action.run", ["name": "session.lead", "params": ["scope": "alpha", "title": "Big job", "brief": "Plan it"]])
            #expect(lead["status"]?.string == "done")
            let shown = try await shell.event("desktop.show")
            #expect(shown["screen"]?.string == "session")
            let leadID = try #require(lead["data"]?["id"]?.string)

            // A session's `kb crew start` order is carried out by the engine's crew tick.
            let orders = kb.data.appendingPathComponent("crew/orders")
            try FileManager.default.createDirectory(at: orders, withIntermediateDirectories: true)
            try #"{"kind": "start", "title": "Part A", "parent": "\#(leadID)", "text": "Do A", "from": "\#(leadID)"}"#
                .write(to: orders.appendingPathComponent("0001.json"), atomically: true, encoding: .utf8)
            for _ in 0..<40 where !host.engine.sessions.list.contains(where: { $0.title == "Part A" }) {
                try await Task.sleep(nanoseconds: 100_000_000)
            }
            let part = try #require(host.engine.sessions.list.first { $0.title == "Part A" })
            #expect(part.parentID == leadID && part.role == .member)

            // The factory editor.
            let saved = try await shell.result("factory.config.save", ["name": "Line", "rules": ["scopes": ["alpha"]]])
            let fid = try #require(saved["id"]?.string)
            let config = try await shell.result("factory.config.get", ["id": .string(fid)])
            #expect(config["factory"]?["name"]?.string == "Line")
            let state = try await shell.result("desktop.state")
            #expect(state["factories"]?.array?.first?["id"]?.string == fid)
            let status = try await shell.result("action.run", ["name": "factories.status", "params": [:]])
            #expect(status["speech"]?.string?.contains("Line hasn't run") == true)

            // Testing answers on Windows too; its files stay in the data folder.
            let testing = try await shell.result("test.status", ["scope": "alpha"])
            #expect(testing["targets"]?.array != nil)
            #expect(host.engine.tests.center.root.path.hasPrefix(kb.data.path))
            let send = try await shell.call("test.send", ["delivery": "nope"])
            #expect(send["error"]?["code"]?.string == "not_found")
        }
    }

    @Test func platformServicesRoundTripThroughTheShell() async throws {
        try await withHost { host, _ in
            // Without a shell, services are unavailable.
            await #expect(throws: (any Error).self) { _ = try await host.shell.call("platform.pickFolder") }

            let shell = try TestClient(port: host.port)
            shell.answer = { method, params in
                switch method {
                case "platform.pickFolder": return ["path": .string("C:\\Users\\me\\code")]
                case "platform.voices": return ["voices": [["id": "v1", "name": "Aria", "language": "en-US", "natural": true]]]
                case "platform.speech.start", "platform.speech.stop", "platform.speak", "platform.notify": return [:]
                default: return nil
                }
            }
            _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])

            let picked = try await host.shell.pickFolder(title: "Pick a folder")
            #expect(picked == "C:\\Users\\me\\code")

            // Voices are read once the shell signs in.
            let deadline = Date().addingTimeInterval(5)
            while host.shell.voices().isEmpty, Date() < deadline { try await Task.sleep(nanoseconds: 20_000_000) }
            #expect(host.shell.voices().first?.name == "Aria")

            // Speech recognition: the engine starts it, the shell's events come back.
            var heard: [SpeechEvent] = []
            try host.shell.startListening(language: "en-US", conversation: true, echoCancellation: true) { heard.append($0) }
            let start = try await shell.requestFromEngine("platform.speech.start")
            #expect(start["mode"]?.string == "conversation")
            #expect(start["aec"]?.bool == true)
            shell.emit("platform.speech.partial", ["text": "hel"])
            shell.emit("platform.speech.final", ["text": "hello"])
            let until = Date().addingTimeInterval(5)
            while heard.count < 2, Date() < until { try await Task.sleep(nanoseconds: 20_000_000) }
            #expect(heard == [.partial("hel"), .final("hello")])

            // Speaking ends with the shell's done event.
            var finished: Bool?
            host.shell.speak("Hi there", voice: "v1", rate: 1.1) { finished = $0 }
            let speak = try await shell.requestFromEngine("platform.speak")
            #expect(speak["text"]?.string == "Hi there")
            shell.emit("platform.speak.done", ["id": speak["id"] ?? .null, "interrupted": false])
            let until2 = Date().addingTimeInterval(5)
            while finished == nil, Date() < until2 { try await Task.sleep(nanoseconds: 20_000_000) }
            #expect(finished == false)

            // app.show becomes desktop.show for the shell.
            let shown = try await shell.result("action.run", ["name": "app.show", "params": ["screen": "facts"]])
            #expect(shown["status"]?.string == "done")
            let show = try await shell.event("desktop.show")
            #expect(show["screen"]?.string == "facts")

            host.shell.notify(title: "Factory", body: "It needs you", action: "factory:1")
            let note = try await shell.requestFromEngine("platform.notify")
            #expect(note["action"]?.string == "factory:1")
        }
    }

    @Test func updatesMindWheelThroughTheShell() async throws {
        let kb = try TempKB()
        var options = kb.options()
        options.appVersion = "0.3.0"
        let host = EngineHost(options: options)
        host.onExit = { _ in }
        finishedHosts.append(host)
        try host.start()
        defer { host.stop() }
        #expect(host.engine.platform.updater?.runningVersion == "0.3.0")

        // Without a shell nothing can be checked.
        await #expect(throws: (any Error).self) { _ = try await host.engine.appUpdates.check() }

        let shell = try TestClient(port: host.port)
        shell.answer = { method, params in
            switch method {
            case "platform.update.check":
                return ["running": "0.3.0", "available": true, "canInstall": true,
                        "latest": ["version": "0.4.0", "title": "Faster", "notes": ["Quicker boards"], "beta": false]]
            case "platform.update.install": return ["started": true, "version": params["version"] ?? .null]
            case "platform.voices": return ["voices": []]
            default: return nil
            }
        }
        _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])

        let check = try await shell.result("app.update.check")
        #expect(check["running"]?.string == "0.3.0")
        #expect(check["latest"]?["version"]?.string == "0.4.0")
        #expect(check["latest"]?["notes"] == ["Quicker boards"])
        #expect(check["canInstall"]?.bool == true)
        #expect(check["state"]?.string == "idle")

        let started = try await shell.result("app.update.install", ["version": "0.4.0"])
        #expect(started["started"]?.bool == true)
        let asked = try await shell.requestFromEngine("platform.update.install")
        #expect(asked["version"]?.string == "0.4.0")

        // The shell's steps reach the engine's update centre, and so the phones.
        shell.emit("platform.update.progress", ["version": "0.4.0", "phase": "downloading", "fraction": .number(0.5), "message": "Downloading MindWheel 0.4.0…"])
        var deadline = Date().addingTimeInterval(5)
        while host.engine.appUpdates.last?.fraction != 0.5, Date() < deadline { try await Task.sleep(nanoseconds: 20_000_000) }
        #expect(host.engine.appUpdates.state == .downloading)
        #expect(host.engine.appUpdates.installing == "0.4.0")

        shell.emit("platform.update.progress", ["version": "0.4.0", "phase": "failed", "message": "The download didn't match its checksum."])
        deadline = Date().addingTimeInterval(5)
        while host.engine.appUpdates.state != .idle, Date() < deadline { try await Task.sleep(nanoseconds: 20_000_000) }
        #expect(host.engine.appUpdates.state == .idle)
        #expect(host.engine.appUpdates.installing == nil)
    }

    @Test func readsTheShellsUpdateAnswers() throws {
        let c = ShellUpdater.check(["running": "0.3.0", "canInstall": false, "reason": "A development build.", "latest": .null], running: nil)
        #expect(c.running == "0.3.0")
        #expect(c.latest == nil)
        #expect(!c.canInstall)
        #expect(c.reason == "A development build.")
        #expect(ShellUpdater.progress(["version": "1.0", "phase": "verifying", "message": "Checking"])?.phase == .verifying)
        #expect(ShellUpdater.progress(["version": "1.0", "phase": "sideways"]) == nil)
        #expect(try HostOptions.parse(["--app-version", "0.5.1"]).appVersion == "0.5.1")
        #expect(try HostOptions.parse([]).appVersion == nil)
    }

    @Test func aForwardedPhonePairsAndSaysHello() async throws {
        try await withHost { host, _ in
            let fingerprint = String(repeating: "ab", count: 32)
            let shell = try TestClient(port: host.port)
            shell.answer = { method, _ in
                switch method {
                case "platform.phones.listen": return ["fingerprint": .string(fingerprint)]
                case "platform.network.addresses": return ["addresses": ["192.168.1.5", "100.101.2.3"], "tailscaleName": "pc.tail.ts.net"]
                case "platform.phones.stop", "platform.voices": return [:]
                default: return nil
                }
            }
            _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
            _ = try await shell.result("settings.set", ["key": "remote.enabled", "value": true])

            let listen = try await shell.requestFromEngine("platform.phones.listen")
            #expect(listen["port"]?.int == RemoteServer.defaultPort)
            let deadline = Date().addingTimeInterval(5)
            while !host.engine.remote.isRunning, Date() < deadline { try await Task.sleep(nanoseconds: 20_000_000) }
            #expect(host.engine.remote.isRunning)
            #expect(host.engine.remote.fingerprint == fingerprint)

            let code = PairingCode.new()
            host.engine.remote.pairing = code
            let until = Date().addingTimeInterval(5)
            while host.engine.remote.addresses.isEmpty, Date() < until { try await Task.sleep(nanoseconds: 20_000_000) }
            let invite = try #require(host.engine.remote.invite())
            #expect(invite.fingerprint == fingerprint)
            #expect(invite.hosts == ["192.168.1.5", "100.101.2.3"])

            let auth = ["Authorization": "Bearer \(host.token)", "X-MindWheel-Peer": "192.168.1.20:50123"]
            let phone = try TestClient(port: host.port, path: "/phone", headers: auth)
            let paired = try await phone.result("pair", ["code": .string(code.code), "name": "Pixel 9", "platform": "android"])
            let deviceToken = try #require(paired["token"]?.string)
            #expect(host.engine.remote.connected.values.contains("Pixel 9"))
            phone.close()
            try await phone.waitClosed()

            let again = try TestClient(port: host.port, path: "/phone", headers: auth)
            let hello = try await again.result("hello", ["token": .string(deviceToken), "platform": "android"])
            #expect(hello["desktop"] == nil)
            #expect(hello["scopes"]?.array?.count == 2)
            #expect(host.engine.remote.devices.devices.first?.platform == "android")
            // A phone can't sign in as the desktop.
            let sneaky = try await again.call("hello", ["token": .string(host.token), "client": "desktop"])
            #expect(sneaky["error"]?["code"]?.string == "unauthorized")

            // Phones get the same events as the desktop.
            host.engine.reload()
            _ = try await again.event("index.changed")

            // With phone access off, forwarded phones are turned away.
            _ = try await shell.result("settings.set", ["key": "remote.enabled", "value": false])
            let late = try TestClient(port: host.port, path: "/phone", headers: auth)
            try await late.waitClosed()
        }
    }

    @Test func servesTheActionsAsMCPToSessions() async throws {
        try await withHost { host, _ in
            let config = try #require(await host.actionEndpoint.mcpConfig())
            #expect(config.contains("127.0.0.1:\(host.actionEndpoint.port!)"))
            let body = #"{"jsonrpc":"2.0","id":1,"method":"tools/list"}"#
            let port = try #require(host.actionEndpoint.port)
            let token = host.actionEndpoint.token
            let reply = try await Task.detached { () throws -> String in
                let socket = try TCPSocket.connect(port: port)
                defer { socket.close() }
                socket.write(Array(("POST /mcp HTTP/1.1\r\nHost: 127.0.0.1\r\nAuthorization: Bearer \(token)\r\n"
                    + "Content-Type: application/json\r\nContent-Length: \(body.utf8.count)\r\n\r\n" + body).utf8))
                var text = ""
                while true {
                    let chunk = socket.read()
                    if chunk.isEmpty { break }
                    text += String(decoding: chunk, as: UTF8.self)
                    if let split = text.range(of: "\r\n\r\n"), let length = text[..<split.lowerBound]
                        .components(separatedBy: "\r\n").first(where: { $0.lowercased().hasPrefix("content-length:") })
                        .flatMap({ Int($0.split(separator: ":")[1].trimmingCharacters(in: .whitespaces)) }),
                        text[split.upperBound...].utf8.count >= length { break }
                }
                return text
            }.value
            #expect(reply.hasPrefix("HTTP/1.1 200"))
            #expect(reply.contains("facts_list"))
        }
    }

    @Test func desktopToolsAndPhoneManagement() async throws {
        try await withHost { host, _ in
            let shell = try TestClient(port: host.port)
            shell.answer = { method, _ in
                switch method {
                case "platform.phones.listen": return ["fingerprint": .string(String(repeating: "cd", count: 32))]
                case "platform.network.addresses": return ["addresses": ["10.0.0.2"]]
                case "platform.voices", "platform.phones.stop": return [:]
                default: return nil
                }
            }
            _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
            let tools = try await shell.result("desktop.tools")
            #expect(tools["plugin"]?["found"]?.bool == false)
            #expect(tools["ready"]?.bool == false)
            #expect(tools["knowledgeBase"]?["loaded"]?.bool == true)
            #expect(tools["git"]?["found"] != nil)

            let shown = try await shell.result("remote.pairing.show")
            #expect(shown["enabled"]?.bool == true)
            #expect(shown["pairing"]?["code"]?.string?.count == 6)
            let changed = try await shell.event("remote.changed")
            #expect(changed["status"] != nil)
            let deadline = Date().addingTimeInterval(5)
            var status = try await shell.result("remote.status")
            while status["pairing"]?["invite"] == .null, Date() < deadline {
                try await Task.sleep(nanoseconds: 50_000_000)
                status = try await shell.result("remote.status")
            }
            #expect(status["pairing"]?["invite"]?["url"]?.string?.hasPrefix("kb://pair?") == true)
            #expect(status["pairing"]?["invite"]?["hosts"]?.strings == ["10.0.0.2"])

            let code = try #require(status["pairing"]?["code"]?.string)
            let phone = try TestClient(port: host.port, path: "/phone", headers: ["Authorization": "Bearer \(host.token)"])
            _ = try await phone.result("pair", ["code": .string(code), "name": "Pixel 9", "platform": "android"])
            // Phones can't manage phones.
            let refused = try await phone.call("remote.status")
            #expect(refused["error"]?["code"]?.string == "unauthorized")

            let listed = try await shell.result("remote.status")
            let device = try #require(listed["devices"]?.array?.first)
            #expect(device["name"]?.string == "Pixel 9")
            #expect(device["connected"]?.bool == true)
            let id = try #require(device["id"]?.string)
            _ = try await shell.result("remote.device.rename", ["id": .string(id), "name": "Work phone"])
            #expect(host.engine.remote.devices.devices.first?.name == "Work phone")
            _ = try await shell.result("remote.device.remove", ["id": .string(id)])
            try await phone.waitClosed()
            #expect(host.engine.remote.devices.devices.isEmpty)

            let settings = try await shell.result("settings.get")
            #expect(settings["desktop.toasts"]?.bool == true)
            #expect(settings["remote.enabled"]?.bool == true)
            #expect(settings["knowledgeBase.path"]?.string == host.engine.rootURL.path)
        }
    }

    @Test func voiceStartsWithoutClaudeAndSaysWhy() async throws {
        try await withHost { host, _ in
            let shell = try TestClient(port: host.port)
            _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
            let config = try await shell.result("voice.config")
            #expect(config["engine"]?.string != nil)
            host.engine.shell = LoginShell.Resolved(environment: [:], claude: nil, python3: nil)
            let started = try await shell.call("voice.start", ["engine": "keyless"])
            #expect(started["error"]?["code"]?.string == "failed")
            #expect(started["error"]?["message"]?.string?.contains("claude") == true)
            #expect(try await shell.result("voice.end", ["conversation": "gone"])["ended"]?.bool == true)
            #expect(host.engine.voiceConversations.isEmpty)
        }
    }

    @Test func exitsWhenTheLastDesktopLeaves() async throws {
        let kb = try TempKB()
        let host = EngineHost(options: kb.options(stay: false))
        finishedHosts.append(host)
        host.idleExit = 0.2
        var exited: Int32?
        host.onExit = { exited = $0 }
        try host.start()
        defer { host.stop() }
        let shell = try TestClient(port: host.port)
        _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
        try await Task.sleep(nanoseconds: 400_000_000)
        #expect(exited == nil)
        shell.close()
        let deadline = Date().addingTimeInterval(5)
        while exited == nil, Date() < deadline { try await Task.sleep(nanoseconds: 20_000_000) }
        #expect(exited == 0)
        #expect(!FileManager.default.fileExists(atPath: host.fileURL.path))
    }

    @Test func restartsForAPhoneAndLeavesTheStartToAConnectedShell() async throws {
        let kb = try TempKB()
        let host = EngineHost(options: kb.options(stay: true))
        finishedHosts.append(host)
        var exited: Int32?
        var successor: [String]?
        host.onExit = { exited = $0 }
        host.startSuccessor = { successor = $0 }
        try host.start()
        defer { host.stop() }
        let shell = try TestClient(port: host.port)
        let hello = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
        #expect(hello["features"]?.strings.contains("restart") == true)
        #expect(hello["instance"] != nil)
        let restart = try await shell.result("app.restart")
        #expect(restart["restarting"]?.bool == true)
        let deadline = Date().addingTimeInterval(5)
        while exited == nil, Date() < deadline { try await Task.sleep(nanoseconds: 20_000_000) }
        #expect(exited == 0)
        #expect(successor == nil)
        #expect(!FileManager.default.fileExists(atPath: host.fileURL.path))
        let instances = host.engine.instancesJSON()
        #expect(instances["instances"]?.array != nil)
    }

    @Test func keepsWorkingInTheBackgroundWhenAskedTo() async throws {
        let kb = try TempKB()
        kb.defaults.set(true, forKey: EngineHost.backgroundKey)
        let host = EngineHost(options: kb.options(stay: false))
        finishedHosts.append(host)
        host.idleExit = 0.1
        var exited: Int32?
        host.onExit = { exited = $0 }
        try host.start()
        defer { host.stop() }
        let shell = try TestClient(port: host.port)
        _ = try await shell.result("hello", ["token": .string(host.token), "client": "desktop", "platform": "windows"])
        shell.close()
        try await Task.sleep(nanoseconds: 600_000_000)
        #expect(exited == nil)
    }
}
