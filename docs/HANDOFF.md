# Hotline handoff

Start here. Hotline is a Windows 11 app that takes over the Copilot key: a native WinUI 3 popup that chats with Claude Code,
Codex, agy (Antigravity), Anthropic, Gemini, OpenAI-compatible or local servers, configured by files in `%USERPROFILE%\.hotline`.
**State (2026-12-12):** `main` has everything to #115: the 1.0 items (U usage meter #105, I local models #111), the
structural refactor (#110), 1.1 plugins (X, #112), Office text (H, #113), `hotline ask` (L, #115) and the 1.0 readiness
review fixes (#114, Neon verdict "ready after the blockers", blocker fixed). Stable v0.6.4; prerelease v0.7.23 is the last
0.7 Store build. Next: the owner's hand checks and 1.0 decisions ([Owner to do](#owner-to-do)). No open PRs. The laptop is
the development PC.

Then read `CLAUDE.md` (working rules). Docs: [README](../README.md) (users, Copilot key, translations),
[configuration.md](configuration.md) (every file and setting, file rules), [TESTING.md](TESTING.md) (tests and hand checks),
[RELEASING.md](RELEASING.md) (versions, signing, Store), [design-x-plugins.md](design-x-plugins.md) (1.1 plugins), [design-usage-meter.md](design-usage-meter.md) (1.0 usage meter),
[store/listing.md](../store/listing.md) (Store listing and submission guide).

**Contents:** [State](#state) | [Owner to do](#owner-to-do) | [Roadmap](#roadmap) | [New PC](#new-pc) | [Release](#release) |
[Refactor plan](#refactor-plan) | [Architecture](#architecture) | [Rules](#rules) |
[Working with agents](#working-with-agents) | [Useful commands](#useful-commands) | [Hard-won facts](#hard-won-facts) |
[Deferred](#deferred) | [Glossary](#glossary)

## State

| Item | Value |
|---|---|
| Stable release | v0.6.4 (GitHub). Pushes to `main` publish prereleases (v0.7.23 is the 0.7 Store build); **Actions › Promote** makes one stable |
| Branch | `main` (`version.txt` 0.7, 4,014 Core tests green); verify with `bash scripts/ci-local.sh --repeat 3`; `personal/gemini-web` is the owner's own build, kept merged with `main` (behind since #82; merge `main` into it only when asked), never merged into it |
| Store | **Hotline AI** `9PMW5CR6G3BC`; last upload 0.3.0.0; next: the 0.7.N.0 update ([Release › Store update](#store-update)), then 1.0 |
| Test PCs | Desktop: Windows 11 26H2 (build 26300), no NPU (no Click to Do), two monitors (3840x2160 at 150 % main, 1440x2560 at 100 % portrait); v0.7.15 installed, its settings.json still has `window.anchor.monitor: "active"`. Laptop (development PC since 2026-12-08, build 26300.9974): Copilot key, Click to Do shows no app actions at all (not even Paint's or Photos') while Settings › Apps › Actions lists Hotline's six, a Windows-side problem to recheck after Windows updates; local dev-signed builds (the release `Hotline.cer` isn't trusted there yet), agy 1.5.25, "Start with Windows" on (leave it) |

S1 replaced every config format with a versioned one, one writer (`SafeFile`), backup sets, `state.json`, toolbar v3 and a
one-time upgrade. Reviews: 2026-11-22 Sol, Argon, Astra and Neon; 2026-11-29 Astra (whole codebase, twice), Sonnet and agy
Neon; each PR since then one Neon or Opus pass; 2026-12-09 Opus over #83–#91 (7 findings, fixed in #97). Every confirmed finding is fixed with a test.

## Owner to do

0. If still wanted before 1.0: **Actions › Promote** v0.7.23 and the 0.7 Store update ([Release › Store update](#store-update));
   that tag predates the 1.1 code, so its bundle carries none.
1. Hand checks in [TESTING.md](TESTING.md): usage meter, local models (needs LM Studio or llama.cpp, [Item I plan](#item-i-plan-built-in-111-kept-for-its-setup-notes)),
   Settings › Plugins and the samples, Office and PDF attachments (one PDF each with Claude Code and agy: not yet tried with the real CLIs; Codex and local models get page images or OCR text), and [Terminal alias](TESTING.md#terminal-alias) (`hotline ask`
   from an installed build). The real-input check passed 20/20 on the #115 build (2026-12-12).
2. 1.0 decisions: `version.txt` 1.0 (the What's new text is ready in all 17 languages, #117; a native-speaker read is optional). `main`
   now also carries the 1.1 features X, H and L, so a 1.0 bundle built from it includes them.
3. **Actions › Promote** the 1.0 prerelease, then the Store update ([Release › Store update](#store-update)).
4. Back up `certs/release/` off the laptop: it is the only readable copy of the release certificate (the GitHub secrets
   can't be read back).

## Roadmap

| Milestone | Contents | Gate |
|---|---|---|
| **0.7 Store update** (now, v0.7.23) | Everything to #102: S1 file formats, E1 security, P1 memory, F1 chat basics, D2 support and accessibility, multi-monitor, mouse default, spoken answers | Owner hand check and promote; Store bundle; certification |
| **1.0** (built: U #105, I #111) | **I** local-model presets; **U** usage meter, built in ([design-usage-meter.md](design-usage-meter.md): the active connection's limits from each answer, on-demand checks, `usage` bar item); What's new written in all 17 languages (#117); `version.txt` 1.0 | Owner hand check, promote, Store update |
| **1.1** (additive, free under the format rules; built: X #112, L #115) | **X** plugins, first in 1.1 ([design-x-plugins.md](design-x-plugins.md): `meters` and `text` capabilities, Settings › Plugins, the service-status demo; merged in #112); **N** profiles, sync, themes; **K** read-aloud; **L** [`hotline ask` CLI](design-ask-cli.md), MSIX console host built, [installed-alias checks pending](TESTING.md#terminal-alias); **J** web search and MCP gallery; Windows agent connectors (`odr.exe mcp list`, build 26220.7262+, preview if untested) | Per feature |
| **1.1 · H** (#113, PDF #118) | Word, Excel, and PowerPoint files attach as plain text. PDFs go whole (no extraction): native document input on the Claude, Gemini, and OpenAI-compatible APIs, a saved file for agy, an inline document block for Claude Code; Codex (live test: it can't open PDFs) and local servers get the first 10 pages as images, or their OCR text for a text-only model (`chat.ocr`; off refuses with "can't read PDF files"); built for 1.0 on `feat/pdf-pages`. | Office attachment hand check in [TESTING.md](TESTING.md#chat-attachments-voice-tools-and-stability) |
| **Maintenance** | Refactor step 5 ([Refactor plan](#refactor-plan)); older hand checks (mixed scaling, Click to Do on a Copilot+ PC) | — |

Formats are settled since S1: a compatible change is free, a breaking one needs a version bump and a conversion.

### Item I plan (built in #111; kept for its setup notes)

The "Local model" type defaults to `http://127.0.0.1:8080/v1`, lists models from `/v1/models` and has no first-run help.
1. Presets in Settings › Add: "LM Studio" (`127.0.0.1:1234/v1`) and "llama.cpp" (`127.0.0.1:8080/v1`), filling name and
   endpoint of the one Local type.
2. The first-run card probes those loopback addresses (short timeout, never the network; extra ones in a file setting
   `chat.localServers`) and offers each server that answers. Open question: probe on every first-run card (recommended:
   loopback only, cheap) or only on a button.
3. When `contextWindow` is unset, read it from llama.cpp `/props` (`n_ctx`) or LM Studio `/api/v0/models`.
4. A refused connection says how to start that server.
5. A Guide section in all languages and TESTING.md checks. Core tests use fake servers.

Setup: `winget install ElementLabs.LMStudio` (Developer › Start server) or `winget install ggml.llamacpp`
(`llama-server -m model.gguf -ngl 99 -c 16384`); both run on AMD GPUs through Vulkan. Never Ollama.

## New PC

Everything except secrets and per-PC data comes from git. On the new PC:

1. Install the .NET 10 SDK (10.0.404 or later), Git for Windows (bash, openssl), `gh` (signed in), Python 3 (for
   `scripts/insert-translations.py`), and the CLIs Hotline drives: Claude Code, Codex, agy (each signed in).
2. `git clone https://github.com/PMARC14/Hotline` into `%USERPROFILE%\Git\hotline` (capital `G`; agent worktrees go in
   `Git\hotline.worktrees\`), then `bash scripts/ci-local.sh` once.
3. `bash scripts/dev-cert.sh` makes this PC's dev certificate in `certs/` (one UAC prompt) for local installs.
4. Install the newest prerelease: trust its `Hotline.cer` once (Local Machine › Trusted People), then
   `Add-AppxPackage <bundle> -ForceApplicationShutdown`. Pick Hotline in Windows' Copilot key settings.
5. Optional: move Hotline's own data with Settings › Backup (export here, import there; API keys are never exported: enter
   them again in Settings › AI connections).

**Secrets** (never in git; listed so you know where to get them):

| Secret | Where | New PC |
|---|---|---|
| Release signing certificate (`CN=pmarc14 Hotline Dev`, to 2036-10-12, `.pfx` + password) | GitHub repo secrets `HOTLINE_SIGNING_PFX_BASE64` / `_PASSWORD` (CI signs with them; write-only); the only readable copy is `certs/release/` on the laptop: keep a backup off that PC | Not needed to build or release (CI signs). Copy it by hand only to sign locally with the release identity |
| Dev certificate (`certs/hotline-dev.pfx`, `.password`, `.cer`) | Each PC's own `certs/` | Make a new one with `scripts/dev-cert.sh`; never copy |
| API keys for Anthropic, Gemini, OpenAI-style connections | Windows Credential Locker of each PC | Enter again in Settings |
| CLI sign-ins (Claude Code, Codex, agy) | Each CLI's own store | Sign in again |
| Partner Center (Store) and GitHub accounts | Owner's accounts | Sign in |

Per-PC data that stays behind unless moved: `%USERPROFILE%\.hotline` (settings, connections, history: use Settings › Backup),
the Claude Code memory for this project (everything durable from it is in this file and `CLAUDE.md`).

## Release

A push to `main` that changes code builds a prerelease (docs, Store text and the Store-media scripts don't, and CI skips its Windows jobs for them). Install the newest (or `scripts/install.sh`), run
[TESTING.md](TESTING.md) › "Not yet checked by hand", then **Actions › Promote** with its tag.

**Signing, checked 2026-11-30:** CI signs with the release `.pfx` (repo secrets; no Artifact Signing variables are set). In
v0.7.9 the bundle and both inner packages carry that certificate (`CN=pmarc14 Hotline Dev`, to 2036) with a timestamp, and the
thumbprint matches the release's `Hotline.cer`. A local `scripts/install.sh` build uses the dev certificate instead (same
subject, other thumbprint), so a PC that has only run local builds must trust `Hotline.cer` before a release installs.

### Store update

The 0.7 update (owner steps; the listing text is ready):
1. `python scripts/check-store-listings.py` prints `ok` for all 17 files.
2. **Actions › Store › Run workflow** with the newest prerelease's version (for example `0.7.22`), *Submit* off; download
   the artifact `hotline-store-<version>.0`.
3. Partner Center: [store/listing.md](../store/listing.md) › Submission guide (text for every language; the uploaded
   pictures and trailer stay). New pictures per language, if wanted: `scripts/make-store-panels.sh` then
   `scripts/make-store-localized.sh` (they open the panel: ask first).

**For 1.0:** item I, What's new gains its sentence (translate the changed sentences), `version.txt` 1.0, merge (prerelease
v1.0.0), owner hand check and promote, then the steps above with `1.0.0`.

## Refactor plan

Steps 1–3 (JsonFile and StateStore, the PopupWindow split into Core `PanelGeometry` and friends, ToolbarSession) are done.
Step 4 (2026-11-30): `ToolbarModel` is one partial record in three files (model, `.Reading`, `.Writing`), and the shortcut
rules are `Windowing/PanelShortcuts` (was `Settings/ChatShortcuts`). The writer stays hand-formatted text (one row per line
for people editing the file); a `JsonObject` writer would lose that layout. Left:

| # | Change | Cost |
|---|---|---|
| 5 | `SettingsWindow` partials into page classes with a `SettingsPageContext`; shared CLI turn and API tool-round helpers; typed warning codes (the `ToolbarRenderer` split into `.Style` and `CustomButtonPicture` is done) | M |

Keep: config vs state separation, embedded defaults as the single source, pure toolbar planning in Core, launch-bound grants and
secret scrubbing, the single-`RichTextBlock` transcript.

## Architecture

- `src/Hotline.Core` (net10.0, no UI, unit-tested): `Activation/` (key events, `hotline://` planner, App Actions), `Backends/`
  (`ConnectionProfile`, catalog, CLI backends in `Agy/`, `ClaudeCode/`, `Codex/`; APIs in `Api/` on `ApiCommon`), `Chat/`
  (`ChatController`, `HistoryStore`, prompts, quick actions, memory), `Files/` (`IFileSystem`, `SafeFile`, `BackupSet`, `JsonMerge`, `JsonFile`),
  `Settings/` (`HotlineSettings`, `SettingsStore`, `LenientReader`, `SettingsService`, `SettingsSchema`, reset, package),
  `State/` (`StateStore` facade, `StateDocument`; one instance, created in `App`), `Tools/` (MCP host, rules, grants, secrets, `OdrDiscovery`), `Upgrade/` (`PreFreezeUpgrade`,
  `StarterFiles`), `Windowing/` (`PanelWidth`, placement, `PanelGeometry` with its seams, `PlacementTracker`, `PopupBlurPolicy`, spot policy, toolbar model, plan, layout, editor, `ToolbarSession`), `Defaults/*.json`.
- `src/Hotline.App` (WinUI 3, packaged MSIX): `App*.cs` composition root (upgrade → starter files → load → watchers),
  `PopupWindow` (WinUI shell; geometry in Core), `Windowing/WinMonitors`, `ActivationRouter`, `ToolbarRenderer`, `Chat/` (`ChatPresenter` and one class per job), `Settings/` (pages from
  `SettingsSchema`, toolbar editor), `Interop/` (tray, Copilot fast path, hotkey, selection reader).
- `schemas/` JSON Schemas (shipped in the package), `tests/fixtures/<family>/v<N>/` and `tests/fixtures/pre-freeze/`;
  `Defaults/*.json`, schemas and fixtures change together.

## Rules

- File formats, backups and the compatibility promise: [configuration.md › File rules](configuration.md). Every config write goes
  through `SafeFile.Replace` with a `BackupSet`; loading never writes; unknown keys survive; a newer file is never written.
- Owner preferences: anything configurable is a file setting even without UI; acrylic, compact, native UI; no Ollama; no
  native-speaker translation review, no RTL; GitHub releases go out as prereleases and the owner promotes; paid signing only
  if Hotline gets popular; Store bundles only when the owner asks (asked 2026-12-09 for the 0.7 update); Store uploads are by hand, never automated.
- Process: branch from `origin/main`, TDD in Core, build, adversarial review by another vendor for big or risky changes (one
  pass per PR series; none for small changes), **verify every finding against the code** (about a third are wrong), fix with
  a test, `bash scripts/ci-local.sh --repeat 3`, PR. Merges need green GitHub checks (ruleset, no bypass): ask the owner
  before lifting the required check. The owner merges unless they say otherwise.
- The owner's PC: no smoke tests; automated input only through `tests/input/focus.ps1` with the owner's OK for that run
  ([TESTING.md](TESTING.md) › Real-input checks). After an install or test, leave Hotline in the tray
  with the panel closed (`hotline://tray`); never open visible windows, type or use the clipboard without asking. UI changes
  are checked by eye by the owner (or `hotline://selftest` PNGs in `~/.hotline/logs/selftest/`), never by window rectangles
  alone. Restore changed config files byte for byte; backups go to a dated folder in `Downloads` and are deleted once
  proven good. Clean up worktrees, branches, artifacts and Downloads after work.
- New features get a Settings › Guide section (`Settings/Guide.cs` + `Guide_*` strings) and every new string is translated
  into all 16 languages before merge (`LocalizationTests` fails otherwise).

## Working with agents

- Reviews: Sonnet or agy Neon; Opus for deep ones (Win32 interop, security); Codex Astra only when the owner asks.
  Translations: agy Hydrogen (medium), checked for placeholders and for UI names quoted the way each language's own
  string has them; insert with `scripts/insert-translations.py <src/Hotline.Core/Text/Localization> <file.json…>`
  (`{lang: {key: text}}`; escapes `& < >`, checks `{0}`, keeps the English order, replaces existing keys).
- agy read mode can't run git or shell commands: give it a diff file (put briefs and diffs in the git-ignored `docs/local/`)
  and file paths, not pasted code (command lines cap near 32k; pasted keyboard-hook code tripped Defender). For pure text
  jobs say "do not use any tools".
- Agents never run tests inside their sandbox (crash dialogs). Agent worktrees need the repo path spelled with a capital
  `Git`; signed packages in a worktree need a `certs` junction (remove it with `cmd /c rmdir`).
- Write C#, resx and scripts that contain backslashes with the file-edit tools or a script file: a shell heredoc or an
  inline Python string collapses `\\` and turns `\n` into a line break. From Git Bash pass Windows paths to Python
  (`cygpath -m`); a `/c/...` path is read as `C:\c\...`.

## Useful commands

- Logs: `%USERPROFILE%\.hotline\logs\hotline.log`; crash dumps in `%LOCALAPPDATA%\CrashDumps`
  (`dotnet-dump analyze <dmp> -c clrstack`); `bash scripts/enable-crash-dumps.sh` turns them on.
- Self-test needs `diagnostics.testLinks`: back up `settings.json`, run `hotline://selftest`, wait for `selftest complete`,
  restore the file byte for byte. Screenshots land in `%USERPROFILE%\.hotline\logs\selftest\`.
- Restart Hotline: `taskkill /IM Hotline.exe /F`, then `hotline://tray`.
- Install a release bundle: `Add-AppxPackage <bundle> -ForceApplicationShutdown`; a local build: `bash scripts/install.sh`.

## Hard-won facts

**UI**
- A window resize closes an open WinUI flyout: wrap flyouts in `PopupWindow.HoldResize()`; keep focus styling layout-neutral.
- A `LayoutCycleException` stops WinUI drawing that window for good. Never change sizes inside a size event; queue after layout,
  set only on change, measure from a container you don't size. Trace with `DebugSettings.LayoutCycleTracingLevel = High`.
- The panel's window rectangle includes a frame (`FramePx`); `hotline://grips?show=1|0` shows the Alt grips.
- `TextHighlighter` on a `RichTextBlock` crashes natively when drawn. The TextBox caret takes the box background's colour and opacity.
  A `UIElement` can't have two parents. `ListView.ItemClick` with directly added items reports the item's content.
- Hidden self-test Settings uses NavigationView's default 320 DIP pane: measure overhead, not absolute widths.
- A `ContentDialog` needs `XamlRoot` (`ShowDialogAsync` sets it).

**Windows and the key**
- 26H2 gives focus to Explorer's `CopilotKeyPressFocusFrame` ~0.1 s before Hotline's toggle; an open panel closes when that frame
  takes focus. After the key is released the frame hands focus to a window of Windows' choosing: not the user moving. The key needs package identity (MSIX); cold start arrives as `ProtocolForResults`; tap and hold arrive only through
  the `WM_APP+1` fast path.
- Moving a window onto a monitor of another scale sends `WM_DPICHANGED` with the window scaled by the DPI ratio; WinUI applies
  it. When placement already used the new scale, answer with the planned rect (`PanelGeometry.AnswerDpiChange`) or it is 1.5x off.
- The foreground change `AppWindow.Hide()` causes is delivered to the WinEvent hook while `Hide` runs: hide under
  `ForegroundWindowTracker.Suppress()` and give focus back explicitly.
- The desktop (`Progman`/`WorkerW`) spans every monitor: a click there says where the user is only through the cursor.
- `SvgImageSource` without `RasterizePixelWidth/Height` rasterizes at ~2,900 px square (33 MB per drawing): always set both.
- `cmd /c start "" "hotline://…?a&b"` splits at `&`: run one self-test option per link.
- Clipboard restore needs a real owner window (`ClipboardOwner`). Never send Ctrl+C unless UI Automation reports no text pattern.
- Credential Locker names ignore case: never delete an "old" entry that differs from the new one only by case.
- Probing a `\\server\share` path makes Windows connect and send the user's hash: check `SafeDirectory` first.
- PowerShell 5.1 reads `0x80000003` as negative: pass `[uint32]2147483651`. OpenSSL on Windows writes `\r\n`: strip `\r` from
  password files. MCP SDK `StreamClientTransport(serverInput, serverOutput)`: the first stream is the server's stdin.
- Child processes: only `CreateNoWindow = true` avoids a console; never wrap in `cmd /c`; kill whole trees (job object).
  Start CLIs and MCP servers with `ChildProcess.Start(psi, job)`, anything else with `ProcessLaunches.Start`, never a bare
  `Process.Start`: children are created inside the kill-on-close job with only their own pipe ends
  (`PROC_THREAD_ATTRIBUTE_HANDLE_LIST`), and the shared launch lock keeps any other program from inheriting them.
- `Windows.Data.Pdf` renders `DestinationWidth`/`Height` in DIPs times the display scale (a 1212-wide request gave 2182 pixels
  at 180 %), in the CLI as in the app: `PdfPageRenderer` measures that scale with a 64×64 test render and divides it out
  before rendering, so no page raster exceeds the requested size (`PdfPagePlan.MaxPagePixels`, 16 MP).
- Windows AI APIs need package identity, the `systemai:Capability systemAIModels` and `MaxVersionTested` 10.0.26226.0 or
  later; without them `GetReadyState` returns `CapabilityMissing`. The MSIX tooling writes `MaxVersionTested` from the target
  framework (10.0.26100.0) and ignores `AppxOSMaxVersionTestedReplaceManifestVersion`: the csproj's own `TargetDeviceFamily`
  item sets it. Check the built `AppxManifest.xml`. `OcrReader` never calls `EnsureReadyAsync` (no silent model download).

**The CLIs**
- Histories: Claude Code `~/.claude/projects/<folder>/<session>.jsonl`; Codex `~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl`;
  agy `~/.gemini/antigravity-cli/conversations/<id>.db` (SQLite `steps`: 14 user, 15 answer). No agy command exports a chat.
- agy: effort is part of the model id; headless mode denies anything not in `permissions.allow` and aborts silently on a denied
  tool; `--add-dir` folders are searched for custom agents.
- After a rewind (edit, regenerate) a CLI chat starts a new CLI conversation with the kept turns replayed in its first
  message; `CliTranscripts.Replayed` reads them back when the chat is reopened from the CLI's history.
- Claude Code: `--bare` never reads the OAuth login; chat-only isolation is `--tools "" --setting-sources "" --strict-mcp-config`.

## Deferred

- **1.0 review leftovers (2026-12-13):** a connection file written only by a failed save treats all its fields as pending, so a
  hand edit to a non-permission field on it is overwritten until the save succeeds (permissions are protected); the settings
  watcher can replay queued automatic edits during a backup import (narrow window); the PDF page-budget refusal says "larger
  than 20 MB" when the message's page budget is spent (needs a new string).
- **Artifact Signing (unused):** that path in `release.yml` builds the inner packages unsigned and signs only the bundle; if
  it is ever turned on, sign the two `.msix` files before bundling and verify an install. The `.pfx` path signs both.
- **Key links:** a plain `hotline://key` link only shows or toggles the panel (`KeyActionResolver.ForLink`, no selection,
  no deduping). If the `WM_APP+1` fast path fails to register, real key presses arrive the same way and get the same
  limits: the log then says `key … via a link`. Gate on the caller package (log it first) if that ever happens.
- **Mixed-DPI drags:** a drop across monitors may keep the old width; a live move between stacked monitors of different DPI can
  jitter; `FramePx` is read before the panel moves to its monitor; keyboard Move and Resize stay on the current monitor.
- **SVG drawings** are rasterized at the scale of the monitor where they first load; moved to a higher-DPI monitor they
  look soft (re-rasterize on `XamlRoot.Changed` if it matters).
- **Processes:** CLIs and MCP servers are created inside the job (`ChildProcess`); the Continue-in terminal and Explorer
  use `ProcessLaunches.Start` and stay outside it on purpose. Every Hotline launch holds `ProcessLaunches.Gate`, so none
  inherits a child's pipe; a library calling `Process.Start` on its own would bypass it (none does today).
- **Context meter:** pinning reads and writes the small record on the UI thread.
- **PDF attachments (deferred review findings, 2026-12-13):** CLI follow-up turns can't reopen an earlier turn's PDF (fresh
  Claude Code and agy sessions don't replay attachments; same as images). OpenAI-compatible
  connections always advertise PDFs; providers that need file uploads (DeepSeek) return their own error, and a per-connection
  `documents` override like `images` would fix it. Claude Code transcripts with a PDF over about 12 MB exceed the 16 MB
  history reader and reopen empty (same as large images).
- **Windows AI:** code to the stable `LanguageModel` surface, never a model name; hidden unless probed supported.

## Glossary

- **S1:** the schema freeze (0.7). **Core / App:** `Hotline.Core` (UI-free) / `Hotline.App` (WinUI).
- **Backup set:** one `backups\<stamp>-<reason>\` folder per operation. **Grant:** an "Always allow" click in `state.json`.
- **Scaled pixel (DIP):** a pixel after Windows scaling. **agy:** Antigravity CLI. **MSIX:** Windows app package.
