# Configuration reference

Every Hotline file and setting, with its default and limits. All configuration lives in `%USERPROFILE%\.hotline` and
applies live when saved; the Settings window edits the same files. Comments and trailing commas are allowed.

## Contents

[File rules](#file-rules) | [Backups](#backups) | [settings.json](#settingsjson) | [Connections](#connectionsidjson) |
[Attachments](#attachments) | [CLI chats](#chats-with-a-cli-agy-claude-code-codex) |
[Continue in](#continue-in-chat-apps-and-web-pages) | [Tools](#mcpjson-tools-for-api-connections) |
[Quick actions](#quick-actions-actionsnamemd) | [Moving and resizing](#moving-and-resizing-the-panel) |
[Toolbar](#toolbarjson) | [Usage meter](#usage-meter) | [Plugins](#plugins) | [hotline ask](#hotline-ask) |
[Backup](#backup-settings--backup) | [Support bundle](#support-bundle-settings--advanced) | [Codex](#codex) |
[agy permissions](#agy-permissions) | [App Actions](#app-actions-click-to-do) | [Links](#links) | [Glossary](#glossary)

## File rules

A file written by any 1.x release loads in every later 1.x release without loss. A compatible addition (a new key or
accepted value) keeps `version`; a breaking change (rename, removal, narrower rule, or change of meaning) bumps `version`
and adds a conversion in `SettingsMigrations`. The JSON Schemas in `schemas/` describe each format.

| Rule | Behavior |
|---|---|
| Version | Each config file carries `"version": N`: `1` for settings, connections, mcp, and state; `3` for toolbar. |
| Newer files | Hotline reads a newer version as far as it understands it and refuses to save or delete it. Files beyond the version reader's nesting limit get the same protection. |
| Unknown keys | Survive every save in place at every JSON level, including removed legacy fields. |
| Loading | Never writes to disk. Missing keys and `null` use the embedded defaults (`Defaults/<family>.json`) in memory. |
| Saving | Updates only keys whose values changed and keeps key order. An unchanged save keeps the exact bytes; an edited save drops comments. |
| Failed saves | A change Hotline couldn't save stays in effect and is saved with the next change. Hand edits made meanwhile apply live and are kept; where both changed one value, Hotline's change wins (in a connection file the failed save did write, the hand edit wins). A hand edit that takes away a permission (`approveAllTools` off, `tools` to `chatOnly`, a stricter `tools.approvals` rule, `chat.memoryTool`, or a plugin removed from `plugins.enabled`) applies at once, and a connection it changes restarts. A change made while `settings.json` couldn't be read (such as **Always allow** for `remember`) waits for the file the same way. Importing a backup of `settings.json` or connections discards waiting changes; while an import runs, reloads and automatic changes wait for it. |
| `$schema` | Never written by Hotline; a hand-added `$schema` survives as an unknown key. |
| Pixels | Every pixel setting is in scaled pixels (DIPs). Percentages use the monitor's work area. |

When a file changes during a save, Hotline reports a save conflict and keeps the outside edit in the backup set
([Backups](#backups)).

| File | Purpose |
|---|---|
| `settings.json` | General options (window, appearance, chat, key actions, tool approvals, plugins) |
| `connections\<id>.json` | One file per AI connection: drop one in to add it, delete it to remove it. Empty on first install; the panel offers detected CLIs and local model servers |
| `prompts\<name>.md` | System prompts (`default.md` created on first run) |
| `memory.md` | Notes added to every chat's prompt (`/remember` or **Settings › Chat and history › Edit memory**) |
| `actions\<name>.md` | Quick actions (`/bullets`, `/explain`, `/fix`, `/formal`, `/reply`, `/shorter`, `/summarize`, and `/translate` on first run) |
| `mcp.json` | MCP servers for API connections; approval rules live in `settings.json` (`tools.approvals`) |
| `toolbar.json` | Button rows, appearance, custom buttons, and panel shortcuts |
| `icons\<id>.png` | Custom button images |
| `sounds\` | `.wav` files for `window.openSound` and `closeSound` (`hotline.wav` placed here) |
| `plugins\<id>\` | One folder per [plugin](#plugins) |
| `history\*.jsonl` | Saved text conversations (pruned after `chat.historyRetentionDays`). CLI chats: only when `keepInHotline` is on |
| `history\*.meta.json` | Chat record (title, connection, CLI session ID and folder, `pinned`) for Recent chats; a pinned chat is never pruned |
| `logs\hotline.log` | Diagnostic log (`toggle:`, `deactivated:`, `settings:`, `FATAL`) |
| `scratch\` | CLI working files (agy agent and images pruned after a day, Codex images, saved PDFs, Continue-in handoff files) |
| `backups\<yyyyMMdd-HHmmss>-<reason>\` | Originals replaced by one `save`, `reset`, `import`, or `upgrade` operation |
| `.defaults\settings.json`, `toolbar.json`, `mcp.json` | Hidden reference copies of the embedded defaults, refreshed on startup |
| `state.json` | Shown notices, saved panel spot, tool grants, `lastWritten` hashes, and the upgrade record; never exported or backed up |

**Switching settings:** copy another `settings.json` or `connections\*.json` over the current one to apply it live
(`.defaults\settings.json` is a clean start).

**Resetting:** **Settings › Advanced › Reset settings** resets `settings.json`, `toolbar.json`, and `state.json`
(connections stay); **Reset everything** also removes connections, deletes their API keys, and resets `mcp.json`. A reset
never deletes prompts, quick actions, memory, or history. Replaced files go to a `reset` backup set; newer-version files
stay untouched and are reported.

**Credential Locker:** API keys live in Windows Credential Locker as `connection:<id>:apiKey` (lower-cased id), never in
JSON files. Open WebUI keys for Continue in are stored per address, apart from connection keys, and survive resets.

## Backups

Before replacing or removing a file, Hotline copies the original under its relative path into
`backups\<yyyyMMdd-HHmmss>-<reason>\` (`save`, `reset`, `import`, or `upgrade`). Same-second operations get `-2`, `-3`,
and so on.

- **Save conflicts:** a replacement that displaces an outside edit stores those exact bytes under the file's relative path
  in the operation's backup set. If the backup set can't store it, the outside edit stays at the live path and the save
  isn't published. Hotline never creates backup or conflict files beside the live file.
- **Pruning:** only the newest 20 `save` sets are kept; `reset`, `import`, `upgrade`, and older `.bak`, `.old`, `.bad`, or
  legacy backup folders are never pruned.
- **Skip rule:** only `save` skips files whose on-disk hash matches `lastWritten` in `state.json`; `reset`, `import`, and
  `upgrade` always copy.
- **Failure guard:** a failed backup aborts the write or removal. A pre-freeze upgrade can replace a file after a failed
  first copy if the backup set accepts the displaced file.

### Startup and upgrading

Startup runs any pending pre-freeze upgrade, creates missing `settings.json`, `toolbar.json`, and `mcp.json` from the
embedded defaults (refreshing `.defaults\`), and loads configuration without writing.

| Pre-freeze file | Upgrade action |
|---|---|
| Settings without `version` | Reset to defaults, keeping only `chat.defaultConnection` (or `defaultBackend`) and `chat.order` |
| Toolbar below v3 | Reset to defaults |
| Connection with `id` or without `version` | Converted to v1: `id` moves to the file name, invalid characters are repaired, collisions are numbered, and a string `extraArgs` is split. A legacy id owned by another profile's file name can't supply a Locker key; a versioned file with that collision keeps its file name. Eligible Locker keys are copied and read back before the old entry is removed |
| MCP with `approvals` | Servers kept; `approvals` removed |
| `.first-run-shown`, `.support-note-shown` | Flags moved to `state.json`; marker files deleted |

Originals go to one `upgrade` backup set. Locked or unreadable files stay untouched and retry on the next launch; a
one-time notice on the first panel open reports what was reset or failed and names the backup folder.

## settings.json

Format `"version": 1`. Missing values and `null` take the embedded defaults in memory. "File-only" settings have no
control in Settings.

| Key | Default | Meaning |
|---|---|---|
| `general.language` | `system` | `system` (Windows display language) or `en-US`, `es`, `fr`, `de`, `it`, `pt-BR`, `nl`, `pl`, `uk`, `tr`, `ja`, `ko`, `zh-Hans`, `zh-Hant`, `hi`, `id`, `vi`. Applies on restart. See [Translations](../README.md#translations) |
| `general.supportReminder` | `true` | Show the support reminder |
| `activation.tap` / `hold` | `togglePopup` / `newChat` | Copilot key short and long press. Also `showPopup`, `captureWindow`, `regionSelect`, `voice`, `none`. `voice` needs microphone permission and Windows *Online speech recognition* |
| `activation.fallbackHotkey` | `null` | Extra hotkey, for example `"Ctrl+Alt+H"` |
| `window.width` | `"40%"` | Opening width: scaled pixels (`200–4000`) or `"N%"` (`20–90`), clamped to `minWidth`, `maxWidth`, and the work area |
| `window.chatWidth` | `null` | Optional wider width once a chat starts (same forms as `width`; grows only; a manual resize overrides it for that opening) |
| `window.minWidth` / `maxWidth` | `320` / `800` | Width clamps in scaled pixels (`200–4000`; `maxWidth` ≥ `minWidth`) |
| `window.minHeight` / `maxHeightPercent` | `0` / `60` | Minimum height in scaled pixels (`0–4000`; `0` fits the bar) and maximum height as a percentage of the work area (`30–95`) |
| `window.chatHeight` | `null` | Maximum chat height in scaled pixels (`60–8000`); `null` uses `maxHeightPercent` |
| `window.growMode` | `grow` | `grow` (fit the conversation) or `full` (jump to maximum height on the first message) |
| `window.growDirection` | `auto` | `auto` (up unless there's no room above, then down), `up`, or `down`; the message bar stays fixed |
| `window.anchor` | `{ "monitor": "mouse", "x": 0.5, "y": 0.8 }` | Default spot. `monitor`: `mouse` (under the pointer when it opens), `active` (the app you last used, or the pointer after a desktop or taskbar click), `primary`, or a device name. `x`, `y`: `0–1` fractions of the free work area |
| `window.openSound` / `closeSound` | `off` | `off`, `windows:<event>` (for example `windows:Notification.Default`), or a `.wav` file name in `sounds\` |
| `window.backdrop` | `acrylicThin` | `acrylic`, `acrylicThin`, `mica`, `solid` |
| `window.theme` | `system` | `system`, `light`, `dark`, `highContrast` (Windows contrast themes always win) |
| `window.accent` | `hotline` | `hotline` (purple), `windows`, or `#RRGGBB` |
| `window.tintOpacity` / `luminosityOpacity` | `0.15` / `0.35` | Acrylic translucency (`0–1`) |
| `window.hideOnBlur` / `alwaysOnTop` | `true` / `true` | Hide on a click elsewhere; stay on top |
| `window.fontSize` / `fontFamily` | `null` / `null` | Text size (`10–32`; `null` = Windows default) and font family (`null` = Segoe UI Variable) |
| `window.scrollbar` | `auto` | `auto` (on scroll or hover), `visible`, `hidden` |
| `chat.defaultConnection` | `""` | Default connection id. Empty shows the first-run chooser and runs no CLI |
| `chat.localServers` | `[]` | More loopback model API base URLs for the first-run chooser (file-only; see [Local models](#local-models)) |
| `chat.order` | `[]` | Provider list order (connection ids; unlisted connections follow by name) |
| `chat.defaultPrompt` | `default` | System prompt for connections without their own |
| `chat.continueIn` | `null` | Shared Continue-in targets (`null` = the first Local connection's llama.cpp web UI, or none) |
| `chat.saveHistory` / `historyRetentionDays` | `true` / `30` | Save history, and days to keep it (`1–3650`) |
| `chat.notifyWhenDone` | `true` | Windows notification when an answer finishes in the background; selecting it opens the chat |
| `chat.notifyShowsText` | `false` | Put the answer text in that notification (`false`: the title and "Answer ready") |
| `chat.usageMeter` | `true` | Let the [usage meter](#usage-meter) check limits by itself. `false`: only what answers report, and **Refresh** |
| `chat.usageRing` | `fullest` | Window that fills the usage ring: `fullest`, `short` (5-hour, or per minute for an API key), or `weekly` |
| `chat.readAnswers` | `true` | A screen reader hears the finished answer as plain text (cut after about 2,000 characters); `false`: only "Answer ready" |
| `chat.historyListSize` | `300` | Saved chats read for Recent chats (`10–5000`; file-only) |
| `chat.thinkingIndicator` / `thinkingDelayMs` | `true` / `700` | Spinning cursor after this delay (`0–10000` ms) with no streamed text (`thinkingDelayMs` is file-only) |
| `chat.cliIdleMinutes` | `15` | Stop an idle Claude Code or agy after the panel has been hidden this long (`0–1440` minutes; `0`: never; file-only). The next message resumes the conversation, a few seconds slower. Commands it left running in the background stop too. Only with `keepCliSessions` on |
| `chat.resumeWhileTyping` | `true` | Typing `/resume ` opens and filters Recent chats at once (file-only) |
| `chat.cliTranscripts` | `true` | Read CLI history for reopened record-only chats (file-only). Missing or oversized transcripts open empty and still resume in the CLI |
| `chat.maxImagePixels` | `2048` | Longest edge (`256–8192`) of attached and captured images and PDF page images |
| `chat.attachSelection` | `auto` | `auto` (UI Automation only, no clipboard), `clipboard` (adds a restricted `Ctrl+C` fallback), or `off` |
| `chat.ocr` | `auto` | Offline OCR ([engines](#ocr)): `auto` (for models without vision), `always` (alongside images), `off` |
| `chat.voiceAutoSend` | `false` | Send dictated text when you release the key |
| `chat.memory` | `true` | Include `memory.md` in every chat's system prompt |
| `chat.memoryTool` | `ask` | The API remember tool: `ask`, `allow`, `off` (needs `chat.memory`; OpenAI-style connections need tools on) |
| `diagnostics.verboseLogging` | `false` | Verbose `hotline.log` (including scrubbed MCP stderr) and a key-status line in the panel |
| `diagnostics.testLinks` | `false` | Turn on `hotline://demo`, `hotline://selftest`, and `hotline://grips` (file-only) |
| `plugins.enabled` | `[]` | Plugin folder ids allowed to run (case-insensitive; see [Plugins](#plugins)) |
| `tools.approvals` | `{}` | MCP approval rules (`server/tool` or `server/*`: `allow`, `ask`, `deny`; an unknown word acts as `deny` with a warning) |

**Selection clipboard fallback:** `Ctrl+C` runs only when UI Automation reports no text pattern, and never in terminals
(Windows Terminal, console hosts, PuTTY, WezTerm, Alacritty, mintty, ConEmu, and others), RDP or VM consoles, or IDEs with
integrated terminals (VS Code, Cursor, Visual Studio, JetBrains). The clipboard must hold only supported memory formats
(≤ 64 MB). Hotline waits up to 450 ms, restores the clipboard within a 2-second watch window if the target process owns
it, and leaves outside clipboard changes alone.

**Widths and pixels:** at 200% Windows scaling, `640` scaled pixels occupy `1280` real pixels. Percent widths resolve
against the work area before the `minWidth` and `maxWidth` clamps.

### Broken files

A bad edit affects only the broken key; nothing is deleted or silently overwritten. Problems show in a panel notice (up
to 5 lines), in **Settings › Advanced**, and as `settings:` lines in `hotline.log` (values cut to 40 cleaned characters).

| File | Behavior |
|---|---|
| `settings.json` (bad value) | That key uses its default (out-of-range numbers clamp with a warning); a duplicate key uses its last value |
| `settings.json` (syntax error or unreadable) | Startup uses defaults; a live reload keeps the active settings; a save from Settings backs up the broken file first. A file without `version` uses defaults in memory and waits for the upgrade |
| `connections\<id>.json` (bad value) | That key uses its default (`approveAllTools` → `false`, `tools` → `chatOnly`); the connection still loads |
| `connections\<id>.json` (unreadable, unknown `type`, or bad file name) | Skipped, untouched, and named in the notice. An edit from Settings keeps ignored fields after backing up the original |
| `mcp.json` | A bad server entry is skipped; `approvals` is ignored with a warning; a syntax error keeps the last working server list for the session (`_lastGood`), or runs no servers if it was never valid |
| `prompts\*.md`, `actions\*.md` | Locked, oversized, or badly named files are skipped; an unreadable prompt falls back to `default.md` |

## connections\<id>.json

Format `"version": 1`. The file stem is the connection id: case-insensitive, 1–64 characters `[A-Za-z0-9._-]`, no
Windows device names or trailing dots; no `id` key is written. New files omit unset options; existing files keep unknown
keys and explicit `null`s.

| Key | Applies to | Meaning |
|---|---|---|
| `type` | all | `antigravity`, `claudeCode`, `codex`, `gemini`, `anthropic`, `openAiCompatible`, `local` |
| `name` | all | Name in the provider list |
| `model` | all | Model id (empty = the connection's default; Anthropic: `claude-opus-5-5`) |
| `effort` | all | Codex: `low` to `ultra`; agy: `low`, `medium`, `high` (`max` by hand); Claude Code and Anthropic: `low`, `medium`, `high`, `xhigh`, `max`; Gemini, OpenAI-compatible, and `local`: `low`, `medium`, `high` (`reasoning_effort`, plus `chat_template_kwargs` for `local`) |
| `prompt` | all | System prompt name (`prompts\<name>.md`; empty = `chat.defaultPrompt`) |
| `endpoint` | APIs | Base URL (`local` defaults to `http://127.0.0.1:8080/v1`) |
| `cliPath` | CLIs | Executable path (empty = detect) |
| `tools` | all | `chatOnly` (default) or `inherit` (a CLI uses its own tools in `workingDirectory`; an API uses `mcp.json`) |
| `workingDirectory` | CLIs | Working folder for `inherit` (empty = your user folder) |
| `approveAllTools` | CLIs | ⚠ Approve every tool request in `inherit` mode (`--dangerously-skip-permissions` or `--dangerously-bypass-approvals-and-sandbox`) |
| `args` | CLIs | Replaces the default launch flags (required stream and isolation flags stay; approval flags such as `--yolo` and `--trust` are stripped) |
| `extraArgs` | CLIs | Extra CLI arguments (array); the same permission and isolation filters apply |
| `keepCliSessions` | CLIs | `true` (default): one CLI conversation per chat, in the CLI's history; `false`: Hotline keeps and replays the chat |
| `keepInHotline` | CLIs | `false` (default): with `keepCliSessions` on, keep only the chat record; `true`: also store messages in `history\` |
| `autoUpdate` | agy | `false` (default): Hotline sets `AGY_CLI_DISABLE_AUTO_UPDATE=true`, so agy runs no background updater (it opens a console window); update with `agy update`. `true`: agy updates itself |
| `agent` | agy | Custom agent in `chatOnly` mode (default `hotline`) |
| `continueIn` | all | This connection's Continue-in targets (`[]` = none; omitted = `chat.continueIn`) |
| `images` | APIs | The model reads images (`false` by default for `local`, `true` otherwise; `false` sends OCR text) |
| `maxTokens` | APIs | Maximum output tokens (`1–1000000`; empty = model default; Anthropic: `64000`) |
| `contextWindow` | all | Context window in tokens for the context meter (`1000–100000000`, file-only). Omitted: a backend-reported window, local server metadata, or an estimate from the model name |
| `temperature` | Gemini, OpenAI-compatible, `local` | `0–2` (left out on OpenAI-compatible APIs when `effort` is set; always sent to `local`) |
| `refusalFallback` | Anthropic | Re-serve a safety-declined request with a suitable model (default `true`) |

API connections retry HTTP `429`, `503`, and `529` up to twice, honoring `Retry-After` or `retryDelay` (else 2 s, then
4 s); a wait over 60 s or an exhausted quota fails at once. **Test connection** checks the key and lists models.

### Local models

**Settings › AI connections › Add connection** offers **LM Studio** (`http://127.0.0.1:1234/v1`) and **llama.cpp**
(`http://127.0.0.1:8080/v1`). Each adds a `local` connection with its name and URL filled in.

- To run LM Studio, install it (`winget install ElementLabs.LMStudio`), download a model, and choose
  **Developer › Start server**. To run llama.cpp, install it (`winget install ggml.llamacpp`) and run
  `llama-server -m model.gguf -c 16384` with your GGUF file. A refused connection says how to start the server.
- The first-run chooser checks the preset URLs and any `chat.localServers` URLs with up to four probes at a time and one
  500 ms deadline, for example `"localServers": ["http://localhost:9000/v1", "http://[::1]:9001/v1"]`. A bare origin gets
  `/v1` appended. Refreshing or closing the chooser cancels the scan. The chooser reuses a connection only when its API base
  matches, path included.
- Discovery accepts only `127.0.0.1`, `localhost`, and `[::1]`; the log counts skipped URLs (other hosts, invalid URLs, and
  port `11434`). For loopback connections, discovery, model lists, and chat connect directly, with proxies and redirects off.
- With `contextWindow` omitted, the context meter reads the window from llama.cpp `/props` or LM Studio `/api/v0/models`,
  keeping any service prefix (an API base of `/private/v1` uses `/private/props`). It prefers LM Studio's loaded-model
  context, caches the reading per connection, and checks again when the model or endpoint changes. A failed lookup leaves
  chat available.
- PDFs reach a local server as page images or OCR text ([PDFs](#pdfs)).

## Attachments

Attach with `+`, `Ctrl+V`, or drag and drop; captures and the selected text attach the same way.

| Kind | Limit | What the model gets |
|---|---|---|
| Any | 10 per message | |
| Image (`.png`, `.jpg`, `.gif`, `.webp`, `.bmp`) | 20 MB after conversion to PNG | The image, scaled to `chat.maxImagePixels`; for a model without vision (`images` off), its [OCR](#ocr) text |
| Text and code files | 200 KiB; larger files are refused | The text |
| Word (`.docx`), Excel (`.xlsx`), PowerPoint (`.pptx`) | 200 KiB of extracted text, then a `[truncated]` line | Plain text in reading order under the original file name: paragraphs and tables, sheets in order with tab-separated cells, slides in order without speaker notes. Password-protected, damaged, and legacy (`.doc`) files are refused with a warning |
| PDF | 20 MB for all PDFs in a message | See [PDFs](#pdfs) |
| Selected text | 50,000 characters | The text, cut with a note |

### PDFs

A PDF goes whole to a connection that reads PDFs and as page images to one that doesn't.

| Connection | How the PDF arrives |
|---|---|
| Claude API, Gemini API, OpenAI-compatible | Native document input |
| Claude Code | An inline document block |
| agy | A saved file under `scratch\` that agy opens |
| Codex, `local` | The first 10 pages as images, or their OCR text for a text-only model |

- **Page images** come from Windows' built-in PDF renderer at about 150 DPI, fit within `chat.maxImagePixels` and
  16 megapixels whatever the display scale, and are named `<pdf> p1.png` and so on. They go as images to a model with
  `images` on and as OCR text to a text-only model when `chat.ocr` is `auto` or `always`. With `chat.ocr` off, a text-only
  model refuses the PDF ("can't read PDF files").
- **Limits:** a longer PDF sends its first 10 pages with a notice. One message's page images total at most 20 MB across
  its PDFs; past that the remaining pages are left out with the same notice, and a PDF with no room left is refused. Images
  read only for OCR text don't count. An encrypted or damaged PDF is refused as unreadable.
- **Follow-ups:** the chat and history keep the PDF; an edit or retry renders it again for the connection in use. The chat
  keeps at most 40 MB of page images; older ones are dropped (their OCR text stays), so those messages aren't resent with
  images and can't be regenerated on a connection that needs them. Regenerate refuses, keeping the answer, when any page
  has nothing the current connection takes.
- [`hotline ask`](#hotline-ask) sends page images only; it has no OCR.

### OCR

OCR runs on this PC. On a Copilot+ PC whose Windows AI text recognizer is ready, Hotline uses it; otherwise it uses
classic Windows OCR. Hotline never downloads the Windows AI model. `hotline.log` names the engine on first use
(`OCR engine: …`) and each read (`OCR: … read …`). If the Windows AI recognizer fails, Hotline uses classic Windows OCR
for the rest of the session.

## Chats with a CLI (agy, Claude Code, Codex)

- **Resume and working folder:** Hotline records each CLI session ID and resumes it (`agy --conversation`,
  `claude --resume`, `codex exec resume`). In `chatOnly` mode a chat runs in your user folder (agy adds
  `scratch\agy\Hotline` with `--add-dir` and joins the **Hotline** project if present); in `inherit` mode it runs in
  `workingDirectory`.
- **Reopened transcripts:** a record-only chat reads its messages from the CLI's history (`~\.claude\projects`,
  `~\.codex\sessions`, `~\.gemini\antigravity-cli\conversations`), without Hotline's prompt wrappers. A missing file opens
  empty and still resumes.
- **Recent chats:** `🕘`, `Ctrl+↑` (empty box), or `/resume [filter]`. Typing filters by title at once and, after a
  300 ms pause, by saved messages (rows show a snippet; record-only CLI chats match by title only). A row's menu (right
  click, the Menu key, or `Shift+F10`) pins or exports it; pinned chats list first, beyond `chat.historyListSize`.
  **Export this chat** saves the open chat as Markdown.
- **Edit and regenerate:** the pencil (✎) by a message, or **Regenerate** under an answer, drops that turn and everything
  after it (in the panel and in `history\<id>.jsonl`) and sends again. A CLI chat then continues in a new CLI
  conversation with the kept turns replayed. Not offered for record-only chats; regenerating needs the question's files
  (a reopened chat keeps only their names).
- **Continue this chat in ▸** opens the active CLI session in your default terminal, or hands a Markdown export to other
  CLIs and targets under **More…**.

## Continue in (chat apps and web pages)

Targets in `chat.continueIn` (or a connection's `continueIn`) appear after the CLIs:

```json
{ "kind": "web", "name": "llama.cpp", "url": "http://127.0.0.1:8080/?q={chat}&model={model}" }
{ "kind": "openWebUi", "name": "Open WebUI", "url": "http://localhost:3000", "model": null }
{ "kind": "app", "name": "LM Studio", "command": "%LOCALAPPDATA%\\Programs\\LM Studio\\LM Studio.exe", "copyChat": true }
```

| Kind | Behavior |
|---|---|
| `web` | Opens an `http` or `https` URL. Over 8,000 characters, `{last}` replaces `{chat}` and the full chat goes to the clipboard |
| `openWebUi` | Posts the full history to `{url}/api/v1/chats/new` with the Credential Locker API key (HTTPS or localhost only) and opens it |
| `app` | Starts `command` directly (no shell; `.bat` and `.cmd` refused; console apps get a terminal window) |

Placeholders: `{chat}` (whole conversation), `{last}` (last message), `{file}` (Markdown file), `{model}`. `copyChat: true`
also copies the Markdown. Settings presets: llama.cpp, Open WebUI, LM Studio, ChatGPT, Claude, Gemini. Invalid targets
warn in **Settings › Advanced** without blocking valid ones.

## mcp.json (tools for API connections)

```jsonc
{
  "version": 1,
  "mcpServers": {
    "files": { "command": "npx", "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\Users\\you\\Documents"], "trustReadOnlyHints": true },
    "off":   { "command": "some-server.exe", "disabled": true, "env": { "TOKEN": "${hotline:secret:some_token}" }, "cwd": "C:\\work" }
  }
}
```

Hotline writes `mcp.json` only to create it, to upgrade it, or for **Move to Credential Locker** in **Settings › Tools**
(after a backup).

- **Secrets:** an `env` value `${hotline:secret:<name>}` (`[A-Za-z0-9._-]`) resolves from the Credential Locker key
  `mcp:secret:<name>` at launch. A missing secret or a malformed `${hotline:` token fails only that server. Hotline omits
  tools whose name or input schema contains a known secret.
- **Approvals:** tools run for a connection with `tools: "inherit"`. Rules in `tools.approvals` apply in this order:
  `deny`, then `server/tool`, then `server/*` (`deny` and `ask` ignore case; `allow` needs exact case). Without a rule, an
  **Always allow** grant in `state.json` applies while the server, tool, and launch hash match; the hash covers `command`,
  `args`, `cwd`, the configured `env`, and a fingerprint of the Locker secrets used. A replaced secret, or an older grant for a server with Locker
  references, asks again. Otherwise
  every tool asks (an `ask` rule hides **Always allow**), including one the server marks read-only (`readOnlyHint`). A
  server with `"trustReadOnlyHints": true` runs its read-only tools without asking; removing it applies at the next call.
- **Windows connectors and lifecycle:** on Windows build 26220.7262 or later, `odr.exe` agent connectors appear as
  `windows-…`. Servers start on first use in a kill-on-close job and log up to 20 scrubbed stderr lines a minute each.

## Quick actions (actions\<name>.md)

Type `/` in the message box (`↑` and `↓` to move, `Tab` or `Enter` to pick, `Esc` to close). `/name text` adds your text;
`/name` alone applies to the attachments. The file's first line is its description. Defaults are created only when
`actions\` is missing; **Settings › Quick actions › Restore default actions** adds missing defaults and updates untouched
ones without touching edited files.

## Moving and resizing the panel

Hold **Alt** over the focused panel to show the move grip and edge handles. Drag the grip to move the panel; drag an edge
to resize it for this opening. Right-click the grip, or press `Ctrl+Shift+F10`, for:

- **Move** and **Resize** with the arrow keys, then `Enter` or `Esc`.
- **Save position and size as default:** writes `panel.anchor`, `width`, and `chatHeight` (scaled pixels) to `state.json`,
  leaving `settings.json` alone. Each saved item yields once you change its `settings.json` key. The anchor keeps
  `window.anchor.monitor`, so with `mouse` or `active` the spot applies on whichever monitor you use.
- **Back to the default spot.**

A pinned panel keeps a moved spot until you unpin it, it loses focus, or Hotline restarts.

## toolbar.json

Format `"version": 3`. **Settings › Window › Button rows** and **Settings › Chat and history** edit it. An example with
the shipped rows and style plus a changed shortcut, a pin outline, and one custom button:

```json
{
  "version": 3,
  "shortcuts": { "stop": "Esc", "pin": "Ctrl+K", "captureScreen": "" },
  "top": { "left": ["effort"], "center": ["model"], "right": ["provider"] },
  "bottom": { "left": ["pin", "copyLastAnswer", "captureWindow", "captureScreen", "captureRegion"],
              "center": ["prompt", "continueIn"], "right": ["recent", "newChat", "settings"] },
  "menu": [],
  "style": { "width": 1, "fill": true, "outline": false, "filled": false },
  "overrides": { "provider": { "span": 5 }, "pin": { "outline": true } },
  "buttons": {
    "summarize": { "label": "Summarize", "icon": "E8A5", "quickAction": "summarize", "shortcut": "Ctrl+Shift+1" }
  }
}
```

| Key | Meaning |
|---|---|
| `top`, `bottom` | `left`, `center`, `right` arrays (the first placement wins, in bottom-left → bottom-right → top-left → top-right order; omit an item to hide it) |
| `shortcuts` | Command id to key combination ([Panel shortcuts](#panel-shortcuts)) |
| `menu` | Ordered button ids inside a placed `more` button (no pickers, `more`, duplicates, or bar items) |
| `style` | Bar defaults: `width`, `fill`, `outline`, `filled`, optional `outlineColor` (`#RRGGBB`) |
| `overrides` | Per-item `width`, `outline`, `filled`, `outlineColor`; pickers use `span` instead of `width` |
| `buttons` | Custom buttons by id (1–32 characters `[A-Za-z0-9-]`, case-insensitive; up to 24 definitions and 40 items a group) |

Built-in ids: `pin`, `captureWindow`, `captureScreen`, `captureRegion`, `effort`, `model`, `provider`, `prompt`, `recent`,
`continueIn`, `newChat`, `settings`, `more`, `copyLastAnswer`, `context` (the context meter), `readAnswer` (reads the last
answer to a screen reader), and `usage` (the [usage meter](#usage-meter)). The last three aren't on the default bar.
`stop` and `spacer` are reserved.

- **Width and fill:** a cell is 40 × 36 scaled pixels; a button is one cell high, with `width` `0.5`, `1`, `2`, `3`, or `4`
  (default `1`). With `style.fill` (default `true`), spare row room is shared by button `width` and picker `span`; buttons
  keep at least their cell minimum and overflow into `...` instead. With `fill: false`, items use their exact size.
- **Pickers:** `effort`, `model`, and `provider` have default spans `3`, `4`, `5` (minimum widths 56, 84, and 72 DIPs),
  shrink and then hide in `effort` → `provider` → `model` order, and never overflow.
- **Appearance:** `outline: true` draws a 1.5 px border (the accent, or `outlineColor`); `filled: true` draws a
  background. Pickers and buttons inherit separately (`overrides`, then `style`, then defaults).
- **Overflow:** short rows move the last `center` buttons, then the last `left` buttons, then the first `right` buttons
  into an automatic `...` menu, keeping at least the rightmost button and keeping `more` as long as possible.
- **Custom buttons** take `label` (≤ 40 characters), `icon` (Segoe Fluent hex `E000–F8FF`), an optional `icons\<id>.png`
  (PNG ≤ 256 KB, 16–256 px), an optional `shortcut`, and one action:
  - `"quickAction": "<name>"` applies an action from `actions\`.
  - `"text": "..."` inserts up to 2,000 characters; add `"send": true` to send at once.
  - `"plugin": "<id>"` attaches the text of a plugin that is turned on ([Plugins](#plugins)).
- **Reading and saving:** follows [File rules](#file-rules). Files below v3 use defaults with a warning; higher versions
  load read-only. An outside edit shows a reload notice in Settings.
- **Defaults:** a file that lists an area keeps it as written, so a bar saved before an item joined the default gets it
  only when you add it or select **Reset the bar** (layout and look back to the defaults; `shortcuts` kept).

### Panel shortcuts

Shortcuts work only while the panel has focus. Built-in commands use `shortcuts`; custom buttons use
`buttons.<id>.shortcut`.

| Command | Default | Action |
|---|---|---|
| `stop` | `Esc` | Stop a streaming answer |
| `newChat` | `Ctrl+N` | New chat |
| `recent` | `Ctrl+H` | Recent chats |
| `settings` | `Ctrl+,` | Open Settings |
| `pin` | `Ctrl+P` | Pin or unpin |
| `copyLastAnswer` | `Ctrl+Shift+C` | Copy the latest completed, nonempty answer |
| `captureRegion` | `Ctrl+Shift+R` | Capture a region |
| `prompt` | `Ctrl+Shift+P` | Open the prompt library |
| `effort` | `Ctrl+E` | Next effort |
| `model` | `Ctrl+M` | Next model |
| `provider` | `Ctrl+Shift+M` | Next connection |
| `captureWindow` | `Ctrl+Shift+W` | Capture the previous window |
| `captureScreen` | `Ctrl+Shift+S` | Capture the screen |
| `continueIn` | `Ctrl+Shift+I` | Open Continue in |
| `more` | `Ctrl+Shift+O` | Open the placed More menu, else the first automatic overflow |
| `context` | `Ctrl+Shift+U` | Show the context meter's numbers (exact when the backend reports usage: Claude Code, Claude API, Gemini, OpenAI, Codex turns without tools; else an estimate) |
| `readAnswer` | `Ctrl+Shift+A` | Read the last completed answer to a screen reader |
| `usage` | `Ctrl+Shift+L` | Show the usage meter's limits |

Conflicts resolve `stop` first, then built-ins in table order, then custom buttons in file order; a loser turns off with a
warning and keeps its string. Only `stop` takes a bare typing key; other commands need `Ctrl`, `Alt`, or `Win` (or
`F1–F24`). `Enter` and editing combinations (`Ctrl+A/C/V/X/Y/Z`, `Ctrl+Tab`, `Ctrl+Backspace`, `Ctrl+Shift+Z/Tab`) are
reserved. `""` turns a shortcut off; `null` or omitted uses the default. Key repeats (except for `stop`), AltGr, and IME
composition are ignored.

**Settings › Chat and history › Reset all shortcuts** (after a confirmation) removes every built-in command from
`shortcuts` in one save with one backup set. Unknown keys, the layout, and custom buttons' shortcuts stay; a custom button
holding a default loses it to the command with the usual warning. Each command's own **Reset** does the same for one
command.

## Usage meter

The `usage` bar item shows how much of the active connection's plan is left. It isn't on the default bar: add **Usage
limits** in **Settings › Window › Button rows**. Its ring fills with one window (`chat.usageRing`; amber from 80%, red
from 95%), the tooltip lists every window, and selecting it (or `Ctrl+Shift+L`) opens a notice with each window's use and
reset time, the reading's age, and **Refresh**. No reading costs a model turn.

| Connection | After each answer | Check (reading missing or over 2 minutes old) |
|---|---|---|
| Claude Code | `rate_limit_event` lines in its output (5-hour and weekly) | `claude -p /usage` |
| Codex | The turn's `rate_limits` record in its session log under `CODEX_HOME` (default `~\.codex`) | `codex app-server` |
| agy | — | `agy -p /usage`, per model group; also after every fifth agy answer |
| Claude API | `anthropic-ratelimit-*` headers (requests and tokens per minute) | — |
| OpenAI-compatible | `x-ratelimit-*` headers, when the server sends them | — |
| Gemini API, `local` | — | — |

- **Checks** run when the notice opens, the panel is visible, and `chat.usageMeter` is on; one at a time per connection,
  ended after 15 seconds, each with that connection's own CLI and settings. No check starts while the panel is hidden,
  and one in flight stops when it hides. **Refresh** always runs one.
- **No limits:** for a connection with no source, the item hides itself; in the `...` menu it stays, dimmed, with "This
  connection reports no usage limits". An API window without a `-limit` header shows as text only.
- **Failures** (CLI missing, signed out, timeout, unreadable output) show one line in the notice; the ring keeps the last
  reading, dimmed. A window past its reset time shows 0% with "reset since". Readings stay in memory only.
- **Off the bar, off entirely:** while `usage` is on no row and not in the `more` menu, the meter keeps no readings, reads
  no Codex log, runs no check, and its shortcut does nothing.
- **Plugin meters** appear as their own sections under the connection's windows. They never fill or color the ring. With
  plugin meters, the item shows even for a connection with no limits, with an empty ring.

## Plugins

A plugin is a local program that adds meters to the usage notice or text to a message. Hotline sends it one JSON request
and shows or attaches the answer; it never runs inside Hotline. The protocol, `plugin.json`, and the samples are in
[samples/plugins](../samples/plugins/README.md).

- **Install:** put the plugin in `plugins\<id>\` (letters, digits, `-`, and `_`), or select **Install samples** in
  **Settings › Plugins** to copy Hello and Service status there. Installing again keeps existing files and switches.
- **Turn on:** only ids in `plugins.enabled` run. Turning a plugin on in **Settings › Plugins** shows the resolved
  executable path, arguments, and capabilities and asks first. Backup import does the same and leaves missing or invalid
  plugins off. Turning one off revokes it at once, even if the save fails, and cancels its pending requests.
- **Meters** (`meters`): read when the usage notice opens, at most once per the plugin's `refreshSeconds` (at least 60).
  Closing the notice, switching connections, or hiding the panel cancels the read. A failing, silent, or invalid answer
  shows one "couldn't read" line with the reason.
- **Text** (`text`): only on request, from **From a plugin** in the attach menu or a custom button with
  `"plugin": "<id>"`. The answer becomes a text attachment named after its title, which you can remove before sending.
  Hiding the panel or changing chats cancels the request.
- **Settings › Plugins** lists each plugin's name, id, capabilities, and command line, with an on/off switch, its last
  error, **Open folder**, and a link to the protocol.
- **Trust:** a plugin runs with your rights, like an MCP server, in a kill-on-close job with only its own pipes. Hotline
  starts it only from local drives without reparse points, ends it after 15 seconds, discards its standard error, and
  strips control characters from its answer.

## hotline ask

`hotline ask` runs one turn from a terminal (Git Bash, PowerShell, or cmd) through an API or local connection. It needs
the installed MSIX, works with the panel open or closed, opens no window, and saves no history or settings.

```
hotline ask [--connection <name>] [--model <id>] [--file <path>]... [--json] [--no-stream] [--] <prompt...>
```

| Part | Behavior |
|---|---|
| Prompt | Options come before the first prompt word; `--` allows a prompt that starts with a dash. A nonblank prompt is required, also with piped input. `hotline --help` and `hotline ask --help` print the usage |
| Connection | `chat.defaultConnection` (the panel writes it when you switch). `--connection` picks one by its unique name, ignoring case; `--model` changes the model for this turn only. Claude Code, Codex, and agy connections are refused |
| Files | `--file` takes UTF-8 text (200 KiB) or a PDF (20 MB), in order; a relative path starts from the shell's folder. Images are refused. Redirected UTF-8 input attaches as `stdin.txt`, cut to 200 KiB with a warning. A PDF follows [PDFs](#pdfs) but never uses OCR, so a text-only local model refuses it |
| Tools | Always chat-only: no MCP tools, and `approveAllTools` is ignored |
| Output | The answer streams to standard output. `--no-stream` prints it when complete; `--json` prints one object, for example `{"connection":"Local model","model":"model-id","answer":"text"}` (`model` is `null` when the backend chooses). Statuses, warnings, and errors go to standard error |
| Exit status | `0` success or help; `1` backend, attachment, configuration, or I/O error; `2` invalid arguments or an unknown or ambiguous connection name; `3` `Ctrl+C`; `4` no connections, or no valid default and no `--connection` |

API keys come from the same user's Credential Locker. Connections need HTTPS, or HTTP to loopback; redirects are off.

## Backup (Settings › Backup)

**Export** saves the selected categories (`settings.json`, `toolbar.json` with `icons\*.png`, `mcp.json`, `sounds\*.wav`,
`connections\*.json`, `actions\*.md`, `prompts\*.md`) and a `hotline-export.json` manifest into
`hotline-settings-<yyyyMMdd-HHmm>.zip`. It never exports `state.json`, logs, history, `memory.md`, backups, or API keys.
`mcp.json` exports as is; plain-text `env` values get a warning that suggests **Move to Credential Locker**.

**Import** checks file names and content, leaves newer files untouched, skips connection files with an `id` in the body,
and makes one `import` backup set before replacing files. It asks first when the backup holds programs or permissions:
MCP commands, `env`, and `approvals` (`env` values masked, `allow` rules listed first); CLI or tool-enabled connections;
`args`, `extraArgs`, or `cliPath`; Continue-in `app` commands; and plugins it would turn on. It also asks when a connection
changes endpoint, or when it would reuse a saved API key whose earlier endpoint is unknown, and shows the destination.

## Support bundle (Settings › Advanced)

**Create support bundle…** saves `hotline-support-<yyyyMMdd-HHmm>.zip` for a bug report, holding:

- `report.txt`: Hotline, Windows, and .NET versions; packaged or not; up to 50 settings and toolbar problems (quoted
  values, connection file names, MCP tool names, and button ids blanked); each connection's type and a few switches; the
  bar's item counts; and a fixed list of settings that hold no text, paths, or names.
- `hotline.log`: the last 1 MB of `hotline.log.1` and `hotline.log`, from a whole line.

It reads `toolbar.json` only for counts and problems and reads no other file: never history, `memory.md`, prompts,
actions, `mcp.json`, connection files, icons, sounds, `state.json`, or API keys. Both files are scrubbed of secret-shaped
text, email addresses, the profile folder (shown as `%USERPROFILE%`), and the user and PC names.

## Codex

Hotline runs `codex exec --json` per message. In `chatOnly` mode Codex runs in a read-only sandbox in your user folder
without `config.toml`; in `inherit` mode it runs in a `workspace-write` sandbox in `workingDirectory` (`approveAllTools`
bypasses it). Models come from `codex app-server`, `~\.codex\models_cache.json`, or a built-in list.

## agy permissions

In `inherit` mode, agy uses `~\.gemini\antigravity-cli\settings.json` (`permissions.allow`, `deny`, `ask`) and denies
anything that would prompt. **Settings › AI connections › Allow read-only commands** adds a curated read-only allow list
after a preview.

## App Actions (Click to Do)

Hotline registers **Ask Hotline about this text/image** and **Summarize/Translate/Fix/Explain with Hotline**
(`hotline-action://ask?text=…` and `hotline-action://run/summarize?text=…` in `Public/actions.json`). Quick actions run by
themselves only when Windows invokes them. With a draft in the box, the draft stays and the action waits in a notice
with its own **Send**.

## Links

`hotline://settings` opens Settings; `hotline://tray` starts Hotline in the tray. With `diagnostics.testLinks: true`,
`hotline://demo`, `hotline://grips?show=1|0`, and `hotline://selftest` work ([TESTING.md](TESTING.md)). A
`hotline://key` link only shows or toggles the panel; it never starts voice or reads the selection.

## Glossary

- **Backup set:** a `backups\<yyyyMMdd-HHmmss>-<reason>\` folder holding the files one operation replaced.
- **Connection id:** the case-insensitive stem of a `connections\<id>.json` file.
- **DIP (scaled pixel):** a Windows UI unit; multiply by the monitor's scale to get real pixels.
- **Record-only chat:** a CLI chat whose messages live only in the CLI's history (`keepInHotline` off).
- **Work area:** a monitor's space without the taskbar.
