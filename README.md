# MindWheel for Windows (desktop shell)

The Windows desktop app of MindWheel: a WinUI 3 (Windows App SDK) shell that talks to `mindwheel-engine.exe`, the shared
Swift engine, over a local WebSocket using the same protocol as the phones. The contract is
`kb/docs/engine-host.md` plus `kb/docs/remote-api.md` in the Mac repository. The plan behind it is
[docs/PLAN.md](docs/PLAN.md) (option A).

```
mindwheel-engine.exe  ◄── ws://127.0.0.1:<port>, token from engine.json ──►  MindWheel.exe (this repo)
   KBCore + KBEngine (Swift)                                                  WinUI 3 views
   phones over TLS                    requests both ways                       view models (portable, tested)
   factories, sessions, actions       platform.* requests: shell answers       Windows speech, audio, OCR, toasts
```

## Projects

| Project | Target | Builds on a Mac | What it holds |
|---|---|---|---|
| `src/MindWheel.Client` | `net10.0` | yes, tested | Protocol messages and models, lenient JSON readers, binary frames, the two-way RPC channel, event bus, engine discovery and start (`engine.json`), connection state machine and reconnect backoff, the platform-service dispatcher (`platform.*` → `IPlatformServices`), the action runner and catalog (forms from JSON schema), factory and project drafts, app structure and session grouping, chat log, the keyless voice machine and engine choice. |
| `src/MindWheel.ViewModels` | `net10.0` | yes, tested | A view model for every screen (list below), the shell (navigation, Plan/Build, project switcher, notice bar, connection), the wrapping-layout arithmetic. CommunityToolkit.Mvvm. |
| `src/MindWheel.Platform.Windows` | `net10.0-windows10.0.19041.0` | compiles (as a check); not run | `IPlatformServices` with WinRT and WASAPI: continuous dictation (`Windows.Media.SpeechRecognition`), sentence-by-sentence speech with barge-in stop (`Windows.Media.SpeechSynthesis`), microphone level for barge-in, microphone and loopback capture (NAudio), screen text (`Windows.Media.Ocr`), toasts (App Notifications), folder picker, Credential Manager for voice API keys, the sign-in start entry. The voice screen's device (`WindowsVoiceDevice`). |
| `src/MindWheel.App` | `net10.0-windows10.0.19041.0`, WinUI 3 | C# compiles as a check; XAML not compiled | The window, page templates bound to the view models, wrapping chip layout, list/detail split that decides by its own width, fact graph canvas, notification-area icon, "keep working in the background". |
| `tests/MindWheel.Client.Tests` | `net10.0`, xUnit | yes | Protocol round trips against remote-api.md shapes, RPC channel both ways (timeouts, errors, drops, concurrency) against an in-memory engine, engine discovery, connection and reconnect, platform dispatcher, actions, factory and project drafts, structure, voice. |
| `tests/MindWheel.ViewModels.Tests` | `net10.0`, xUnit | yes | Every screen's behaviour, the shell, onboarding, voice engine selection and fallback, layout arithmetic, and one end-to-end run of the window over the real connection. |
| `tests/MindWheel.Integration.Tests` | `net10.0`, xUnit | yes, with the engine | The real client and view models against the real `mindwheel-engine`; skipped unless `MINDWHEEL_ENGINE` points at the binary. |

Solution files: `MindWheel.slnx` (everything; Windows), `MindWheel.Portable.slnf` (the portable layers and tests; any OS),
`MindWheel.WindowsCheck.slnf` (portable layers plus `Platform.Windows`, compiled off Windows as a check).

## What is verified on macOS (2026-12-18, .NET SDK 11.0.100)

- `dotnet test MindWheel.Portable.slnf`: **403 tests pass** (156 client, 247 view models); the 38 integration tests skip
  unless `MINDWHEEL_ENGINE` is set. The net10.0 test projects run on the .NET 11 runtime through `RollForward=Major`.
