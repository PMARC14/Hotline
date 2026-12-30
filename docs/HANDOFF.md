# Hotline handoff

Start here. Hotline is a Windows 11 app that takes over the Copilot key: a native WinUI 3 popup that chats with Claude Code,
Codex, agy (Antigravity), Anthropic, Gemini, OpenAI-compatible, or local servers, configured by files in
`%USERPROFILE%\.hotline`. **State (2026-12-14):** `version.txt` is 1.0 and `main` has everything to #124, so its pushes
publish v1.0.N prereleases; **v1.0.2** is the 1.0 candidate. Next: the owner's hand check of v1.0.2, **Actions › Promote**,
then the 1.0 Store update ([Owner to do](#owner-to-do)). No open PRs.

Working rules are in `CLAUDE.md`. Docs: [README](../README.md) (users), [configuration.md](configuration.md) (every file
and setting), [TESTING.md](TESTING.md) (tests and hand checks), [RELEASING.md](RELEASING.md) (versions, signing, Store),
[store/listing.md](../store/listing.md) (Store listing), [HANDOFF.reasoning.md](HANDOFF.reasoning.md) (why).

**Contents:** [State](#state) | [Owner to do](#owner-to-do) | [Roadmap](#roadmap) | [New PC](#new-pc) |
[Architecture](#architecture) | [Rules](#rules) | [Working with agents](#working-with-agents) |
[Useful commands](#useful-commands) | [Hard-won facts](#hard-won-facts) | [Deferred](#deferred) | [Glossary](#glossary)

## State

| Item | Value |
|---|---|
| Stable release | v0.7.23 (GitHub, promoted; also the 0.7 Store build). Pushes to `main` publish prereleases; **Actions › Promote** makes one stable |
| Branch | `main` (`version.txt` 1.0; 4,175 Core tests green at #124). |
| Store | **Hotline AI** `9PMW5CR6G3BC`; 0.7 is live; next is the 1.0.N.0 update |
| 1.0 contents | Usage meter (#105; R3, R4), local models (#111; R5), plugins (#112; R2), Office text (#113), `hotline ask` (#115; R6), What's new in 17 languages (#117), PDFs (#118, #119; R7), Copilot+ PC OCR (#120), typed warning codes (#124); docs and tests reviewed and consolidated (#122, #123); four adversarial review rounds, every confirmed finding fixed with a test |
| Test PCs | Desktop: Windows 11 build 26300, no NPU (no Click to Do), two monitors at different scales (150% landscape, 100% portrait). Laptop (development PC): Copilot key; Click to Do shows no app actions at all while **Settings › Apps › Actions** lists Hotline's six, a Windows-side problem to recheck after Windows updates; runs local dev-signed builds; **Start with Windows** on (leave it) |

## Owner to do

1. Hand-check v1.0.2 from [TESTING.md › Hand checks](TESTING.md#hand-checks). Local models need LM Studio or llama.cpp
   ([configuration.md › Local models](configuration.md#local-models)); [Terminal alias](TESTING.md#terminal-alias) needs an
   installed build. The real-input check passed 20/20 on the #115 and #119 builds; rerun it on v1.0.2 if the owner agrees.
2. **Actions › Promote** v1.0.2 (or a later v1.0.N), then the Store update ([RELEASING.md › Microsoft Store](RELEASING.md#microsoft-store-manual-submission)).
   The What's new text is ready in all 17 languages; a native-speaker read is optional.
3. Back up `certs/release/` off the development PC: it is the only readable copy of the release certificate (the GitHub
   secrets can't be read back).

## Roadmap

| Milestone | Contents | Gate |
|---|---|---|
| **1.0** (built) | Everything in [State](#state) | Owner hand check, promote, Store update |
| **1.1** (additive under the [file rules](configuration.md#file-rules)) | **N** profiles, sync, themes (with a text color setting, for example `window.textColor` as `#RRGGBB` like `window.accent`; today text follows light or dark); **K** read-aloud; **J** web search and MCP gallery; Windows agent connectors (`odr.exe mcp list`, build 26220.7262+, preview while untested); `hotline ask` options left open (R6) | Per feature |
| **Maintenance** | Older hand checks still open (mixed scaling, Click to Do on a Copilot+ PC) | — |

## New PC

Everything except secrets and per-PC data comes from git.

1. Install the .NET 10 SDK (10.0.401 or later, per `global.json`), Git for Windows (bash, openssl), `gh` (signed in),
   Python 3 (for `scripts/insert-translations.py`), and the CLIs Hotline drives: Claude Code, Codex, agy (each signed in).
2. Clone `https://github.com/PMARC14/Hotline` into `%USERPROFILE%\Git\Hotline` (capital `G` and `H`; agent worktrees go in
   `Git\Hotline.worktrees\`), then run `bash scripts/ci-local.sh` once.
3. Run `bash scripts/dev-cert.sh` to make this PC's dev certificate in `certs/` (one UAC prompt) for local installs.
4. Install the newest prerelease: trust its `Hotline.cer` once (**Local Machine › Trusted People**), then run
   `Add-AppxPackage <bundle> -ForceApplicationShutdown`. Select Hotline in Windows' Copilot key settings.
5. Optional: move Hotline's data with **Settings › Backup** (export there, import here); enter API keys again in
   **Settings › AI connections**.

**Secrets** (never in git):

| Secret | Where | New PC |
|---|---|---|
| Release signing certificate (`.pfx` and password) | GitHub repository secrets (write-only; CI signs with them); a readable copy in the git-ignored `certs/release/` on the development PC | Not needed to build or release. Copy it by hand only to sign locally with the release identity |
| Dev certificate (`certs/hotline-dev.pfx`, `.password`, `.cer`) | Each PC's own `certs/` | Make a new one with `scripts/dev-cert.sh`; never copy |
| API keys | Each PC's Windows Credential Locker | Enter again in Settings |
| CLI sign-ins (Claude Code, Codex, agy) | Each CLI's own store | Sign in again |
| Partner Center (Store) and GitHub | Owner's accounts | Sign in |

Per-PC data that stays behind unless moved: `%USERPROFILE%\.hotline` (use **Settings › Backup**) and the Claude Code memory
for this project (everything durable from it is in this file and `CLAUDE.md`).

## Architecture

- `src/Hotline.Core` (net10.0, no UI, unit-tested):
  - `Activation/` (key events, `hotline://` planner, App Actions, self-test options);
  - `Backends/` (`ConnectionProfile`, catalog, CLIs in `Agy/`, `ClaudeCode/`, `Codex/`; APIs in `Api/`);
  - `Chat/` (`ChatController`, history, prompts, quick actions, memory, attachments, `PdfPagePlan`, `OcrPlan`);
  - `Cli/` (`hotline ask`: arguments, attachments, runner);
  - `Files/` (`IFileSystem`, `SafeFile`, `BackupSet`, `JsonMerge`, `JsonFile`);
  - `Settings/` (`HotlineSettings`, `SettingsStore`, `LenientReader`, `SettingsService`, `SettingsSchema`, `Guide`, reset,
    backup package);
  - `State/` (`StateStore` facade, `StateDocument`; one instance, created in `App`);
  - `Plugins/`, `Usage/` (usage meter), `Processes/` (`ChildProcess`, `ProcessLaunches`, kill-on-close job),
    `Tools/` (MCP host, rules, grants, secrets, `OdrDiscovery`), `Upgrade/` (`PreFreezeUpgrade`, `StarterFiles`),
    `Diagnostics/` (log, support bundle), `Platform/`, `Text/Localization/`, `Theming/`;
  - `Windowing/` (`PanelWidth`, `PanelGeometry`, `PlacementTracker`, `PopupBlurPolicy`, `PanelShortcuts`, toolbar model,
    plan, layout, editor, `ToolbarSession`); `Defaults/*.json`.
- `src/Hotline.App` (WinUI 3, packaged MSIX): `App*.cs` composition root (upgrade → starter files → load → watchers),
  `PopupWindow` (shell; geometry in Core), `ActivationRouter`, `ToolbarRenderer`, `Chat/` (`ChatPresenter` and one class
  per job), `Settings/` (one page class each, `SettingsPageContext`), `Interop/` (tray, Copilot fast path, hotkey,
  selection reader).
- `src/Hotline.Cli` (the `hotline.exe` console alias) and `src/Hotline.Windows` (Windows APIs shared by App and CLI:
  `PasswordVaultSecretStore`, `PdfPageRenderer`).
- `schemas/` (JSON Schemas, shipped in the package), `tests/fixtures/<family>/v<N>/`, and `tests/fixtures/pre-freeze/`;
  `Defaults/*.json`, schemas, and fixtures change together.
- Keep: config and state apart, embedded defaults as the single source, pure toolbar planning in Core, launch-bound grants
  and secret scrubbing, the single-`RichTextBlock` transcript, the hand-formatted toolbar writer (R1).

## Rules

`CLAUDE.md` holds the working rules (branches, commits, tests, the owner's PC, reviews, public repo). Also:

- File formats: [configuration.md › File rules](configuration.md#file-rules). Every config write goes through
  `SafeFile.Replace` with a `BackupSet`; loading never writes; unknown keys survive; a newer file is never written.
- Owner preferences: anything configurable is a file setting even without UI; acrylic, compact, native UI; no Ollama;
  no native-speaker translation review, no RTL; GitHub releases go out as prereleases and the owner promotes; paid signing
  only if Hotline gets popular; Store bundles only when the owner asks; Store uploads by hand, never automated.
- Merges need green GitHub checks (ruleset, no bypass): ask the owner before lifting the required check. The owner merges
  unless they say otherwise.
- The owner checks UI changes by eye (or `hotline://selftest` PNGs in `%USERPROFILE%\.hotline\logs\selftest\`), never by window rectangles
  alone. Restore changed config files byte for byte; backups go to a dated folder in `Downloads` and are deleted once
  proven good. Clean up worktrees, branches, artifacts, and Downloads after work.
- New features get a **Settings › Guide** section (`Settings/Guide.cs` in Core and `Guide_*` strings), and every new
  string is translated into all 16 other languages before merge (`LocalizationTests` fails otherwise).

## Working with agents

- Reviews: one adversarial review by another vendor's model for big or risky changes (one pass per PR series). About a
  third of review findings turn out wrong: verify each against the code.
- Translations: a model drafts them; check placeholders and that UI names are quoted the way each language's own strings
  have them. Insert with `scripts/insert-translations.py <src/Hotline.Core/Text/Localization> <file.json…>`
  (`{lang: {key: text}}`; escapes `& < >`, checks `{0}`, keeps the English order, replaces existing keys).
- Read-only agents can't run git or shell commands: give them a diff file and file paths (briefs and diffs go in the
  git-ignored `docs/local/`), not pasted code (command lines cap near 32k; pasted keyboard-hook code tripped Defender).
  For pure text jobs, say "do not use any tools".
- Agents never run tests inside their sandbox (crash dialogs). Agent worktrees need the repo path spelled with a capital
  `Git`; signed packages in a worktree need a `certs` junction (remove it with `cmd /c rmdir`).
- Write C#, resx, and scripts that contain backslashes with the file-edit tools or a script file: a shell heredoc or an
  inline Python string collapses `\\` and turns `\n` into a line break. From Git Bash, pass Windows paths to Python
  (`cygpath -m`); a `/c/...` path is read as `C:\c\...`.

## Useful commands

- Logs: `%USERPROFILE%\.hotline\logs\hotline.log`; crash dumps in `%LOCALAPPDATA%\CrashDumps`
  (`dotnet-dump analyze <dmp> -c clrstack`); `bash scripts/enable-crash-dumps.sh` turns them on.
- Self-test: [TESTING.md › Self-tests](TESTING.md#self-tests).
- Restart Hotline: `taskkill /IM Hotline.exe /F`, then `hotline://tray`.
- Install a release bundle: `Add-AppxPackage <bundle> -ForceApplicationShutdown`; a local build: `bash scripts/install.sh`.

## Hard-won facts

**UI**
- A window resize closes an open WinUI flyout: wrap flyouts in `PopupWindow.HoldResize()`; keep focus styling layout-neutral.
- A `LayoutCycleException` stops WinUI drawing that window for good. Never change sizes inside a size event; queue after
  layout, set only on change, measure from a container you don't size. Trace with
  `DebugSettings.LayoutCycleTracingLevel = High`.
- The panel's window rectangle includes a frame (`FramePx`); `hotline://grips?show=1|0` shows the Alt grips.
- `TextHighlighter` on a `RichTextBlock` crashes natively when drawn. The TextBox caret takes the box background's color
  and opacity. A `UIElement` can't have two parents. `ListView.ItemClick` with directly added items reports the item's content.
- Hidden self-test Settings uses NavigationView's default 320 DIP pane: measure overhead, not absolute widths.
- A `ContentDialog` needs `XamlRoot` (`ShowDialogAsync` sets it).

**Windows and the key**
- 26H2 gives focus to Explorer's `CopilotKeyPressFocusFrame` ~0.1 s before Hotline's toggle; an open panel closes when that
  frame takes focus. After the key is released the frame hands focus to a window of Windows' choosing, not the user's.
  The key needs package identity (MSIX); cold start arrives as `ProtocolForResults`; tap and hold arrive only through the
  `WM_APP+1` fast path.
- Moving a window onto a monitor of another scale sends `WM_DPICHANGED` with the window scaled by the DPI ratio; WinUI
  applies it. When placement already used the new scale, answer with the planned rect (`PanelGeometry.AnswerDpiChange`) or
  it is 1.5x off.
- The foreground change `AppWindow.Hide()` causes reaches the WinEvent hook while `Hide` runs: hide under
  `ForegroundWindowTracker.Suppress()` and give focus back explicitly.
- The desktop (`Progman`/`WorkerW`) spans every monitor: a click there says where the user is only through the cursor.
- `SvgImageSource` without `RasterizePixelWidth/Height` rasterizes at ~2,900 px square (33 MB per drawing): always set both.
- `cmd /c start "" "hotline://…?a&b"` splits at `&`: run one self-test option per link.
- Clipboard restore needs a real owner window (`ClipboardOwner`). Never send Ctrl+C unless UI Automation reports no text pattern.
- Credential Locker names ignore case: never delete an "old" entry that differs from the new one only by case.
- Probing a `\\server\share` path makes Windows connect and send the user's hash: check `SafeDirectory` first.
- PowerShell 5.1 reads `0x80000003` as negative: pass `[uint32]2147483651`. OpenSSL on Windows writes `\r\n`: strip `\r`
  from password files. MCP SDK `StreamClientTransport(serverInput, serverOutput)`: the first stream is the server's stdin.
- Child processes: only `CreateNoWindow = true` avoids a console; never wrap in `cmd /c`; kill whole trees (job object).
  Start CLIs and MCP servers with `ChildProcess.Start(psi, job)` and anything else with `ProcessLaunches.Start`, never a
  bare `Process.Start`: children are created inside the kill-on-close job with only their own pipe ends
  (`PROC_THREAD_ATTRIBUTE_HANDLE_LIST`), and the shared launch lock keeps any other program from inheriting them.
- `Windows.Data.Pdf` renders `DestinationWidth`/`Height` in DIPs times the display scale, in the CLI as in the app:
  `PdfPageRenderer` divides the scale out, so no page raster exceeds the requested size (`PdfPagePlan.MaxPagePixels`) (R7).
- Windows AI APIs need package identity, the `systemai:Capability systemAIModels`, and `MaxVersionTested` 10.0.26226.0 or
  later; without them `GetReadyState` returns `CapabilityMissing`. The MSIX tooling writes `MaxVersionTested` from the
  target framework (10.0.26100.0) and ignores `AppxOSMaxVersionTestedReplaceManifestVersion`: the csproj's own
  `TargetDeviceFamily` item sets it. Check the built `AppxManifest.xml`. `OcrReader` never calls `EnsureReadyAsync`
  (no silent model download).

**The CLIs**
- Histories: Claude Code `~/.claude/projects/<folder>/<session>.jsonl`; Codex `~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl`;
  agy `~/.gemini/antigravity-cli/conversations/<id>.db` (SQLite `steps`: 14 user, 15 answer). No agy command exports a chat.
- agy: effort is part of the model id; headless mode denies anything not in `permissions.allow` and aborts silently on a
  denied tool; `--add-dir` folders are searched for custom agents; its background updater opens a console window unless
  `AGY_CLI_DISABLE_AUTO_UPDATE=true` (connection `autoUpdate`).
- After a rewind (edit, regenerate) a CLI chat starts a new CLI conversation with the kept turns replayed in its first
  message; `CliTranscripts.Replayed` reads them back when the chat is reopened from the CLI's history.
- Claude Code: `--bare` never reads the OAuth login; chat-only isolation is `--tools "" --setting-sources "" --strict-mcp-config`.
  Its `rate_limit_event` carries `rate_limit_info.unifiedWindows.five_hour` and `seven_day` (`utilization` 0–1,
  `resetsAt` in Unix seconds, `status`).

## Deferred

- **Artifact Signing (unused):** that path in `release.yml` builds the inner packages unsigned and signs only the bundle;
  if it is ever turned on, sign the two `.msix` files before bundling and verify an install. The `.pfx` path signs both.
- **Key links:** a plain `hotline://key` link only shows or toggles the panel (`KeyActionResolver.ForLink`: no selection,
  no deduping). If the `WM_APP+1` fast path fails to register, real key presses arrive the same way with the same limits,
  and the log says `key … via a link`. Gate on the caller package (log it first) if that ever happens.
- **Mixed-DPI drags:** a drop across monitors may keep the old width; a live move between stacked monitors of different
  DPI can jitter; `FramePx` is read before the panel moves to its monitor; keyboard Move and Resize stay on the current monitor.
- **SVG drawings** rasterize at the scale of the monitor where they first load and look soft on a higher-DPI monitor
  (re-rasterize on `XamlRoot.Changed` if it matters).
- **Processes:** the Continue-in terminal and Explorer use `ProcessLaunches.Start` and stay outside the job on purpose.
  Every Hotline launch holds `ProcessLaunches.Gate`; a library calling `Process.Start` on its own would bypass it (none
  does today).
- **Context meter:** pinning reads and writes the small record on the UI thread.
- **PDFs** (R7): CLI follow-up turns can't reopen an earlier turn's PDF (fresh Claude Code and agy sessions don't replay
  attachments; same as images). OpenAI-compatible connections always advertise PDFs; a provider that needs file uploads
  (DeepSeek) returns its own error, and a per-connection `documents` override like `images` would fix it. A Claude Code
  transcript with a PDF over about 12 MB exceeds the 16 MB history reader and reopens empty (same as large images).
- **Backup retention:** every `save`, `reset`, `import` or `upgrade` adds a `backups\<yyyyMMdd-HHmmss>-<reason>\`
  set and nothing prunes them, so they pile up. Keep the newest few sets (count settable in `settings.json`), delete
  older ones after a successful operation, and document it under [Backups](configuration.md#backups).
- **Windows AI:** code to the stable `LanguageModel` surface, never a model name; hidden unless probed supported.

## Glossary

- **Core / App:** `Hotline.Core` (UI-free) / `Hotline.App` (WinUI). **S1:** the 0.7 schema freeze.
- **Backup set:** one `backups\<stamp>-<reason>\` folder per operation. **Grant:** an **Always allow** in `state.json`.
- **Scaled pixel (DIP):** a pixel after Windows scaling. **agy:** Antigravity CLI. **MSIX:** Windows app package.
