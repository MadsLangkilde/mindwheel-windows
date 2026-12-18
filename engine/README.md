# mindwheel-engine

The Windows engine host: it runs the shared MindWheel engine (`MindWheelEngine` in KBEngine, from the kb repository's
`core` package at `../../claude_plugins/kb/core`) as its own process for the WinUI shell. The contract with the shell
is kb's [`docs/engine-host.md`](../../claude_plugins/kb/docs/engine-host.md); the methods and events are kb's
[`docs/remote-api.md`](../../claude_plugins/kb/docs/remote-api.md).

It builds and runs on macOS too, which is how it is tested.

## Layout

| Path | What |
|---|---|
| `Sources/EngineHost/EngineHost.swift` | Starts the engine on a knowledge base, serves it on the loopback WebSocket, writes `engine.json`, routes desktop and forwarded phone connections, the idle and `--parent` exit rules, the desktop `settings.*` keys; starts Build's crew tick (sessions, `kb crew` orders, factories, scans) and keeps Build's files in the data folder (`engine.isolate`) |
| `Sources/EngineHost/HostOptions.swift` | The command line |
| `Sources/EngineHost/EngineFile.swift` | `engine.json` (port, token, pid, version) and the process-alive check |
| `Sources/EngineHost/ShellServices.swift` | The `platform.*` services the engine asks the shell for; `SpeechServices`, `Notifier`, `Presenter` over them |
| `Sources/EngineHost/ShellUpdater.swift` | The engine's `AppUpdating` (engine-host.md, Updating MindWheel): `app.update.check`/`install` become `platform.update.check`/`install` for the shell, which reads the feed, downloads and checks the setup file, runs it and restarts; its `platform.update.progress` events go to `engine.appUpdates`, so the phones see every step. `--app-version` (passed by an installed shell) is `hello.appVersion` |
| `Sources/EngineHost/ForwardedPhones.swift` | Phones through the shell's TLS front (`/phone`): the engine's `CompanionTransport` |
| `Sources/EngineHost/ActionEndpoint.swift` | The actions as an MCP server on loopback HTTP, for the brain's Claude Code sessions |
| `Sources/EngineHost/WebSocket/` | A small WebSocket server and client: handshake (with its own SHA-1), framing (text, binary, ping/pong, close, fragments), BSD sockets on macOS/Linux and Winsock on Windows |
| `Sources/EngineHost/Windows/` | `CredentialSecretStore` (Credential Manager, `CredWriteW`/`CredReadW`, target `MindWheel/<name>`), `DirectoryChangesWatcher` (`ReadDirectoryChangesW`); `FileSecretStore` for macOS/Linux runs |
| `Sources/mindwheel-engine/main.swift` | The executable |
| `Tests/EngineHostTests/` | WebSocket, engine.json, token, desktop client, platform services, updates through the shell, forwarded phone pairing, MCP endpoint, idle exit |
| `scripts/smoke.sh` | Starts the built engine on a temp knowledge base and probes it |

## Build and run on macOS

```sh
swift build                        # needs ../../claude_plugins/kb/core next to this repository
swift test                         # 26 tests
.build/debug/mindwheel-engine --kb /path/to/a/test/kb --data /tmp/mindwheel-data --stay
scripts/smoke.sh                   # temp KB + data folder, probe, then keeps running for a client (Ctrl-C stops)
scripts/smoke.sh --once            # the same, stopping after the probe
```

To test against a stub Claude Code, pass `--claude <path>` (or set `MINDWHEEL_CLAUDE`): the engine runs that
executable wherever it would run `claude` (sessions, the voice brain, one-off prompts, routines), so tests needn't fake
`HOME` or PATH. `desktop.tools` then reports it as the `claude` found.

Always pass `--data` (or set `MINDWHEEL_DATA`) on a Mac that runs MindWheel, so the engine's `engine.json`, phone
devices and secrets stay out of `~/Library/Application Support/KB`. Never point `--kb` at `~/knowledgebase` for tests.

