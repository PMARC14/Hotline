# Hotline handoff

Start here. Hotline is a Windows 11 app that takes over the Copilot key: a native WinUI 3 popup that chats with Claude Code,
Codex, agy (Antigravity), Anthropic, Gemini, OpenAI-compatible or local servers, configured by files in `%USERPROFILE%\.hotline`.
**State (2026-12-08):** everything to #91 is merged (Road items 1–3 except I, CLIs inside the job, refactor step 4, mouse
default, spoken answers). v0.7.15 is installed on the desktop for the owner's hand test. Three PRs are open. Development moves
to a new PC: everything it needs is in git except the secrets in [New PC](#new-pc).

Then read `CLAUDE.md` (working rules). Docs: [README](../README.md) (users, Copilot key, translations),
[configuration.md](configuration.md) (every file and setting, file rules), [TESTING.md](TESTING.md) (tests and hand checks),
[RELEASING.md](RELEASING.md) (versions, signing, Store), [design-x-plugins.md](design-x-plugins.md) (1.1 plugins),
[reviews/](reviews/README.md) (past design reviews).

**Contents:** [State](#state) | [Owner to do](#owner-to-do) | [Next work](#next-work) | [New PC](#new-pc) | [Release](#release) |
[Road to 1.0](#road-to-10) | [Refactor plan](#refactor-plan) | [Architecture](#architecture) | [Rules](#rules) |
[Working with agents](#working-with-agents) | [Useful commands](#useful-commands) | [Hard-won facts](#hard-won-facts) |
[Deferred](#deferred) | [Glossary](#glossary)

## State

| Item | Value |
|---|---|
| Stable release | v0.6.4 (GitHub). Pushes to `main` publish prereleases (newest v0.7.15); **Actions › Promote** makes one stable |
| Branch | `main` (`version.txt` 0.7, 3,521 Core tests green); verify with `bash scripts/ci-local.sh --repeat 3`; `personal/gemini-web` is the owner's own build, kept merged with `main` (behind since #82; merge `main` into it only when asked), never merged into it |
| Store | **Hotline AI** `9PMW5CR6G3BC`; last upload 0.3.0.0; next upload shortly before 1.0 (no Store bundles before then) |
| Test PCs | Desktop: Windows 11 26H2 (build 26300), no NPU (no Click to Do), two monitors (3840x2160 at 150 % main, 1440x2560 at 100 % portrait); v0.7.15 installed, its settings.json still has `window.anchor.monitor: "active"`. Laptop: Copilot key, the 0.7 candidate (dev-signed) and "Start with Windows" on (leave it) |

| Open PR | What | Status |
|---|---|---|
| #92 `docs/store-1.0-text` | The 1.0 Store listing text (re-entered in Partner Center; pictures stay); HANDOFF state | Docs only; owner reads and merges. Rebase on this HANDOFF first (both edit the State and checklist lines) |
| #93 `feat/plugins-core` | Plugins slice 1 (1.1, X): `plugins.enabled`, one-shot host in a per-request job, `samples/plugins/hello` | Neon security review fixed; local CI ×3 green; owner merges |
| #94 `fix/agy-autoupdate-true` | `AGY_CLI_DISABLE_AUTO_UPDATE=true` instead of `1` (agy 1.5.23 ignores `1`, so its updater opened consoles again) | Opened 2026-12-03 from another chat; this project decides whether to merge. Owner policy: agy updates itself only when launched interactively. Check: backdate `~/.gemini/antigravity-cli/last_check.timestamp`, run `agy -p /usage`; it moves only if the updater ran |

S1 replaced every config format with a versioned one, one writer (`SafeFile`), backup sets, `state.json`, toolbar v3 and a
one-time upgrade. Reviews: 2026-11-22 Sol, Argon, Astra and Neon; 2026-11-29 Astra (whole codebase, twice), Sonnet and agy
Neon; each PR since then one Neon or Opus pass. Every confirmed finding is fixed with a test.

## Owner to do

1. Hand-check v0.7.15 (TESTING.md, unchecked items): Quick close, Opens under the mouse (set Settings › Window › Monitor to
   `mouse` first: an existing settings.json keeps `active`), Narrator reads answers, then the multi-monitor and keyboard
   Move/Resize items. Report results; on success **Actions › Promote** `v0.7.15` (or the newest prerelease).
2. Merge #92, #93 and decide #94 (rebase #92 first, see above).
3. Set up LM Studio or llama.cpp (commands under [Road to 1.0](#road-to-10) › Item I plan) so item I can be built and tested.
4. On the new PC: [New PC](#new-pc).

## Next work

1. Plugins slice 2 (1.1, X): the usage-meter sample (Claude `/usage`, Codex rate limits, agy `/usage`; off by default) and its
   section in the context meter's flyout ([design-x-plugins.md](design-x-plugins.md)).
2. Item I (local-model presets) once the owner has a local server running.
3. Store: add I's sentence to What's new, translate the whole listing into `store/listings/<language>.md`, then 1.0
   ([Release](#release) › 1.0 checklist).
4. After 1.0: the rest of refactor step 5, the older hand checks (mixed scaling, Click to Do on a Copilot+ PC).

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
| Release signing certificate (`CN=pmarc14 Hotline Dev`, to 2036-10-12, `.pfx` + password) | GitHub repo secrets `HOTLINE_SIGNING_PFX_BASE64` / `_PASSWORD` (CI signs with them); a copy in `certs/release/` and a backup folder `Documents\Hotline-release-certificate\` on the laptop | Not needed to build or release (CI signs). Copy it by hand only to sign locally with the release identity |
| Dev certificate (`certs/hotline-dev.pfx`, `.password`, `.cer`) | Each PC's own `certs/` | Make a new one with `scripts/dev-cert.sh`; never copy |
| API keys for Anthropic, Gemini, OpenAI-style connections | Windows Credential Locker of each PC | Enter again in Settings |
| CLI sign-ins (Claude Code, Codex, agy) | Each CLI's own store | Sign in again |
| Partner Center (Store) and GitHub accounts | Owner's accounts | Sign in |

Per-PC data that stays behind unless moved: `%USERPROFILE%\.hotline` (settings, connections, history: use Settings › Backup),
the Claude Code memory for this project (everything durable from it is in this file and `CLAUDE.md`).

## Release

A push to `main` builds a prerelease. Install the newest (or `scripts/install.sh`), run
[TESTING.md](TESTING.md) › "Not yet checked by hand", then **Actions › Promote** with its tag. Store: one certified update in
all 17 languages shortly before 1.0 ([RELEASING.md](RELEASING.md)).

**Signing, checked 2026-11-30:** CI signs with the release `.pfx` (repo secrets; no Artifact Signing variables are set). In
v0.7.9 the bundle and both inner packages carry that certificate (`CN=pmarc14 Hotline Dev`, to 2036) with a timestamp, and the
thumbprint matches the release's `Hotline.cer`. A local `scripts/install.sh` build uses the dev certificate instead (same
subject, other thumbprint), so a PC that has only run local builds must trust `Hotline.cer` before a release installs.

**1.0 checklist** (owner steps marked *you*):
1. Item I. Each push to `main` makes a prerelease.
2. *You:* trust the release `Hotline.cer` once (Local Machine › Trusted People), install the newest prerelease bundle, run the
   unchecked items in TESTING.md, then **Actions › Promote** with that tag.
3. Store copy: `store/listing.md` is the whole 1.0 English listing; its text is re-entered in Partner Center (pictures stay). After I, add its
   sentence to What's new, then translate the whole listing into `store/listings/<language>.md` (Hydrogen, validated like
   the resx jobs).
4. Bump `version.txt` to 1.0, merge (prerelease v1.0.0), *you:* hand check, promote, then **Actions › Store** with `1.0.0`
   and submit in Partner Center by [store/listing.md](../store/listing.md); pictures per language with
   `scripts/make-store-panels.sh` and `scripts/make-store-localized.sh` (they open the panel: ask first).

## Road to 1.0

1.0 = the items below done and one certified Store update in all 17 languages. Formats are settled from 1.0: a compatible change
is free, a breaking one needs a version bump and a conversion. Agreed order (2026-11-22):

1. **Done 2026-11-28:** refactor steps 1–3.
2. **Done 2026-11-29:** **E1** security (key links, Markdown parse guard, MCP read-only trust, key ownership on import, MCP
   secrets, credential-bound grants), multi-monitor and mixed-DPI capture and bar (owner hand-checked), **P1** notices in one
   style and panel memory (SVG drawings rasterized at their shown size: 200 turns 6.8 GB -> 523 MB).
3. **F1 done 2026-11-29:** edit and resend, regenerate, history search, pin, export, context meter (hand checks in
   TESTING.md). **D2 done 2026-11-30:** support bundle, first-run "Use an API key", accessibility pass (hand checks in
   TESTING.md). **Next:** **I** local-model presets (LM Studio, llama.cpp; the first-run card lists reachable servers).
4. Release: signing check, prerelease and promote, Store update in all languages, then 1.0.

**Item I plan (2026-11-30; owner sets up LM Studio and llama.cpp in a separate chat first).** Today the "Local model" type
defaults to `http://127.0.0.1:8080/v1`, lists models from `/v1/models` and has no first-run help. Planned: (1) presets in
Settings › Add, "LM Studio" (`127.0.0.1:1234/v1`) and "llama.cpp" (`127.0.0.1:8080/v1`), filling name and endpoint of the
one Local type; (2) the first-run card probes those loopback addresses (short timeout, never the network; extra ones in a
file setting `chat.localServers`) and offers each server that answers; (3) when `contextWindow` is unset, read it from
llama.cpp `/props` (`n_ctx`) or LM Studio `/api/v0/models`; (4) a refused connection says how to start that server; (5) a
Guide section in all languages and TESTING.md checks. Core tests use fake servers. Open question: probe on every first-run
card (recommended: loopback only, cheap) or only on a button. Setup: `winget install ElementLabs.LMStudio` (Developer ›
Start server) or `winget install ggml.llamacpp` (`llama-server -m model.gguf -ngl 99 -c 16384`); both run on AMD GPUs
through Vulkan. Never Ollama.

Moved to 1.1 (additive, free under the format rules): **N** customization (profiles, sync, themes), **K** read-aloud,
**L** `hotline ask` CLI, **J** web search and MCP gallery, **H** PDF and Office text, **X** plugin support (owner idea
2026-11-29; first plugin and example: a usage meter, off by default, flyout first; design in [design-x-plugins.md](design-x-plugins.md)). Windows agent connectors (`odr.exe mcp list`,
needs build 26220.7262+ with Experimental agentic features on) ship as preview if they can't be tested.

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
  if Hotline gets popular; Store bundles only when the owner asks (next: 1.0); Store uploads are by hand, never automated.
- Process: branch from `origin/main`, TDD in Core, build, adversarial review by another vendor for big or risky changes (one
  pass per PR series; none for small changes), **verify every finding against the code** (about a third are wrong), fix with
  a test, `bash scripts/ci-local.sh --repeat 3`, PR. Merges need green GitHub checks (ruleset, no bypass): ask the owner
  before lifting the required check. The owner merges unless they say otherwise.
- The owner's PC: no smoke tests and no automated mouse or key input. After an install or test, leave Hotline in the tray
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

**The CLIs**
- Histories: Claude Code `~/.claude/projects/<folder>/<session>.jsonl`; Codex `~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl`;
  agy `~/.gemini/antigravity-cli/conversations/<id>.db` (SQLite `steps`: 14 user, 15 answer). No agy command exports a chat.
- agy: effort is part of the model id; headless mode denies anything not in `permissions.allow` and aborts silently on a denied
  tool; `--add-dir` folders are searched for custom agents.
- After a rewind (edit, regenerate) a CLI chat starts a new CLI conversation with the kept turns replayed in its first
  message; `CliTranscripts.Replayed` reads them back when the chat is reopened from the CLI's history.
- Claude Code: `--bare` never reads the OAuth login; chat-only isolation is `--tools "" --setting-sources "" --strict-mcp-config`.

## Deferred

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
- **Windows AI:** code to the stable `LanguageModel` surface, never a model name; hidden unless probed supported.

## Glossary

- **S1:** the schema freeze (0.7). **Core / App:** `Hotline.Core` (UI-free) / `Hotline.App` (WinUI).
- **Backup set:** one `backups\<stamp>-<reason>\` folder per operation. **Grant:** an "Always allow" click in `state.json`.
- **Scaled pixel (DIP):** a pixel after Windows scaling. **agy:** Antigravity CLI. **MSIX:** Windows app package.