- **Against the real engine** (`engine/`, built with `swift build` from kb `core/` as of 2026-12-18):
  `MINDWHEEL_ENGINE=<path to mindwheel-engine> dotnet test tests/MindWheel.Integration.Tests` passes **38 of 38**. Each
  test starts the engine with the shell's own locator on a throwaway knowledge base, data folder and **home folder**
  (`HOME`, `CFFIXED_USER_HOME`), with `--plugin` pointing at the kb repository next to this one (`MINDWHEEL_PLUGIN`
  overrides). The isolated home holds a **stub `claude`** (`tests/MindWheel.Integration.Tests/Stub/claude`:
  `--version` 99, `auth status`, stream-json sessions, a reply with a choices block when a message says ASK, a crew order to archive itself when it says WRAP UP, an 8-second turn when it says SLOW), so the
  engine never finds the user's own Claude Code; the session tests refuse to run unless `desktop.tools` reports the
  stub. Covered:
  - Plan: discovery from engine.json and reuse of a live engine, `hello` as a desktop (with `features`), `app.structure`,
    `entries.list`, `entry.new/get/save`, `desktop.state` and its event, `settings.get/set`, `desktop.tools`, an
    `unavailable` method, the engine calling the shell (`platform.voices`, `desktop.show` after `app.show`), a phone
    pairing through the shell's TLS front; `usage.get`, `instances.list`; facts waiting for approval across scopes
    (`facts.pending`, `facts.decide`); meeting notes listed and their summary edited (`meeting.notes`,
    `meeting.notes.save`); Architecture's diagrams gathered from its notes; `sharing.defaults`.
  - Build: `sessions.list`, `session.new` in Plan and Build, `session.get/send`, a session that asks (choices) →
    `platform.notify` `session:<id>`, `desktop.needsYou` and `desktop.state.needsYou`; answering the question from
    its buttons in the chat and from Waiting on You, and `session.dismissQuestion` (the question then stays in the
    conversation marked `dismissed`); a session that asks to be archived (`asksArchive`) kept open from the chat,
    kept open by Waiting on You's X, and archived from Waiting on You (`session.archiveAnswer`); a message queued behind a slow turn taken back with Esc
    (`canTakeBack`, `session.cancelMessage`: Cancel and Edit puts it back in the box before what was typed); `session.keeping` (incognito),
    archiving and bringing back (`session.restore`); `session.to_build` → `desktop.show {screen: "session", id}`,
    `session.archive`, `assistant.open`; the Build sessions list and chat view models (send, retry, stop) on the
    stub; `factory.config.get/save/delete`, `factories.status`, `factory.board` and the factories page's board, and
    the factory editor; `projects.config.save` (new project, add and delete a scope through the Projects editor);
    `test.detect`/`test.status` with an iOS target reporting `unavailable`; `test.sources` (with `checked`, and Build waiting until it is known), `test.log` and
    `test.remove`; `test.send` of an APK delivery; a terminal session found in a project's folder (`outside.list`), read and followed live (`outside.get`), carried on together, and what is then written in the terminal arriving as the user's own (`from.kind` `outside`); `factory.item.done`'s answer in the notice bar; the always-allowed tools listed and removed in Settings (`tools.always_allowed`); Work Item States rules added, changed and removed (`tracker.rules`), a rule that moves to a board column (`action: column`) read back and opened in the editor, and `session.tracker` for a session that doesn't ask (a state, a `column`, and `dismiss`); Settings → Notifications read, changed field by field and sent a test notification as a `platform.notify` (`notifications.rules`; the test starts from and puts back the default rules, which the engine keeps in its preferences beyond the throwaway home); updating MindWheel: `app.update.check` and `app.update.install` answered through the window's updater (`platform.update.check`/`install`, a fake feed and setup file: downloaded, checked against its SHA-256, started with the silent switches, then quit, the engine reaching `restarting`), and a copy that can't update itself saying why; `skills.list` from the plugin; and every Build screen loading
    (overview, My Work, factories, strategies, testing, backlog, pull requests, project, sessions, assistant).