To test the C# client against it: run `scripts/smoke.sh`, then point the client at the printed `engine.json` (or set
`MINDWHEEL_DATA` to its folder). The probe it runs is hello (desktop) → `app.structure` → `entries.list` → `sessions.list` → `factory.config.get` →
`desktop.state`.

## Build on Windows

1. Install Visual Studio 2022 Build Tools with "Desktop development with C++" (MSVC, the Windows SDK).
2. Install the Swift toolchain for Windows (6.0 or later: `winget install Swift.Toolchain`), from a
   "x64 Native Tools Command Prompt" (or arm64 on Windows on Arm).
3. Check out `claude_plugins/kb` next to `mindwheel-windows`, as on the Mac (the package refers to `../../claude_plugins/kb/core`).
4. `swift build -c release --product mindwheel-engine`, then copy `.build\release\mindwheel-engine.exe` and the Swift
   runtime DLLs it needs (`swiftCore.dll`, `Foundation.dll`, `FoundationEssentials.dll`, `FoundationInternationalization.dll`,
   `_FoundationICU.dll`, `swiftDispatch.dll`, `dispatch.dll`, `BlocksRuntime.dll`, `swift_Concurrency.dll`,
   `swiftObservation.dll`, `swiftWinSDK.dll`, `swiftCRT.dll`, `swift_StringProcessing.dll`, `swiftSynchronization.dll`)
   next to the shell's `MindWheel.exe`, with the kb plugin in a `plugin\` folder beside it.
5. Claude Code on Windows needs Git for Windows; `kb` needs Python 3 (`py -3`).

## What was verified here (macOS)

- `swift build` and `swift test` (24 tests, 2026-12-09): WebSocket framing and handshake (RFC vectors), the server and client
  over real sockets, `engine.json` written 0600 and removed on stop, the desktop token check and `/phone`'s bearer
  check, a desktop client doing hello → `app.structure` → `entries.list` → `entry.save` → `desktop.state` →
  `action.run` on a temp KB (with `index.changed` after a file change), `platform.*` round trips with a fake shell
  (pick folder, voices, speech events, speak/done, notify, `desktop.show`), phone pairing and hello through the
  forwarded `/phone` path, `desktop.tools`, `remote.pairing.*`/`remote.device.*`, the MCP endpoint's `tools/list`,
  `voice.start` failing clearly without Claude Code, the idle exit and "keep working in the background", and Build
  over the desktop socket: `sessions.list`, `session.new/get`, `session.lead` showing the session (`desktop.show`),
  a `kb crew start` order carried out by the crew tick, `factory.config.save/get`, `desktop.state.factories`,
  `factories.status`, `test.status` and `test.send`; the restart arguments and `app.restart` handing over to a
  successor.
- `scripts/smoke.sh --once`: the built binary starts, writes `engine.json`, answers a Python WebSocket client.

## Untested on Windows (no Windows machine here)

Every `#if os(Windows)` branch is unverified:
- Winsock in `Socket.swift` (`WSAStartup`, `SOCKET`, `closesocket`, `sockaddr_in.sin_addr.S_un`).
- `CredentialSecretStore` (`CREDENTIALW` field types, `CredReadW`'s `PCREDENTIALW?` out parameter).
- `DirectoryChangesWatcher` (`FILE_NOTIFY_INFORMATION` layout, `CancelIoEx` waking the blocked read).
- `ProcessAlive` (`OpenProcess`/`WaitForSingleObject`), `_putenv_s`, `ucrt`/`exit`.
- KBCore/KBEngine on corelibs Foundation: `Process` with pipes for `claude`, `URLSessionWebSocketTask` for the
  realtime relay, `UserDefaults` (preferences live wherever corelibs keeps them), `withObservationTracking`.
- Paths: Windows paths through `KBConfig.expandTilde`, `AppPaths` (`%APPDATA%\MindWheel`).
- Build: Claude Code sessions started with `KB_CREW_DIR`/`KB_SESSION_ID` so `kb crew` (Python) finds the crew folder;
  test commands, dev servers and `./gradlew` through Git Bash; the crew tick as a main-actor `Task` loop under
  `dispatchMain`. No iPhone builds (no `TestPlatform` adapter): they report why, with the compatibility check.
