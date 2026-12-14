# MindWheel for Windows: findings and proposed plan

Status: **proposal, waiting for approval.** No code has been written. Source surveyed: `~/projects/claude_plugins/kb`
(the `kb` plugin, the macOS app in `macos/`, the Android companion in `android/`) as of 2026-11-23.

## 1. How the macOS app is built today

| Part | Where | Size | What it is |
|---|---|---|---|
| `kb` CLI | `scripts/kb.py` | 8,100 lines, Python stdlib only | Reads and writes the knowledge base, tracker (Azure DevOps/Jira/local), PRs, crew state, scans, strategies. Everything else calls it. |
| Plugin | `skills/` (17), `hooks/hooks.json`, `strategies/` (4), `bin/kb` | | What Claude Code sessions load with `--plugin-dir`: skills such as `mindwheel:meeting`, `mindwheel:work-item`; hooks that load the KB index and report edits. |
| KBCore | `macos/Sources/KBCore` | 18,000 lines, 104 files | Testable logic: KB index and entries, facts/tags/graph/quiz, follow-ups, meetings, goals, backlog and sprints, factory rules and dashboard, Claude session launch and stream parsing, action catalog, remote protocol, voice state machines, realtime provider wires, test adapters and plans. 510 tests. |
| KB (app) | `macos/Sources/KB` | 43,000 lines, 130 files | SwiftUI UI **and** the engines: `AppModel` (@Observable, @MainActor) with ~25 extensions holding the factory engine, crew/session engine, remote server, action handlers, test delivery, voice brain, realtime relay, meeting controller. |
| Android | `android/` | Kotlin/Compose | A client of the Mac over `docs/remote-api.md` (JSON over a TLS WebSocket). Keeps its own logic; the protocol doc is the contract. |

**Data.** Plain files: Markdown with YAML front matter, plus JSON. `~/knowledgebase` uses the split layout: `shared/`
(kb.json registry, people, daily plans, reminders, goals), one private folder per scope, and team knowledge in each
code repository's own `knowledgebase/` folder, shared through **that repository's Git**. `~/knowledgebase` itself has no
remote. Paths in kb.json are stored with `~`, and a scope whose folder isn't on this machine is shown as "Not on this
Mac" with **Locate…**. Crew state: `~/Library/Application Support/KB/crew/state.json`.

**Claude Code sessions.** The app finds `claude` by running the login shell (`/bin/zsh -ilc`) and checking known install
paths, picks the newest version, and runs `claude -p --input-format stream-json --output-format stream-json --verbose
--session-id|--resume <id> --plugin-dir <plugin>` per session, with env vars such as `KB_SESSION_ID` and `KB_CREW_DIR`.
It parses the stream (`ClaudeStream`, `ClaudeSession` in KBCore). Assistant and voice sessions also get a local MCP
server (`LocalActionServer`) through `--mcp-config`, which exposes the app's action layer.

**Strategies and the factory.** Strategies are Markdown files (`strategies/*.md` built in, user ones in the KB) that
define roles (lead, builder, reviewer…) and checkpoints. `FactoryEngine` (app target) polls the tracker for assigned
work using `FactoryRules` (KBCore), starts lead sessions under a strategy, asks at checkpoints, opens and completes
PRs, and stops by rule (time, count, user stop). The crew tick runs every 1.5 s and writes `state.json`, which
`kb crew` reads inside sessions.

**Companion server.** `RemoteServer` uses Network.framework `NWListener` with TLS from a self-signed identity kept in
the Keychain (`RemoteIdentity`: Security framework). Phones pair with a QR invite (hosts, port, certificate
fingerprint, 6-digit code) and then call methods and actions (`RemoteAPI`, `RemoteConfig`, the shared action layer).
Realtime voice for phones is relayed through the Mac so API keys never leave it.

**Mail, calendar, Teams** come from Claude's connectors (Microsoft 365 MCP) inside sessions, not from OS APIs, so they
are already platform-neutral.

### What is platform-specific