- `swift build` and `swift test` in `engine/`: **26 tests pass** (the host's restart and successor, and updates through the shell, included).
- `dotnet build MindWheel.WindowsCheck.slnf`: `MindWheel.Platform.Windows` **compiles** against the real WinRT
  projections and the Windows App SDK (Directory.Build.props turns on `EnableWindowsTargeting` and skips the
  Windows-only packaging tools off Windows), 0 warnings.
- The app's C# (window, code-behind, controls, services, tray, preview and diagram windows, single-instance
  `Program`) was compiled in a scratch project with stubs for the XAML-generated parts. **The XAML itself has not
  been compiled**: the WinUI XAML compiler only runs on Windows. Instead, a script checked every template against the
  compiled view models: each `x:Bind` path and function, each `x:DataType` against its list's item type, each
  `Tag="…" Click="OnCommand"` against a `…Command` that takes the item, each event handler in the code-behind and
  each resource key. It found no problems, and all six XAML files parse as XML.

Nothing has run on Windows. Speech, audio, OCR, toasts, the tray icon, the certificate store, WebView2 and every
page's look are untested.

## Building and running on Windows

Prerequisites:

1. Windows 10 2004 (19041) or later, x64 or ARM64.
2. .NET SDK 10 (or Visual Studio 2022 17.14+ / 2026 with the "WinUI application development" workload, which brings
   the Windows App SDK tooling). The Windows App SDK runtime is carried along (self-contained), so users don't install it.
3. The engine: `mindwheel-engine.exe`, built with the Swift toolchain for Windows from the kb repo (`kb/core`), placed
   next to `MindWheel.exe`. Without it the window says "MindWheel's engine isn't installed".
4. For the engine's work: Claude Code for Windows, which needs **Git for Windows**, and the **Python launcher** (`py -3`)
   for the `kb` CLI.
5. For voice: Settings → Privacy & security → Speech → **Online speech recognition** on, and the speech pack for your
   language (Settings → Time & language → Speech).

```powershell
dotnet test MindWheel.Portable.slnf
dotnet build MindWheel.slnx -c Debug -p:Platform=x64
copy path\to\mindwheel-engine.exe src\MindWheel.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\
src\MindWheel.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\MindWheel.exe
```

Or open `MindWheel.slnx` in Visual Studio, set `MindWheel.App` as the start-up project and platform `x64`, and run.

The app reads `%APPDATA%\MindWheel\engine.json`; when there is none, or its pid isn't running, it starts
`mindwheel-engine.exe --parent <pid>` and waits up to 10 s. It then says `hello` with
`{"token", "client": "desktop", "platform": "windows"}` and answers the engine's `platform.*` requests.

### The setup file

