# Testing Hotline

Run the automatic checks first, then the hands-on checklist for physical input, multi-monitor behavior, and visuals. Logs live in `%USERPROFILE%\.hotline\logs\hotline.log` (**Settings › Advanced › Detailed logging** adds `DEBUG` lines).

**Contents:** [Automatic checks](#1-automatic-checks) | [Hands-on checklist](#2-hands-on-checklist) |
[Terminal alias](#terminal-alias) |
[Not yet checked by hand](#not-yet-checked-by-hand-063-07-multi-monitor-and-the-2026-11-29-fixes) | [Glossary](#glossary)


## 1. Automatic checks

```powershell
dotnet test --project tests\Hotline.Core.Tests\Hotline.Core.Tests.csproj   # unit tests (Core logic, schemas, fixtures, localization)
powershell -File tests\smoke\smoke.ps1 -Install                           # builds, installs, drives the real app (-WithAgy optional)
bash scripts/ci-local.sh --repeat 3                                       # the CI workflow's steps on this PC (no Actions minutes needed)
```

`smoke.ps1` launches the installed package, tests protocol/fast-path/hotkey/live-reload/corrupt-settings/quit behavior, and waits for `selftest complete: <n> checks, <m> failed` (failing on any `FAILED` line). Do not type while it runs; it leaves Hotline running in the tray.

### Real-input checks (`tests/input/focus.ps1`)

Sends the real Copilot key (LWin+LShift+F23) and mouse clicks to the installed Hotline, with a File Explorer window of its
own as the app you were in. It takes over the keyboard and mouse for a minute or two: run it only with the PC owner's OK.

```powershell
powershell -File tests\input\focus.ps1                      # click: stays open after the key, closes on a click away; quick: key twice closes, focus back, next press opens
powershell -File tests\input\focus.ps1 -Checks child        # kills Hotline during a CLI turn: the whole CLI tree must end (spends one turn)
```

It relaunches itself hidden (Windows gives focus back to the console that sent the input, so a run from a terminal would
see the terminal take focus), prints one line per check, leaves the panel closed and exits with the number of failures.
Windows counts a minimized window as visible: the checks use visible and not minimized.

Headless self-tests (requires `"diagnostics": { "testLinks": true }` in `settings.json`; results logged as `selftest`):

| Link (`Win+R`) | Checks |
|---|---|
| `hotline://selftest` | Off-screen transcript rendering, OCR, `/` list, rate-limit notice, all settings pages, toolbar size/profile layouts |
| `hotline://selftest?voice` | Dictation setup (never opens the mic): `Success` or reason |
| `hotline://selftest?selection` | Reads foreground selection via UIA (logs length only). **Requires marker file** |
| `hotline://selftest?tools` | Starts `mcp.json` servers and lists tools. **Requires marker file** |
| `hotline://selftest?memory` | After the checks: 200 scripted turns off-screen; logs managed heap, working set, private bytes and slowest render every 25 turns, then after a new chat (2026-11-29: 523 MB at 200 turns, slowest render 55 ms) |
| `hotline://selftest?memorykinds` | Memory added per answer for each Markdown kind (text, list, code, table, math, inline, SVG) |

`?selection`, `?tools`, `?memory` and `?memorykinds` require an empty marker file `%USERPROFILE%\.hotline\.allow-selftest-extras` (`type nul > "%USERPROFILE%\.hotline\.allow-selftest-extras"`) so web pages cannot trigger them. Delete it when finished.

## 2. Hands-on checklist

### Key, focus, and windowing
- [ ] **Copilot key**: short press opens/closes on the active monitor; long press runs `activation.hold`; **Settings › General › Open Copilot key settings** opens Windows Settings.
- [ ] **Extra hotkey & startup**: `activation.fallbackHotkey` (e.g. `Ctrl+Alt+H`) toggles the panel; **Start with Windows** launches Hotline in the tray at sign-in.
- [ ] **Scaled widths**: at 100% and 200% scaling, test `window.width` as `640` and `40%`, and `window.chatWidth` (`700`, `60%`) growth and reset on `Ctrl+N`. Check `minWidth: 320` / `maxWidth: 800` clamps and manual resize override; verify validation rejects invalid values (`19%`, `4001`, words).
- [ ] **Saved spot (`state.json`)**: Alt-drag and **Save position and size as default**. Verify `settings.json` is untouched and `state.json` records `panel.width`, `panel.chatHeight` (in scaled pixels), and `panel.anchor` with `over` values. Reopen at 100%/200%, test **Back to the default spot**, and verify changing `window.width` overrides only width.
- [ ] **Grow mode & multi-monitor**: verify `window.growMode: "full"` jumps to max height on first message and `growDirection` (`auto`/`up`/`down`) holds. Alt-drag and capture region/window across monitors with different DPI scaling; verify a pinned panel keeps its size in scaled units.

### Toolbar v3, shortcuts, and appearance
- [ ] **Button rows & fill**: drag buttons and pickers across the 6 groups, `Not shown`, and "The … button's box" (`menu`). Toggle **Fill available row space** (`style.fill`) at narrow and wide widths at 100%/200% scaling; verify numeric `width` (`0.5, 1, 2, 3, 4`) and picker `span`.
- [ ] **Outline & themes**: test `outline` and `filled` on bar and pickers (`effort`, `model`, `provider`) across light, dark, high contrast, and Windows contrast themes.
- [ ] **Custom buttons & icons**: add quick-action and text/send buttons with custom `.png` icons; verify icon replacement, missing quick-action notice, and case-insensitive id matching.
- [ ] **Panel shortcuts**: verify all defaults, Stop (`Esc` and remapped), conflict order (Stop > built-ins > custom), `""` disable, AltGr pass-through, IME composition suppression, and that `toolbar.json` stays `"version": 3`.
- [ ] **Reset all shortcuts** (Settings › Chat and history, after the shortcut cards): Cancel changes nothing; Reset puts every command back to its default, keeps the bar layout, unknown `shortcuts` keys and custom buttons' shortcuts, and makes one `backups\<stamp>-save\` folder. With `toolbar.json` edited outside meanwhile it saves nothing and shows the reload note. Each card's own button reads **Reset**.
- [ ] **Show context** (two monitors): open from monitor B's desktop, pin, click monitor A's desktop, then grip menu › **Back to the default spot**: it stays on B. Esc gives focus back to B's desktop; pressed again over an app first, Esc gives focus to that app.
- [ ] **Default entry by place**: in a translated interface, a model or effort named like the Default label can be picked as itself; typing the label (or English "Default") in Settings › AI connections still means default.
- [ ] **Settings notices**: a failed action, a save problem, Reset settings and an outside toolbar.json edit all show their notice under the page title (not above it), with the same spacing; every confirmation (remove a connection, delete an action, approve all tools, agy read-only rules, reset, Reset all shortcuts, import with programs) has Cancel as the default button.
- [ ] **MCP read-only trust**: with an API connection on "Use Hotline's tools", a read-only MCP tool asks in the panel (Allow once / Always / Deny); after Always it runs unasked; with `"trustReadOnlyHints": true` on its server in `mcp.json` it runs unasked from the start, and removing the key asks again at the next call.
- [ ] **Default bar**: with no `toolbar.json` (or after **Reset the bar**) bottom-left reads Pin, Copy last answer, then the three captures; an existing file keeps its layout.

### Files, upgrade, reset, and backup
- [ ] **Safe edits**: add unknown keys to `settings.json`, `connections\*.json`, and `toolbar.json`; save a Settings edit and verify unknown keys survive, `version` stays `1`/`3`, originals go to one `backups\<stamp>-save\` folder, and no `.bak`/`.bad` files are created.
- [ ] **Broken & newer files**: set a higher `version` on reload (file stays untouched, notice shown); save syntax-broken `settings.json` or `mcp.json` (active session stays running, notice shown).
- [ ] **Pre-freeze upgrade**: in an isolated profile with pre-freeze fixtures, verify one `backups\<stamp>-upgrade\` folder, one-time notice listing reset files, and no new backup on restart. Test locked-file / denied-backup retry and connection id / Locker key normalization.
- [ ] **Starter files & Reset**: delete each starter file and restart (restored from defaults, `.defaults\` refreshed). Run **Reset settings** and **Reset everything**; verify one `backups\<stamp>-reset\` folder, `state.json` cleared, newer files kept, and connections/MCP/Locker keys handled per mode.
- [ ] **Backup export/import**: export with plaintext MCP `env` (notice warns without values); import on a fresh profile (review masks `env`, lists `tools.approvals` allow rules first, lists missing secrets; Cancel writes nothing; Import creates one `backups\<stamp>-import\` folder and applies live). After a failed save (make `settings.json` read-only, change the font size in Settings), import a backup with a different font size, clear read-only and change another setting: the imported font size stays. Add a connection while `settings.json` is read-only (its file is written), change its `model` by hand, clear read-only and change another setting: the hand `model` stays. With a connection whose `endpoint` is `42`, type a valid URL in Settings › AI connections › Endpoint, tab out and click **Test** at once: it tests the new URL.
- [ ] **Reloads around an import**: cancel an import at the program confirmation, run one that is refused (a damaged package) and one that succeeds; after each, a hand edit to `settings.json` still applies live. After a failed save (read-only `settings.json`, change the font size), import a backup holding only `mcp.json` or `toolbar.json`, clear read-only and change another setting: the pending font size is saved.

### Chat, attachments, voice, tools, and stability
- [ ] **Core chat**: stream an answer with each connection, stop (`Esc`/Stop), retry on error, cycle effort/model/provider, open Recent chats (`🕘`, `Ctrl+↑`, `/resume`), and test code/table Copy and single-drag selection.
- [ ] **Selected text, captures & OCR**: verify UIA chip, password-box exclusion, `clipboard` mode restore (excluding terminals), `+` window/screen/region captures, drag-drop/`Ctrl+V` paste, and offline OCR for non-vision connections.
- [ ] **OCR engine**. Send a screenshot with text to a text-only connection (`chat.ocr` `auto`). On a Copilot+ PC the log says
      "OCR engine: Windows AI text recognizer (ready)" and "OCR: Windows AI read an attached image"; on other PCs "OCR engine:
      classic Windows OCR (Windows AI text recognizer: …)" and "OCR: classic Windows OCR read …". Either way the answer quotes
      the screenshot's text, and a scanned PDF's pages log the same engine.
- [ ] **Office attachments**. Pick a `.docx` with paragraphs and a table, drag in an `.xlsx` with two named sheets and an empty cell, and paste a `.pptx` file copied from Explorer with slides reordered and speaker notes. Verify the original filenames on the chips. Send to a text-capable connection and verify paragraph, cell, sheet, and slide order, tab-separated cells, and omitted notes. For extracted text over 200 KiB, verify the `[truncated]` line. Attach a password-protected Office file, a damaged Office file, and a legacy `.doc`. Each shows a warning and adds no chip.
- [ ] **PDF attachments**. Attach a small text PDF (a few pages with a recognizable phrase) and ask for a summary on a Claude API, a Gemini API, a Claude Code connection (chat only, then Inherit) and agy (chat only); each answer quotes the phrase. Claude Code (inline document block) and agy (`view_file` on the saved file) are untested against the real CLIs. Codex can't open PDFs (live test: "can't access the PDF with the available file tools"), so a Codex connection gets the pages as images: its answer quotes the phrase. Verify the chip shows the file name with a `PDF` tile. Attach a `.txt` renamed to `.pdf` (warning, no chip) and a PDF over 20 MB (size warning, no chip). Reopen the chat from History: the message names the PDF and Regenerate says it wasn't kept.
- [ ] **PDF pages for local models**. On a Local connection with an image model (for example Gemma 26B, `images` on), attach the
      same PDF and ask for a summary: the answer quotes the phrase, the sent message shows only the PDF chip, and the log says
      "PDF pages: N page attachment(s)". On a text-only Local model (for example E2B, `images` off) with `chat.ocr` `auto`: the
      answer quotes the phrase from the OCR text. Set `chat.ocr` to `off`: sending refuses with "… can't read PDF files." and the
      draft keeps the chip. Attach a 12-page PDF: a notice says "Sent the first 10 of 12 pages of …". Edit the message (✎): the
      tray holds the PDF alone. A password-protected PDF on the Local connection: "… couldn't be read." and the draft stays.
- [ ] **PDF pages at display scaling**. At 200 % display scaling with `chat.maxImagePixels` 8192, attach a large square
      poster-size PDF on a Local image model: Task Manager shows Hotline's memory rise by well under 1 GB while it prepares, and the
      answer reads the page. Attach a PDF of large scanned pages: a notice says "Sent the first N of … pages".
- [ ] **Stopping PDF preparation**. On a text-only Local model with `chat.ocr` `auto`, send a 10-page scanned PDF and, while it is
      prepared, choose **New chat**: type a question and send it at once; it is sent (not ignored) and nothing from the old PDF
      appears. Repeat, pressing the stop shortcut (Esc) instead: the draft and PDF chip stay. Repeat, switching connection: the
      preparation stops at once with the "connection changed" warning and the draft stays.
- [ ] **Edit with a replaced file**. Edit (✎) a question with `a.pdf`, remove the chip, attach `b.pdf`, then ✎ another question or
      Regenerate: "unsent changes" stops it and the edit keeps `b.pdf`.
- [ ] **Office attachment across chats**. Drag in a large, valid workbook with recognizable test text and choose **New chat** before its chip appears. Once extraction has had time to finish, verify that the new tray is empty and the next sent message has no attachment. Repeat by pasting the file from Explorer. Attach the workbook again in the new chat and verify that its chip appears.
- [ ] **Image intake across chats**. Paste a large image, drag one in from a browser, and take a screen and a region capture, each time choosing **New chat** (and, separately, resuming another chat from History) before the chip appears. Verify the new tray stays empty and the next sent message has no attachment.
- [ ] **Prompts**: Settings › Prompts › Delete on a custom prompt asks "Delete the prompt …?" first; Cancel keeps it, Delete removes it and leaves a copy under `%USERPROFILE%\.hotline\backups\<time>-save\prompts`. Make the backups folder unusable (a file named `backups`): Delete shows the failure notice and the prompt stays.
- [ ] **Quick actions, memory & voice**: test `/`, custom action create/rename/delete (including locked-file notice; delete leaves a copy under `%USERPROFILE%\.hotline\backups\<time>-save\actions`), `/remember`, model remember-tool approval, and hold-to-talk voice (`Esc` cancels, `chat.voiceAutoSend`, missing Speech setting prompt).
- [ ] **MCP tools & Continue in**: test that a read-only tool asks unless its server has `trustReadOnlyHints`, vs `Allow once`/`Always`/`Deny`, `ask` rules hiding Always, **Revoke** in Settings › Tools, **Move to Credential Locker** (`backups\<stamp>-save\mcp.json`), server shutdown on exit, App Actions (Click to Do), and **Continue in** targets (CLIs, Open WebUI, `llama.cpp`, LM Studio).
- [ ] **Notices, guards & Narrator**: clear `shown.firstRun` / `shown.supportNote` in `state.json` and verify one-time notices + `chat.notifyShowsText` on/off toasts. Close Settings during failing saves or open dialogs, toggle flyouts rapidly, quit/relaunch (`hotline://tray`) with one tray icon, and spot-check Narrator names on bar items, remove chips, and Settings rows.
- [ ] **Unsent edit and usage reset times**. Press ✎ on a question, change its text, then press ✎ on another question and Regenerate on an answer: each shows "This edit has unsent changes…" and keeps the edit. Press ✎ without changing anything, then ✎ on another question: it switches. With a usage meter whose reset is within a week but not today, the tooltip shows the weekday and time (`Tue 4:30 PM`), never `Tue P`.
- [ ] **Cut-off answer**. Stop a Gemini or OpenAI-compatible stream before its finish marker (or use a filtered answer): the partial text stays with the "cut off" notice, no "answer ready" notice or toast, and Copy last answer skips it.

### Terminal alias

- [ ] On an installed MSIX, repeat the alias checks in Git Bash, PowerShell, and cmd. With the GUI closed and then open, run
  `hotline --help`, `hotline ask`, and a successful ask. Verify the command creates no window, panel, or tray icon.
  Check the exit status with `$?` in Git Bash, `$LASTEXITCODE` in PowerShell, or `%ERRORLEVEL%` in cmd.
  Expect 0 for help or success and 2 for the missing prompt.
- [ ] Select a keyed API connection that already works in the panel. Verify the alias uses the key from the same user's Credential
  Locker. From a folder with a UTF-8 `sample.txt`, run `hotline ask --file sample.txt --json "Repeat the attached text"`.
  Check that the relative path resolves from the shell's folder. Pipe UTF-8 text with accented and non-Latin characters into
  `hotline ask --json "Repeat the attached text"`, and verify the text survives both the input and the redirected output.
- [ ] With ConPTY disabled in mintty, run `hotline ask "hello"` without redirection and verify it starts answering without
  waiting for EOF. Repeat with `printf 'piped text' | hotline ask "Repeat the attached text"` and with
  `hotline ask "Repeat the attached text" < sample.txt`. The piped and file input should arrive as `stdin.txt`.
- [ ] With a controlled mapped network drive, pass one of its files to `hotline ask --file`. Expect exit 1 before a backend
  request or a file open on the share.
- [ ] Press Ctrl+C once during a slow answer, then repeat while a pipe producer keeps stdin open without sending data.
  Repeat with a fake backend streaming a large answer while a consumer holds stdout open without reading. Test that case
  again with `2>&1` before the pipe. Verify cancellation returns exit 3 promptly each time. Snapshot `%USERPROFILE%\.hotline`
  settings and history before and after the terminal checks and verify no files were created or changed there by the CLI.
- [ ] In the panel, use a recording HTTP proxy and a fake loopback server with a dummy API key. For each API connection type,
  run the model-list **Test** and send a chat. Also exercise the Open WebUI target's **Test** and **Continue this chat in**.
  Verify the local server receives the requests and the proxy sees none of them.

### Not yet checked by hand (0.6.3, 0.7, multi-monitor and the 2026-11-29 fixes)
- [ ] `Ctrl+Shift+F10` then Move or Resize with the arrow keys, Enter and Esc; tray icon by keyboard (Tab to the tray, Enter).
- [ ] **Capture window** from the Copilot key on a second monitor gives `window-HHmmss.png` of the window you were in; minimized,
      it shows a notice. If not, read the `toggle:` and `deactivated:` lines in `hotline.log`.
- [ ] Unplug a monitor, change scaling or move the taskbar under an open pinned panel: it recovers on screen at the right width.
- [ ] Hold Esc while an answer streams (stops, panel stays). Tap the voice button and click another app (stops listening).
- [ ] A Windows App Action (Click to Do › Summarize) with a draft already in the box only fills the box; it never sends the draft.
      Needs a Copilot+ PC.
- [ ] Two monitors of different scaling: each first open on the other monitor has the right size (log `place: DPI change to …:
      keeping …`). Click the other monitor's empty desktop or taskbar, press the key: it opens there, reopens there after a key
      or Esc close, and focus goes back to that desktop or taskbar. Click an app: the next open follows the app.
- [ ] Close the panel during Ctrl+Shift+F10 Move or an Alt-drag (unpinned): the next open uses the default spot. Capture screen
      after opening from the other monitor's desktop grabs that monitor.
- [ ] **Move to Credential Locker** opens its dialog; **Reset the bar** keeps your shortcuts; a height-only Alt-drag keeps the
      chat width growing; a saved width wider than `maxWidth` reopens at that width.
- [ ] The upgrade notice appears once on the first panel open after upgrading and names the backup folder.
- [ ] A long answer with a few SVG drawings: small icons show at their own size, the panel stays responsive; a long chat
      from history reopens without freezing and **Copy last answer** copies it.
- [ ] A half-written draft, then a Windows quick action: the draft stays and a separate Send appears.
- [ ] Open the panel during `hotline://selftest` (test links on): the test stops and your chat, draft and bar are untouched.
- [ ] Edit `toolbar.json` in an editor while Settings is open, then change a shortcut: the "changed on disk" note shows and
      your edit survives (no file is added beside it).
- [ ] An MCP server with `${hotline:secret:…}` in `env`: its Always-allowed tools ask once after upgrading, then not again;
      replacing the secret asks again.
- [ ] **F1 edit**: in an API chat of three turns, click ✎ by the second message: its text (and files) go to the box with an
      "Editing" notice. Change it, press Enter: the second and third turns are replaced by one new turn. ✎ again, then
      **Cancel**: the box empties and nothing changes. With a half-written draft, ✎ says to send or clear it first.
- [ ] **F1 edit, special cases**: ✎ while an answer streams says to wait. Start an edit, switch the connection, send: the
      message is still replaced (not added at the end). Edit the first message: Recent chats shows the new title.
- [ ] **F1 regenerate**: **Regenerate** under the last answer asks again and replaces it; under an earlier answer it drops
      everything after it. After a failed answer only **Retry** is offered. Reopen a chat whose question had an image:
      Regenerate says the file wasn't kept.
- [ ] **F1 CLI chat**: in a Claude Code chat (default `keepInHotline` off) of two turns, edit the second message: the answer
      comes from a new CLI conversation that still knows turn one. Close the panel, reopen the chat from Recent chats: all
      kept turns show (turn one too). Do the same with Codex and agy.
- [x] **F1 history** (owner, 2026-12-09): in Recent chats type a word that's only inside a message: after a moment the chat shows with a
      snippet. Right-click a chat (or Shift+F10 / the Menu key) › **Pin**: it moves to the top with a pin; Unpin puts it back.
      The list stays open throughout.
- [ ] **F1 export**: row menu › **Export…** and **Export this chat** open a save dialog with a safe name (try a chat titled
      `nul`); the panel stays open behind it; the `.md` file has a heading per message with time and connection.
- [ ] **F1 context meter**: Settings › Window › Button rows: drag **Context used** onto the bar. Its ring fills as the chat
      grows (amber from 80 %, red from 95 %); hover shows "N of M tokens" and its shortcut; **Ctrl+Shift+U** shows the same
      in a notice. With a running LM Studio or llama.cpp connection, leave `contextWindow` unset and verify the ring shows
      the server's window. Set a different `contextWindow` in the connection file and verify the tooltip uses that value.

- [ ] **D2 support bundle**: Settings › Advanced › **Create support bundle…**, save it, **Open folder**. Open the zip:
      `report.txt` and `hotline.log` only; search both for your user name, PC name, email and an API key: none appear
      (paths read `%USERPROFILE%`). Break a connection file (e.g. `"tools": 7`): its problem line in `report.txt` reads
      `[file].json`, never the file's name. Create a bundle and close Settings before it finishes: no error.
- [ ] **D2 first run**: set `chat.defaultConnection` to `""` (backup first) and open the panel: the card lists the CLIs;
      **Use an API key…** › Anthropic adds a Claude API connection and opens it in Settings for the key (also when Settings
      was already open on another connection). Send with no
      connection chosen: the card shows instead of an error. Restore the file.
- [ ] **I local models**. Back up settings and connection files. In Settings › AI connections › **Add connection**, choose **LM Studio** and
      **llama.cpp**. Verify each fills the name and endpoint (`http://127.0.0.1:1234/v1` or `http://127.0.0.1:8080/v1`) and is
      a Local model connection. Stop each server and try both **Test connection** and sending a chat. Verify the error names
      **Developer › Start server** for LM Studio and `llama-server -m model.gguf -c 16384` for llama.cpp. Restart and retry the chat.
- [ ] **I local discovery**. Clear `chat.defaultConnection` and reopen the panel with both servers stopped, then with one and
      both running. The chooser offers only responding local servers and picking one reuses a Local connection with the same
      API base. Verify a saved bare-origin connection is distinct from a discovered `/v1` connection. Put an additional
      running server URL in `chat.localServers` along with a non-loopback URL and `http://localhost:11434/v1`. Verify the
      running server is offered and the log reports two ignored entries in one message. Close and reopen the panel during
      discovery and verify the card shows the current scan's results. Restore settings and connections.
- [ ] **D2 accessibility pass** (Narrator on, Ctrl+Win+Enter): a notice is read when it appears (a warning interrupts);
      "Answer ready" is read when an answer finishes, never the streaming text, and not when the panel is behind another app
      (the toast says it); a tool-approval bar is read; the support bundle's Saved or failed banner is read; every bar button, ✎, Regenerate, More,
      attachment ✕ and Settings › Window sound ▶ has a name. Accessibility Insights FastPass on the panel and Settings:
      no missing names. A contrast theme (Win+U › Contrast themes): panel, pickers, notices and Settings use the theme's
      colours. 200 % scaling and keyboard only (Tab, arrows, Esc, Shift+F10) reach everything in the panel and Settings.

- [x] **Quick close** (automated by `tests/input/focus.ps1`, passed 2026-12-09): click into File Explorer, press the key (the panel opens on that monitor), press it again within a second
      (it closes), then once more: it opens again, and typing after the close goes to Explorer, never to a hidden panel.
- [x] **Child processes** (automated by `tests/input/focus.ps1 -Checks child`, passed 2026-12-09): start an agy or Claude Code chat and, while it answers, open Task Manager › Details. End task on
      `Hotline.App.exe`: the CLI (`agy`, `claude`, `node`, `codex`) and anything under it are gone within a few seconds.
      Restart Hotline, chat with a CLI, an MCP tool and the model list (Settings › Test): all work as before.
- [ ] **Context meter after a model switch**: on a Claude Code chat, answer once (the ring shows Claude's window), then
      pick a model with a different window (e.g. `sonnet[1m]`) in the model picker: the ring uses
      the new model's window at once, and the tooltip shows the count as an estimate.
- [ ] **Opens under the mouse**: with `window.anchor.monitor` set to `mouse` (the new default; an existing settings.json keeps
      `active` until changed in Settings › Window › Monitor), point at the other monitor and press the key: it opens there,
      whichever app had focus. Move the mouse back while it is open: it stays.
- [x] **Narrator reads answers** (owner, 2026-12-09) (Narrator on): a finished answer is read as plain text (no asterisks or link addresses), a
      long one stops with "(continues in the chat)". Ctrl+Shift+A reads the last answer again; with no answer it says so.
      Settings › Chat › **Read answers to screen readers** off: only "Answer ready".

- [ ] **Retry, then rewind** (2026-12-09 fix): make a turn fail (stop the local server or unplug the network), press
      **Retry** once it's back, then **Regenerate** under the answer: the old question and answer are replaced, not shown twice.
      ✎ on that question edits it (no "gone" notice).
- [ ] **agy model list**: Settings › AI connections › the agy connection › refresh the model list: no console window opens.
- [ ] **Regenerate after switching**: ask with a screenshot on a connection that takes images, switch to a local text-only
      connection, Regenerate: a notice says it can't take the picture, and the old answer stays.
- [ ] **Usage meter (1.0, U)**: add **Usage limits** in Settings › Window › Button rows. Then:
  - Claude Code and Codex: after one answer the ring fills, and Ctrl+Shift+L lists 5 hours and Weekly with reset times.
  - agy: opening it shows "No reading yet", then fills within a few seconds (one `agy -p /usage`, no model turn).
  - Claude API key: per-minute Requests and Tokens appear after an answer.
  - Local model or Gemini API: the item disappears from the bar; in the ⋯ menu it is greyed out, and hovering it (or
    Narrator) gives "This connection reports no usage limits."
  - Rename the `claude` CLI path in its connection: Refresh shows "wasn't found", and the last ring stays, dimmed.
  - No console window or agy updater window opens; with the panel hidden, Task Manager shows no `claude`, `codex` or
    `agy` started by Hotline.
  - With Settings › Chat and history › **Check usage limits** off, opening runs no check, and Refresh still does.
  - Open the notice on Claude Code, then pick another connection: the notice closes, and the ring shows the new one.
  - Take **Usage limits** off the bar: Ctrl+Shift+L does nothing, and after a Codex answer `hotline.log` shows no usage
    check; put it back and the ring fills after the next answer.
- [ ] **Plugins (1.1, X)**
  - In Settings › Plugins, choose **Install samples**. Hello and Service status appear with their ID, capabilities and
    command line. Both switches are off. Install again and verify that existing sample files and switches are preserved.
    Check **Open folder** and the protocol README link.
  - Turn on Hello and cancel the command confirmation. It stays off. Turn it on again, check that the confirmation
    shows an absolute executable path and its arguments, and verify that confirming saves `hello` in `plugins.enabled`.
  - Export settings with Hello enabled. Remove the Hello folder and begin an import. Verify that the review says
    Hello stays disabled. Restore the folder before confirming and verify that the import still leaves Hello off.
  - Open **Usage limits** with Hello enabled. The Hello section shows its 50% reading below the backend limits without
    filling or recoloring the toolbar ring. Switch to a local connection and verify that Usage limits still opens with
    an empty toolbar ring. Open it twice within a minute and verify that Hello runs once.
  - Enable Service status and open Usage limits. Check the Claude, OpenAI and GitHub rows. Healthy rows have no ring.
    Reopen the notice within five minutes and verify that the sample uses its cached reading. During separate slow
    reads, dismiss the notice, switch connections and hide the panel. Verify that each action ends the read.
  - Choose **From a plugin › Hello** in the attach menu and check that a removable text attachment named **Hello**
    appears without sending. Set a custom button action to `"plugin": "hello"` and repeat. Verify that a meter-only
    plugin is absent from the attach menu and disabling Hello makes the custom button show a notice.
  - With a slow local text plugin, request an attachment and then hide the panel. Repeat and open another conversation
    from Recent chats. Verify that each action ends the process and that the result never enters the draft.
  - Temporarily replace Hello's script with one that returns invalid JSON. After the refresh interval, reopen Usage limits.
    Check for one failure line with the reason, the backend's existing readings and the last error in Settings › Plugins.

When done, leave Hotline running in the tray with the panel closed.

## Glossary

- *self-test* = `hotline://selftest`, scripted checks in the hidden off-screen panel (needs `diagnostics.testLinks`)
- *marker file* = `%USERPROFILE%\.hotline\.allow-selftest-extras`, required for the options that read other apps, start servers or run for minutes.