| Area | macOS today | Windows equivalent |
|---|---|---|
| UI | SwiftUI + AppKit (96 files), WebKit (Markdown/preview pages), PDFKit | New UI (see §3) |
| Secure storage | Keychain (voice API keys, TLS identity) | Credential Manager / DPAPI |
| Speech in | Apple Speech (`SFSpeechRecognizer`, on device) | `Windows.Media.SpeechRecognition` (weaker offline) |
| Speech out | `AVSpeechSynthesizer` | `Windows.Media.SpeechSynthesis` (OneCore voices) |
| Audio + barge-in | One `AVAudioEngine` with voice processing (echo cancellation) | WASAPI with the communications (AEC) capture mode |
| Meeting audio/screen | ScreenCaptureKit (system audio and screens), Vision (screen text) | WASAPI loopback, `Windows.Graphics.Capture`, `Windows.Media.Ocr` |
| Companion TLS server | Network.framework + Security identity | A TLS WebSocket server with a PFX in the user's certificate store |
| File watching | FSEvents (`FileWatcher`) | `ReadDirectoryChangesW` |
| Crypto | CryptoKit (3 KBCore files) | swift-crypto or .NET crypto |
| Finding `claude`, `python3` | `zsh -ilc`, `/usr/bin/python3`, `~/.local/bin` | PATH plus `where.exe`, `py -3`, `%LOCALAPPDATA%` installs; Claude Code on Windows needs Git for Windows |
| App data paths | `~/Library/Application Support/KB` | `%APPDATA%\MindWheel` |
| Background, start at login | Login item, menu-bar | Startup task, notification-area icon |
| Pings | In-app notice bar, phone push via companion; no OS notifications today | Same, plus optional toast |
| Test adapters | Xcode, `simctl`, `devicectl`, TestFlight upload | iOS build/install/TestFlight shown as unavailable; Android, web, backend, embedded and Windows desktop work |

The CLI and plugin also need small Windows fixes. Both run on the Mac too, so they are fixed in the existing repo:
- `kb.py` locks with `fcntl`; Windows needs `msvcrt`.
- One command runs with `shell=True`.
- `hooks.json` and `bin/kb` call `python3`, which often doesn't exist on Windows (`py -3` does).
- The crew directory defaults to `~/Library/…`.

**Biggest finding:** most of the engine logic (factory, crew, remote server, actions, voice brain, test delivery,
~6,500 lines in files without SwiftUI, plus logic inside larger view files) lives in the **app target**, tied to
`AppModel` and AppKit. That is the code to move into a shared core before Windows can reuse it.

## 2. Proposed architecture

```
            ┌────────────── shared (Swift package, in the kb repo: kb/core) ──────────────┐
            │ KBCore (exists): data, rules, parsing, protocol, state machines              │
            │ KBEngine (new): factory, crew & sessions, actions, companion API,            │
            │   voice brain & realtime relay, test delivery. No UI. Talks to the OS only   │
            │   through adapter protocols: SecretStore, SpeechIn/Out, AudioIO, FileWatch,  │
            │   ProcessRunner, Paths, Notifier, TLSServer, ScreenCapture                   │
            └───────────────┬───────────────────────────────────────────┬─────────────────┘
       macOS adapters + SwiftUI (in process)                Windows: engine host (Swift) + Windows adapters
                                                                   │  local JSON-RPC (the remote API)
                                                            Windows UI shell (WinUI 3, C#)
```

- **One engine, two hosts.** KBEngine runs inside the Mac app as today. On Windows it runs as a small Swift host
  process (`mindwheel-engine.exe`) that also serves phones. The Windows UI talks to it over the same protocol the
  Android app already uses (`docs/remote-api.md`), on localhost with a local token. That protocol already covers
  nearly everything ("everything controllable from the app"), so the Windows UI is mostly a desktop client of a
  contract that exists and is tested, and Mac, Windows and phones stay in step.
- **The Windows shell owns what needs WinRT:** speech recognition and synthesis, audio capture with echo
  cancellation, screen capture, toasts, the notification-area icon, Credential Manager. It provides these to the
  engine as adapter services over the same local channel. A pure-Swift Windows adapter is used where it is simpler
  (paths, process launching, file watching, DPAPI).
- **Data stays as it is.** The same files and layout under `%USERPROFILE%\knowledgebase`, `~` in kb.json. Add
  `.gitattributes` (`* text=auto eol=lf`) to `knowledgebase/` folders so CRLF never enters shared files. Add checks
  for file names that Windows rejects or folds by case. Mac and Windows users then share team knowledge through the
  repositories' Git exactly as today.

### UI technology: options