`installer\build.ps1` builds `artifacts\MindWheel-Setup-<version>-x64.exe`: the app (self-contained), `mindwheel-engine.exe`
with the Swift runtime beside it, and the plugin in `plugin\`, packed by Inno Setup 6 (`installer\MindWheel.iss`). It needs
the .NET 10 SDK, the Swift toolchain for Windows and Inno Setup, and kb next to this repository (or `-Kb <path>`). The
setup installs for the current user without administrator rights, adds a Start menu entry, and offers to install Git
for Windows, Python and Claude Code with winget when they are missing. The workflow's `installer` job builds it on every
push and attaches it to the release for a `v*` tag. It isn't code-signed, so SmartScreen asks once ("More info → Run
anyway"). The plugin's version (kb's `plugin.json`) is stamped into `MindWheel.exe` (`-p:Version`), which compares it
with the release feed. For MindWheel to update itself, the feed's `windows` download needs a `sha256` of the setup file.

`.github/workflows/windows.yml` builds the full solution for x64 and ARM64, runs the tests and publishes an unpackaged
x64 build. It is written, not run.

## Screens

Every screen has a view model (tested) and a template in `src/MindWheel.App/Views` (checked against the view models,
not compiled yet).

| Area | Screens |
|---|---|
| Shell | Sidebar from `app.structure` with group headings and needs-you badges, Plan/Build switch, the project picker (per project "All", its scopes and combined scopes, then New Project…, New Scope…, the project's settings, Edit Projects), the open MindWheel's name, Waiting on You with its count, facts to approve, the usage button and popup, the limit bar while a usage limit holds, the update offer, notice bar and connection bar in the layout, voice/assistant/actions/settings buttons, notification-area icon. |
| Plan | Today (tick items, morning routine, syncs), Reminders, Goals (progress, coach, status), Project (what needs you, scans, pull, sync), Sessions (by kind, Older and Archived folded, links open their screen, an Incognito switch when starting), Notes (open and filed, add to one, discuss, sort), any KB section (Inbox, Decisions, Discussions, Ideas, Research, References, Overview, custom ones) with search, tag chips, section commands and the entry editor (sharing, what its session suggested), Architecture (notes, their Mermaid diagrams in a window of their own, saved artifacts), Facts (proposed facts, graph, quiz), Proposed Facts across scopes, Follow-ups, Meetings (calendar, and every meeting's notes and summary by kind and date, editable), the Meeting companion, Backlog (proposals, implement, MindWheel's own tracker), Pull requests (votes, threads, sessions to fix). |
| Build | Overview (my work beside the overview session), My Work, a scope's sessions and the archive (leads with helpers, new session or lead, Questions, the picked row highlighted; sessions started in a terminal or Claude desktop, followed live and drawn like a session, with the session reply box, and a filter beside the list's title to show or hide those from the terminal, Claude desktop or other apps, the same choice as in Settings), session panes (Open Beside/Below), the chat (choice buttons, multi-choice Send, dismiss a question, questions from the overview session, queued messages, who sent a message, folded steps, day and time marks, previews in a window, find, the `/` skill list, long pastes (a token `[Pasted text #1 · 23 lines]` at the cursor, Backspace or Delete takes it whole, sent in its place as a `<pasted-text lines="23">` block; in the conversation a pill where it was pasted with its first line, a click opens it in place with Collapse and Copy), incognito, denials with Allow for This Session and Always Allow, the work item board question ("Move #N on the board?" with an X that closes it without moving, the item, "<type> · <state> · column <column> · <tracker>" and what happened; "Move to <column> (stays <state>)" or "Set to <state>", Another Column or State… with Columns and States, Leave It; "Remember:" just this once or every time), the view going to the end when your own answer (an option, Approve) starts a turn and otherwise following only while at the end, the PR outcome's Keep/Archive/Clean Up, a folder it works in that isn't a project ("Add <name> as a project?", one quiet line "In …/<parent> · …" with the whole path in its tooltip, an X that is Not Now; Add as a Project, Add to <scope>, Not Now and a quiet Never for This Folder, wrapped and left-aligned), suggestions as cards (the title line and one line of detail with the rest in the tooltip, a click opens the entry; Add and Dismiss under it and a quiet "Add with a Note…" that opens the note field, "No Note" to close it; the same on an entry's page), the usage limit line, and in the overview session and leads a Waiting on You panel docked at the top, above the input or down the right side, moved by its grip or menu and resized by its edge) with its header actions (Strategy, Test, "Comments (n)" while its pull request has open threads, drafts included: a click shows them above the conversation to reply, resolve, won't fix or reopen, and the arrow hands them to Claude in one of the three `pr.comments.handle` ways; Session), Software factories (questions in Markdown with their previews, their options as buttons ("Move to Done" and "Keep in review" for merged work, Yes and No) and a field for your own words, and Dismiss: Let It Decide, Move to Done on cards in In review and Needs you, a gently pulsing green dot on a card whose session works and, in Working, what the others wait for instead ("Idle: …", "Stopped: …", "Waits for its pull request to be merged"), where the code is only once it is known (never "Not known"; in Working only once it reached a pull request or a branch), start/pause/stop, Keep Running/Stop Now while it finishes, its board with lanes, Ask MindWheel about it) and the full factory editor (with how work is delivered, and "Ask me before moving merged work to Done", off by default), Strategies, Testing (build from a session, the answer found before shown at once and Build waiting until it is known, "Builds: <target> from …" above each Build, targets with their step and Stop, builds with why one failed and what to try, older builds folded with Delete Older Builds, Fix It in a session, the log, Fix Testing, Restart MindWheel). |
| Other | Waiting on You (every question with its buttons and a reply box, also when the options came from a plain list it asks to pick from or only from the list's `question`; a session with nothing to answer isn't shown, and one whose reply asks without options says "Waiting for your reply" on its row instead of Needs you, refusals with Always Allow, the board question with its own buttons, finished pull requests, factories' questions), Projects editor, Settings (Restart MindWheel, Check for Updates (the offer under the toolbar has Update and Restart for an installed copy: download, SHA-256, signature, silent setup, restart, with the progress in the same bar and Try Again when it fails; an update a phone starts shows there too), Always Allowed with Remove, Notifications: a switch per kind with its line, only when MindWheel isn't in front, at most one per session, quiet hours with two times, muted projects, Send a Test Notification; hidden with an engine without `notifications.rules`), Work Item States (rules by project, All projects first, edited in the page; Do: Move on the board / Ask me / Leave it, Move to listing the board's Columns and the States), Skills & Plugins (skills with drafts, plugins, MCP tools), MindWheels (switch, create), Sharing defaults, Network (the owner's side: requests, people, invitations), Onboarding, Voice, Assistant, All actions (forms from `actions.list`). |

UI rules from the Mac apply: chip rows wrap whole chips (`WrapLayout`, arithmetic in `FlowLayoutMath`, tested);
button rows wrap (`WrapPanel`); list/detail pages decide by their own width (`AdaptiveSplit`, `AdaptiveCardRule`);
lists and empty states are top-aligned; messages go in the notice bar; session actions are in the chat header.

## Stubbed, simplified or untested

- **XAML** never compiled; expect a first round of x:Bind fixes. Some bindings use `{Binding}` (ComboBox and ListView
  selections), which needs the view models to stay reflection-bindable (no trimming/AOT).
- **Echo cancellation** (`aec`) is not set up: capture uses the default communications endpoint as is.
- **Phones' TLS front**: the relay (`PhoneFront`, portable) is tested with TLS on macOS; the Windows certificate store
  part (`StoreCertificateSource`, `CurrentUser\My`, non-exportable CNG key) is not run.
- **Entry body** is plain text with a Markdown editor box. Replies and factory questions show Markdown's emphasis, code, headings, bullets and links (`MarkdownText`), not tables or images. Test deliveries for this PC open in
  the browser; a reply's previews open in a WebView2 window that `preview.get` serves.
- **Not on Windows yet**: the guest side of Network (finding, coupling to and using another MindWheel's factories; the
  Mac does it with Bonjour and `platform.dialer`), meeting review (`meeting.get`/`review.*`), item chats (the
  `entry.ask` action stands in), Architecture's Docs tab, choosing several entries at once, and keeping the pane
  layout across launches.
- **Fact graph**: ring layout by tag, at most 80 facts, one `fact.links` call per fact.
- Icons and logo come from `branding/` (see `branding/BRAND.md`): `Assets/MindWheel.ico` is `branding/app-icons/windows/mindwheel.ico`
  (16–256 px, the exe and window icon); `Assets/MindWheel.svg` and `MindWheel.png` (256 px, also the notification-area
  icon) are the mark. The app is unpackaged, so the MSIX tiles in `branding/app-icons/windows` aren't used yet.

## Contract (engine-host.md, rewritten 2026-11-24) and how the shell follows it

- Secrets: voice API keys are written to `MindWheel/voice-api/<provider>` (UTF-8, user `MindWheel`, local machine).
- Phones: `platform.phones.listen`/`stop` run the TLS front (SslStream, self-signed ECDSA P-256 in `CurrentUser\My`,
  fingerprint = SHA-256 of the DER, lower-case hex); each phone is forwarded to `ws://127.0.0.1:<port>/phone` with
  `Authorization: Bearer <token>` and `X-MindWheel-Peer`, relayed message by message, both ends closed together.
  `platform.network.addresses` lists private LAN, Tailscale and the MagicDNS name; `platform.network.changed` is sent
  on network changes.
- One owner of the microphone: while the Voice screen talks or a meeting captures the microphone,
  `platform.speech.start` answers `unavailable` ("The microphone is in use").
- `desktop.state`: `needsYou {count, items[]}`, `factories[]` as `factories.status`, `loadError` (offers another
  folder via `settings.set knowledgeBase.path`); the `desktop.state`, `desktop.needsYou`, `desktop.show` and
  `remote.changed` events are followed. Scope changes use `desktop.scope`.
- Onboarding and Settings use `desktop.tools` (with `refresh: true` to check again), `knowledgeBase.path`,
  `remote.status`, `remote.pairing.show/hide`, `remote.device.rename/remove`, `remote.enabled`, `remote.port`,
  `user.name` and `plugin.path`. The QR code is `pairing.invite.url`, which arrives by `remote.changed`.
- Toast actions are `<screen>[:<id>]`; a click shows the screen (as `desktop.show`) and sends `platform.notify.clicked`. `prs` opens
  the pull requests. The engine on Windows can't tell whether the window is in front, so the shell holds a toast back
  while it is and the rules say "only when MindWheel isn't in front" (`ToastGate`); a test notification from Settings shows anyway.
- `platform.screen.text` reads every display (primary first), `primary`, or display `1`…`n`.
- `unavailable` errors show their message as is.
- Deliveries: a Windows client shows every delivery and review card but never installs an apk or TestFlight build; it
  offers "Send to phone" (runs `test.deliver` for that target again; a review card's `install` is labelled the same).
- Single instance (`Program.cs`, `AppInstance`); a live engine from engine.json is reused when its pid runs and its
  port answers; an engine.json newer than the shell knows says "Update MindWheel".
- Updating MindWheel (engine-host.md, Updating MindWheel): the shell starts an installed copy's engine with `--app-version`
  (its `hello.appVersion`); the engine's `AppUpdating` (`ShellUpdater`) asks the shell with `platform.update.check`
  (`{running, available, latest{version, title, notes[], beta}, canInstall, reason?}`) and `platform.update.install`
  (`{version}` → `{started, version}`), and the shell sends `platform.update.progress` (`{version, phase, fraction?,
  message}`) for every step, also of an update started in the window. `AppUpdater` (portable, tested) reads the feed's
  `windows` download with its `sha256`, streams it to `%LOCALAPPDATA%\MindWheel\Updates`, checks the SHA-256, and
  `WindowsUpdateHost` checks the setup file's Authenticode signature against the running MindWheel's (a signed copy
  only installs the same publisher's; an unsigned one relies on the checksum), starts it with `/VERYSILENT
  /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /CLOSEAPPLICATIONS /MERGETASKS=!tools /UPDATE=1` and quits. The setup file
  waits for the window's `MindWheel.Shell` mutex to go, stops the engine, installs and opens MindWheel again
  (`/UPDATE=1`). A copy without the setup's `unins000.exe` beside it (a development build), or one whose folder can't
  be written to, says so instead of installing.
- `audio` frames: `{"kind":"audio","source":"system","format":"pcm16k","seq"}` from 0 per capture; voice frames are
  `pcm24k`.

## Engine-side issues found by the integration tests (2026-11-24)

All fixed in the engine the same day, and the tests run without workarounds:
- `sessions.list` gives members `lead`.
- `work.startable` is in the engine. It shows the user's own work unless asked for `meAndUnassigned` or `everyone`.
- `tracker.items` waits for a fresh backlog after a change.
- `prs.list` is empty for scopes without Azure DevOps.
- `test.status` detects targets the first time and carries a `note` when no repository is on the machine.
- `MINDWHEEL_CLAUDE` / `--claude` point the engine at another `claude`.

Still untested: `desktop.state` sent when a factory asks a question. That needs a running factory whose session
calls `kb factory ask`.

## First Windows test session: checklist

1. `dotnet test MindWheel.Portable.slnf` passes on Windows too.
2. `dotnet build MindWheel.slnx -p:Platform=x64`: fix the XAML compiler's errors (x:Bind types, resource order, the
   two-way `{Binding}` selections).
3. Start without an engine: the connection bar says the engine is missing, with the reinstall tip; Try again works.
4. Start with `mindwheel-engine.exe`: engine.json is read or the engine is started; `hello` succeeds; the sidebar and
   project switcher fill; Plan/Build switches and the engine hears `desktop.mode`.
5. Resize to ~350 px wide on every page: nothing clipped, chip and button rows wrap, list/detail shows one at a time
   with Back, lists and empty states sit at the top, no horizontal scroll.
6. Open each Plan and Build page; run one action on each; a risky action asks in a dialog.
7. Factory editor: load, change, save; a bad value shows the engine's message. Projects editor: add a folder with the
   picker (path stored with `~`), remove a scope (asks first).
8. Voice, keyless: allow the microphone, turn on Online speech recognition, talk; replies are spoken sentence by
   sentence; talking over a reply stops it (barge-in). Then save an API key in Settings and check the key lands in
   Credential Manager (`MindWheel/voice-api/openai`, user `MindWheel`) and the engine uses it; break the key and check
   the fallback notice.
9. Platform services from the engine: `platform.voices`, `platform.speak` + `platform.speak.done`,
   `platform.speech.start` events, `platform.notify` toast and click, `platform.pickFolder`, `platform.screen.text`,
   `platform.audio.capture` microphone transcript and loopback frames.
10. Close the window with "Keep working in the background" on: it hides to the notification area, the engine keeps
    running, the tray menu reopens it and Quit exits. With it off, closing quits and the engine exits after 5 s.
11. "Start at sign-in" writes and removes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MindWheel`.
12. Kill the engine while connected: the bar shows reconnecting with 1, 2, 5, 10 s waits, the engine is started again,
    pages reload.
13. Settings → Phones: turn phone access on, check the Windows Firewall prompt, the certificate in
    `certmgr.msc` (Personal, "MindWheel phones"), pair the Android app over Wi-Fi and Tailscale, rename and remove it.
14. Launch MindWheel twice: the second launch brings the first window forward and exits.
15. Restart MindWheel (Settings, or a phone's `app.restart`): the engine starts its successor and the window
    reconnects to it; with unsaved work it asks first.
16. A session's previews and an Architecture diagram open in WebView2 windows; the diagram follows light and dark.
17. Usage: after a turn the toolbar shows the fullest window; at a limit the bar shows across screens and every message
    box locks with when it resets.
18. Session panes: Open Beside and Open Below from a row's context menu; at ~350 px they stack one below the other.
19. The update check at launch: with a newer version in the feed the offer shows under the toolbar; Skip This
    Version hides it.
20. Update and Restart from an installed copy (and from a paired phone): the bar shows downloading, checking,
    installing and restarting; MindWheel quits, the setup runs without a window and opens it again on the same port,
    and the phone reconnects and sees the new `appVersion`. A feed whose `sha256` doesn't match says so with Try Again.