| Option | Shared code | Native feel, voice/audio APIs | Risk |
|---|---|---|---|
| **A. WinUI 3 (C#) shell + shared Swift engine** *(recommended)* | All engine and core logic shared | Best: first-class WinRT speech, audio, capture, toasts, Credential Manager | Two languages. Swift on Windows must carry the engine; its TLS server and WebSocket client need a spike (step 0) |
| B. Everything in Swift (UI via swift-winrt/WinUI) | Maximal | Native, but Swift WinUI bindings are thin and poorly documented; no designer | High: UI tooling immaturity on a 40k-line app |
| C. Everything in .NET (port core and engine to C#) | None. Two engines kept equal by protocol tests and fixtures, as Android does | Best | Every engine change done twice forever; drift |
| D. Cross-platform UI (Tauri/Electron, Flutter) | Engine shared if A's engine host is used; UI rewritten anyway | Speech and audio through plugins, weaker | Non-native look; still needs native audio |

**Recommendation: A**, with **C as the fallback** if the step-0 spike shows that Swift on Windows can't host the
engine reliably (TLS WebSocket server, URLSession WebSockets, Process with stream pipes, file watching). I can't
confirm the current state of SwiftNIO/NIOSSL and Foundation networking on Windows from here, so that is checked
before anything else.

## 3. Plan (each step ends with green tests and your review)

0. **Spike (Windows machine needed).** Swift toolchain on Windows. Check: build KBCore; a TLS WebSocket server
   that the Android app pairs with; spawning `claude` with stream-json pipes; file watching. A WinUI 3 window that
   calls the engine. Output: go A or fall back to C.
1. **Shared core extraction (kb repo, Mac unchanged for the user).**
   - Move KBCore to `kb/core` as its own Swift package and add KBEngine.
   - Move the factory, crew/sessions, actions, companion API, voice brain/relay and test delivery out of `AppModel`
     behind adapter protocols, with the Mac adapters in the app.
   - Replace CryptoKit with swift-crypto where shared.
   - CLI and plugin Windows fixes: locking, `python` launcher in hooks and `bin/kb`, crew path.
   - Run `swift test`, the CLI tests and a Mac smoke run after each move.
2. **Windows shell and Plan mode.**
   - Engine host, local channel, WinUI navigation (Plan/Build, the project switcher, sidebar order).
   - KB entries and editor, meetings and Meeting Companion (WASAPI loopback, transcription), facts with tags,
     links, graph and quiz, follow-ups, reminders, inbox, backlog overview, goals.
   - Onboarding's first screens.
3. **Build mode and the factory.** Claude Code sessions, the overview session, strategies and roles, review UI,
   architecture scans, the factory with its rules, run modes and pings when it needs you.
4. **Companion server and Test menu.**
   - Phones pair with the Windows app over LAN or Tailscale, unchanged.
   - Test menu: detection, adapters, checklist, saved preferences, review cards, preview pages.
   - iOS build, install and TestFlight shown as unavailable with the reason, from the AI compatibility check.
5. **Voice.**
   - Keyless engine: Windows recognition and synthesis with voice choice, sentence-by-sentence replies, barge-in.
   - API engines (Gemini Live, OpenAI Realtime, Grok Voice) through the shared provider layer, with keys in
     Credential Manager, relay for phones, and fallback to keyless.
   - The API option is prominent in onboarding and settings.

**Tests:**
- **Shared core and engine:** `swift test` on Mac and Windows CI.
- **Adapters:** a Windows test project.
- **Companion connections:** pairing and calls against the Windows host, reusing the Android protocol fixtures.
- **Voice:** engine choice and fallback, key handling.

## 4. Open questions for you

1. **UI technology:** A (WinUI 3 + shared Swift engine), or C (all .NET, no shared code)?
2. **A Windows machine to build and test on:** a Windows PC, a VM (Parallels on this Mac runs Windows 11 Arm), or
   GitHub Actions Windows runners. WinUI and Swift-on-Windows builds can't run on macOS. Without one I can write
   code and its portable tests, but not run the Windows app.
3. **Where the shared core lives:** `kb/core` in the existing repo, which the Windows project uses by path/Git URL
   (proposed), or a third repository.
4. **Natural voices:** Windows' newest "natural" voices may not be exposed to apps through the public speech API. I'd
   use the standard voices and check in step 5 whether the natural ones can be offered.
