# Testing Hotline

How to test Hotline: the automatic checks first, then the hand checks for physical input, multiple monitors, and
visuals, grouped by feature. Logs are in `%USERPROFILE%\.hotline\logs\hotline.log`; **Settings › Advanced › Detailed
logging** adds `DEBUG` lines.

## Contents

[Automatic checks](#automatic-checks) | [Real-input checks](#real-input-checks) | [Self-tests](#self-tests) |
[Hand checks](#hand-checks): [Key and windowing](#key-focus-and-windowing) | [Toolbar](#toolbar-shortcuts-and-appearance) |
[Files](#files-upgrade-reset-and-backup) | [Chat](#chat-history-and-editing) | [Attachments](#attachments-and-ocr) |
[Local models](#local-models) | [Usage meter](#usage-meter) | [Plugins](#plugins) | [Tools](#tools-continue-in-and-app-actions) |
[Accessibility](#notices-support-and-accessibility) | [Terminal alias](#terminal-alias) | [Glossary](#glossary)

## Automatic checks

```powershell
dotnet test --project tests\Hotline.Core.Tests\Hotline.Core.Tests.csproj   # unit tests: Core logic, schemas, fixtures, localization
bash scripts/ci-local.sh --repeat 3                                       # the CI workflow's steps on this PC
powershell -File tests\smoke\smoke.ps1 -Install                           # builds, installs, and drives the real app (-WithAgy optional)
```

`smoke.ps1` launches the installed package; tests protocol links, the fast path, the hotkey, live reload, corrupt
settings, and quitting; and waits for `selftest complete: <n> checks, <m> failed`, failing on any `FAILED` line. It types
and opens windows, so run it only on a test PC, never on the owner's PC (`CLAUDE.md`). It leaves Hotline in the tray.

### Writing unit tests

- Files and namespaces mirror `src/Hotline.Core` (`Chat/`, `Settings/`, `Backends/Api/`…); shared fakes and helpers live in
  `Support/`. Name files and tests by behaviour, never by review round or PR.
- Anything process-wide (unobserved-task events, launch notes, culture) filters by origin or joins the `TimingTests`
  collection.
- Speed bounds measure CPU time with `CpuTime.Of`, not a `Stopwatch`.
- No test reaches a fixed port, including the presets 1234 and 8080: use port-0 listeners, and a fake or filtering handler
  around `LocalServers.CreateHttpClient()`.
- English resources come from the neutral resource set (`GetResourceSet` with the neutral culture), never en-US.
- Before a PR that touches tests, run each changed class alone (`Hotline.Core.Tests.exe -class <name>`, from the real bin
  folder) to catch order dependencies. When fixing a flaky test, remove the guarded production line once and confirm the
  test fails.

### Real-input checks

`tests/input/focus.ps1` sends the real Copilot key (LWin+LShift+F23) and mouse clicks to the installed Hotline, with a
File Explorer window of its own as the app you were in. It takes over the keyboard and mouse for a minute or two: run it
only with the owner's OK for that run.

```powershell
powershell -File tests\input\focus.ps1                  # click and quick checks
powershell -File tests\input\focus.ps1 -Checks child    # child-process check (spends one CLI turn)
```

| Check | Passes when |
|---|---|
| Click | The panel stays open after the key and closes on a click elsewhere |
| Quick close | In File Explorer, the key opens the panel on that monitor, a second press within a second closes it, and a third opens it; typing after the close goes to Explorer, never to a hidden panel |
| Child (`-Checks child`) | Ending `Hotline.App.exe` during a CLI turn ends the CLI (`agy`, `claude`, `node`, `codex`) and everything under it within a few seconds |

The script relaunches itself hidden (Windows gives focus back to the console that sent the input), prints one line per
check, leaves the panel closed, and exits with the number of failures. Windows counts a minimized window as visible, so
the checks test visible and not minimized.

### Self-tests

Self-tests need `"diagnostics": { "testLinks": true }` in `settings.json` and log as `selftest`. Back up `settings.json`,
open the link with `Win+R`, wait for `selftest complete`, then restore the file byte for byte. Screenshots go to
`%USERPROFILE%\.hotline\logs\selftest\`. Run one option per link.

| Link | Checks |
|---|---|
| `hotline://selftest` | Off-screen transcript rendering, OCR, the `/` list, rate-limit notice, all Settings pages, toolbar sizes and profile layouts |
| `hotline://selftest?voice` | Dictation setup without opening the microphone: `Success` or the reason |
| `hotline://selftest?selection` | Reads the foreground selection with UI Automation (logs the length only). Needs the marker file |
| `hotline://selftest?tools` | Starts the `mcp.json` servers and lists their tools. Needs the marker file |
| `hotline://selftest?memory` | 200 scripted turns off-screen; logs managed heap, working set, private bytes, and the slowest render every 25 turns, then after a new chat (baseline 2026-11-29: 523 MB at 200 turns, slowest render 55 ms). Needs the marker file |
| `hotline://selftest?memorykinds` | Memory added per answer for each Markdown kind (text, list, code, table, math, inline, SVG). Needs the marker file |

The marker file is an empty `%USERPROFILE%\.hotline\.allow-selftest-extras`
(`type nul > "%USERPROFILE%\.hotline\.allow-selftest-extras"`), so web pages can't trigger these options. Delete it when
you finish.

## Hand checks

Back up any file a check changes and restore it afterwards. When you finish, leave Hotline running in the tray with the
panel closed.

### Key, focus, and windowing

- [ ] **Copilot key:** a short press opens and closes the panel on the active monitor; a long press runs
      `activation.hold`; **Settings › General › Open Copilot key settings** opens Windows Settings.
- [ ] **Extra hotkey and startup:** `activation.fallbackHotkey` (for example `Ctrl+Alt+H`) toggles the panel; **Start with
      Windows** starts Hotline in the tray at sign-in.
- [ ] **Opens under the mouse:** with `window.anchor.monitor` `mouse`, point at the other monitor and press the key: it
      opens there, whichever app had focus. Move the mouse back while it's open: it stays.
- [ ] **Scaled widths:** at 100% and 200% scaling, test `window.width` as `640` and `40%`, and `window.chatWidth` (`700`,
      `60%`) growth and its reset on `Ctrl+N`. Check the `minWidth: 320` and `maxWidth: 800` clamps and that a manual resize
      overrides them; invalid values (`19%`, `4001`, words) are rejected.
- [ ] **Saved spot:** Alt-drag, then **Save position and size as default**. `settings.json` is untouched and `state.json`
      records `panel.width`, `panel.chatHeight` (scaled pixels), and `panel.anchor`. Reopen at 100% and 200%, test **Back to
      the default spot**, and verify that changing `window.width` overrides only the width. A height-only Alt-drag keeps the
      chat width growing; a saved width wider than `maxWidth` reopens at that width.
- [ ] **Grow mode:** `window.growMode: "full"` jumps to maximum height on the first message; `growDirection` (`auto`, `up`,
      `down`) holds.
- [ ] **Keyboard move:** `Ctrl+Shift+F10`, then **Move** or **Resize** with the arrow keys, `Enter`, and `Esc`. Reach the
      tray icon by keyboard (Tab to the tray, `Enter`).
- [ ] **Two monitors of different scaling:** the first open on each monitor has the right size (log
      `place: DPI change to …: keeping …`). Alt-drag and capture a region or window across monitors; a pinned panel keeps its
      size in scaled units.
- [ ] **Where it opens:** click the other monitor's empty desktop or taskbar and press the key: it opens there, reopens
      there after a key or `Esc` close, and focus goes back to that desktop or taskbar. Click an app: the next open follows
      the app. **Capture screen** after opening from the other monitor's desktop captures that monitor.
- [ ] **Show context:** open from monitor B's desktop, pin, click monitor A's desktop, then grip menu › **Back to the
      default spot**: it stays on B. `Esc` gives focus back to B's desktop; pressed again over an app first, `Esc` gives
      focus to that app.
- [ ] **Interrupted moves:** close the panel during a `Ctrl+Shift+F10` move or an Alt-drag (unpinned): the next open uses
      the default spot.
- [ ] **Display changes:** unplug a monitor, change scaling, or move the taskbar under an open pinned panel: it recovers on
      screen at the right width.
- [ ] **Capture window** from the Copilot key on a second monitor saves `window-HHmmss.png` of the window you were in;
      with that window minimized, it shows a notice. If not, read the `toggle:` and `deactivated:` lines in `hotline.log`.

### Toolbar, shortcuts, and appearance

- [ ] **Toolbar warnings:** with Hotline in German (`"language": "de"`), add `"bogus"` to a `toolbar.json` row. The panel
      notice and **Settings › Window › Button rows** list it in German; `hotline.log` reads
      `toolbar.json: toolbar.unknown: Unknown item "bogus" ignored` (code and English), and an exported support bundle lists
      the same line. Remove it: the notice goes away.
- [ ] **Default bar:** with no `toolbar.json` (or after **Reset the bar**), bottom-left reads Pin, Copy last answer, then the
      three captures; an existing file keeps its layout. **Reset the bar** keeps your shortcuts.
- [ ] **Button rows and fill:** drag buttons and pickers across the six groups, **Not shown**, and the `more` button's box.
      Turn **Fill available row space** (`style.fill`) on and off at narrow and wide widths at 100% and 200% scaling; check
      numeric `width` (`0.5`, `1`, `2`, `3`, `4`) and picker `span`.
- [ ] **Outline and themes:** test `outline` and `filled` on the bar and the pickers in light, dark, high contrast, and
      Windows contrast themes.
- [ ] **Custom buttons and icons:** add quick-action and text-and-send buttons with custom `.png` icons; check icon
      replacement, the missing-quick-action notice, and case-insensitive id matching.
- [ ] **Panel shortcuts:** every default works; Stop (`Esc` and remapped); conflict order (Stop, built-ins, custom); `""`
      turns one off; AltGr passes through; IME composition is ignored; `toolbar.json` stays `"version": 3`.
- [ ] **Reset all shortcuts** (**Settings › Chat and history**, after the shortcut cards): **Cancel** changes nothing;
      **Reset** puts every command back to its default, keeps the layout, unknown `shortcuts` keys, and custom buttons'
      shortcuts, and makes one `backups\<stamp>-save\` folder. With `toolbar.json` edited outside meanwhile, it saves nothing
      and shows the reload note. Each card's own button reads **Reset**.
- [ ] **Outside edit:** edit `toolbar.json` in an editor while Settings is open, then change a shortcut: the "changed on
      disk" note shows and your edit survives (no file is added beside it).
- [ ] **Default entry by place:** in a translated interface, a model or effort named like the Default label can be picked
      as itself; typing the label (or English "Default") in **Settings › AI connections** still means the default.

### Files, upgrade, reset, and backup

- [ ] **Safe edits:** add unknown keys to `settings.json`, `connections\*.json`, and `toolbar.json`; save an edit in
      Settings. Unknown keys survive, `version` stays `1` or `3`, originals go to one `backups\<stamp>-save\` folder, and no
      `.bak` or `.bad` files appear.
- [ ] **Broken and newer files:** a higher `version` on reload leaves the file untouched and shows a notice; a
      syntax-broken `settings.json` or `mcp.json` keeps the session running and shows a notice.
- [ ] **Pre-freeze upgrade:** in an isolated profile with the pre-freeze fixtures, check one `backups\<stamp>-upgrade\`
      folder, a one-time notice on the first panel open listing reset files and naming the backup folder, and no new backup
      on restart. Test the locked-file and denied-backup retry and the connection id and Locker key normalization.
- [ ] **Starter files and reset:** delete each starter file and restart (restored from defaults, `.defaults\` refreshed).
      Run **Reset settings** and **Reset everything**: one `backups\<stamp>-reset\` folder, `state.json` cleared, newer files
      kept, and connections, MCP, and Locker keys handled per mode.
- [ ] **Backup export and import:** export with plain-text MCP `env` (the notice warns without showing values); import on
      a fresh profile (the review masks `env`, lists `tools.approvals` allow rules first, and lists missing secrets;
      **Cancel** writes nothing; **Import** makes one `backups\<stamp>-import\` folder and applies live).
- [ ] **Failed saves:** make `settings.json` read-only and change the font size in Settings. Import a backup with a different
      font size, clear read-only, and change another setting: the imported font size stays. Add a connection while
      `settings.json` is read-only (its file is written), change its `model` by hand, clear read-only, and change another
      setting: the hand-edited `model` stays.
- [ ] **Reloads around an import:** cancel an import at the program confirmation, run one that is refused (a damaged
      package), and one that succeeds; after each, a hand edit to `settings.json` still applies live. After a failed save
      (read-only `settings.json`, font size changed), import a backup holding only `mcp.json` or `toolbar.json`, clear
      read-only, and change another setting: the waiting font size is saved.
- [ ] **Endpoint edit:** with a connection whose `endpoint` is `42`, type a valid URL in **Settings › AI connections ›
      Endpoint**, tab out, and select **Test** at once: it tests the new URL.

### Chat, history, and editing

- [ ] **Core chat:** stream an answer with each connection, stop it (`Esc` or Stop), retry on an error, cycle effort,
      model, and provider, open Recent chats (`🕘`, `Ctrl+↑`, `/resume`), and test Copy on code and tables and single-drag
      selection. Hold `Esc` while an answer streams: it stops and the panel stays.
- [ ] **Cut-off answer:** stop a Gemini or OpenAI-compatible stream before its finish marker (or use a filtered answer):
      the partial text stays with the "cut off" notice, there's no "answer ready" notice or notification, and **Copy last
      answer** skips it.
- [ ] **Long answers:** a long answer with a few SVG drawings shows small icons at their own size and the panel stays
      responsive; a long chat from history reopens without freezing and **Copy last answer** copies it.
- [ ] **Hidden while answering:** ask for a long answer, close the panel mid-answer, and open it again before and after the
      answer ends: the text is complete, scrolled to the end, and still streaming when the answer isn't finished.
- [ ] **Idle CLI:** set `chat.cliIdleMinutes` to `1`, ask Claude Code or agy something, and close the panel. After a minute
      its process is gone from Task Manager; the next message still knows the conversation. Restore the setting.
- [ ] **History search and pins:** in Recent chats, type a word that's only inside a message: after a moment the chat
      shows with a snippet. Right-click a chat (or `Shift+F10`, or the Menu key) › **Pin**: it moves to the top with a pin;
      **Unpin** puts it back. The list stays open throughout.
- [ ] **Export:** row menu › **Export…** and **Export this chat** open a save dialog with a safe name (try a chat titled
      `nul`); the panel stays open behind it; the `.md` file has a heading per message with time and connection.
- [ ] **Edit:** in an API chat of three turns, select ✎ by the second message: its text and files go to the box with an
      "Editing" notice. Change it and press `Enter`: the second and third turns become one new turn. ✎ again, then
      **Cancel**: the box empties and nothing changes. With a half-written draft, ✎ says to send or clear it first.
- [ ] **Edit, special cases:** ✎ while an answer streams says to wait. Start an edit, switch the connection, and send: the
      message is still replaced, not added at the end. Edit the first message: Recent chats shows the new title.
- [ ] **Unsent edit:** press ✎ on a question and change its text, then press ✎ on another question and **Regenerate** on an
      answer: each shows "This edit has unsent changes…" and keeps the edit. Press ✎ without changing anything, then ✎ on
      another question: it switches.
- [ ] **Edit with a replaced file:** edit (✎) a question with `a.pdf`, remove the chip, attach `b.pdf`, then ✎ another
      question or **Regenerate**: "unsent changes" stops it and the edit keeps `b.pdf`.
- [ ] **Regenerate:** **Regenerate** under the last answer asks again and replaces it; under an earlier answer it drops
      everything after it. After a failed answer only **Retry** is offered. Reopen a chat whose question had an image:
      **Regenerate** says the file wasn't kept.
- [ ] **Retry, then rewind:** make a turn fail (stop the local server or unplug the network), select **Retry** once it's
      back, then **Regenerate** under the answer: the old question and answer are replaced, not shown twice. ✎ on that
      question edits it (no "gone" notice).
- [ ] **Regenerate after switching:** ask with a screenshot on a connection that takes images, switch to a local text-only
      connection, and select **Regenerate**: a notice says it can't take the picture, and the old answer stays.
- [ ] **CLI chat rewind:** in a Claude Code chat (`keepInHotline` off) of two turns, edit the second message: the answer
      comes from a new CLI conversation that still knows turn one. Close the panel and reopen the chat from Recent chats: all
      kept turns show, turn one too. Repeat with Codex and agy.
- [ ] **Context meter:** in **Settings › Window › Button rows**, drag **Context used** onto the bar. Its ring fills as the
      chat grows (amber from 80%, red from 95%); hover shows "N of M tokens" and its shortcut; `Ctrl+Shift+U` shows the same
      in a notice.
- [ ] **Context meter after a model switch:** on a Claude Code chat, answer once (the ring shows Claude's window), then pick
      a model with a different window (for example `sonnet[1m]`): the ring uses the new window at once, and the tooltip
      shows the count as an estimate.
- [ ] **Self-test yields:** open the panel during `hotline://selftest` (test links on): the test stops and your chat,
      draft, and bar are untouched.

### Attachments and OCR

- [ ] **Selected text and captures:** the UI Automation chip, password-box exclusion, `clipboard` mode restore (not in
      terminals), `+` window, screen, and region captures, and drag-and-drop and `Ctrl+V` paste.
- [ ] **OCR engine:** send a screenshot with text to a text-only connection (`chat.ocr` `auto`). On a Copilot+ PC the log
      says "OCR engine: Windows AI text recognizer (ready)" and "OCR: Windows AI read …"; on other PCs "OCR engine: classic
      Windows OCR (Windows AI text recognizer: …)" and "OCR: classic Windows OCR read …". Either way the answer quotes the
      screenshot's text, and a scanned PDF's pages log the same engine.
- [ ] **Office attachments:** pick a `.docx` with paragraphs and a table, drag in an `.xlsx` with two named sheets and an
      empty cell, and paste a `.pptx` copied from Explorer with reordered slides and speaker notes. The chips show the
      original file names. Send to a text-capable connection and check paragraph, cell, sheet, and slide order,
      tab-separated cells, and omitted notes. For extracted text over 200 KiB, check the `[truncated]` line. A
      password-protected Office file, a damaged one, and a legacy `.doc` each show a warning and add no chip.
- [ ] **PDF attachments:** attach a small text PDF (a few pages with a recognizable phrase) and ask for a summary on a
      Claude API, a Gemini API, a Claude Code connection (chat-only, then `inherit`), agy (chat-only), and Codex (page
      images): each answer quotes the phrase. The chip shows the file name with a `PDF` tile. A `.txt` renamed to `.pdf`
      shows a warning and no chip; a PDF over 20 MB shows a size warning and no chip. Reopen the chat from History: the
      message names the PDF and **Regenerate** says it wasn't kept.
- [ ] **PDF pages at display scaling:** at 200% scaling with `chat.maxImagePixels` 8192, attach a large square poster-size
      PDF on a local vision model: Task Manager shows Hotline's memory rise by well under 1 GB while it prepares, and the
      answer reads the page. Attach a PDF of large scanned pages: a notice says "Sent the first N of … pages".
- [ ] **Stopping PDF preparation:** on a local text-only model with `chat.ocr` `auto`, send a 10-page scanned PDF and, while
      it's prepared, select **New chat**; type a question and send it at once: it's sent, and nothing from the old PDF
      appears. Repeat, pressing `Esc` instead: the draft and PDF chip stay. Repeat, switching connection: preparation stops
      at once with the "connection changed" warning and the draft stays.
- [ ] **Attachments across chats:** drag in a large, valid workbook with recognizable text and select **New chat** before
      its chip appears. Once extraction has had time to finish, the new tray is empty and the next message has no
      attachment. Repeat by pasting the file from Explorer, then attach the workbook in the new chat: its chip appears.
      Paste a large image, drag one in from a browser, and take a screen and a region capture, each time selecting **New
      chat** (and, separately, resuming another chat from History) before the chip appears: the new tray stays empty.

### Local models

- [ ] **Presets:** in **Settings › AI connections › Add connection**, choose **LM Studio** and **llama.cpp**. Each fills the
      name and endpoint (`http://127.0.0.1:1234/v1` or `http://127.0.0.1:8080/v1`) and is a Local model connection. Stop
      each server and try **Test connection** and a chat: the error names **Developer › Start server** for LM Studio and
      `llama-server -m model.gguf -c 16384` for llama.cpp. Restart the server and retry the chat.
- [ ] **Discovery:** clear `chat.defaultConnection` and reopen the panel with both servers stopped, then with one and both
      running. The chooser offers only responding servers, and picking one reuses a Local connection with the same API
      base; a saved bare-origin connection stays distinct from a discovered `/v1` one. Put another running server's URL in
      `chat.localServers` with a non-loopback URL and `http://localhost:11434/v1`: the running server is offered and the log
      reports two ignored entries in one message. Close and reopen the panel during discovery: the card shows the current
      scan's results.
- [ ] **Context window:** with a running LM Studio or llama.cpp connection and `contextWindow` unset, the context ring
      shows the server's window. Set a different `contextWindow` in the connection file: the tooltip uses it.
- [ ] **PDF pages:** on a Local connection with a vision model (`images` on), attach the small text PDF and ask for a
      summary: the answer quotes the phrase, the sent message shows only the PDF chip, and the log says
      "PDF pages: N page attachment(s)". On a text-only model (`images` off) with `chat.ocr` `auto`, the answer quotes the
      phrase from the OCR text. With `chat.ocr` `off`, sending refuses with "… can't read PDF files." and the draft keeps
      the chip. A 12-page PDF shows "Sent the first 10 of 12 pages of …". Edit the message (✎): the tray holds the PDF
      alone. A password-protected PDF shows "… couldn't be read." and the draft stays.

### Usage meter

Add **Usage limits** in **Settings › Window › Button rows**, then:

- [ ] Claude Code and Codex: after one answer the ring fills, and `Ctrl+Shift+L` lists 5 hours and Weekly with reset times.
- [ ] agy: opening the notice shows "No reading yet", then fills within a few seconds (one `agy -p /usage`, no model turn).
- [ ] Claude API: per-minute Requests and Tokens appear after an answer.
- [ ] Local model or Gemini API: the item leaves the bar; in the `...` menu it's dimmed, and hovering it (or Narrator)
      gives "This connection reports no usage limits."
- [ ] Rename the `claude` CLI path in its connection: **Refresh** shows "wasn't found", and the last ring stays, dimmed.
- [ ] No console window or agy updater window opens; with the panel hidden, Task Manager shows no `claude`, `codex`, or
      `agy` started by Hotline.
- [ ] With **Settings › Chat and history › Check usage limits** off, opening runs no check, and **Refresh** still does.
- [ ] Open the notice on Claude Code, then pick another connection: the notice closes, and the ring shows the new one.
- [ ] A reset within a week but not today shows the weekday and time in the tooltip (`Tue 4:30 PM`), never `Tue P`.
- [ ] Take **Usage limits** off the bar: `Ctrl+Shift+L` does nothing, and after a Codex answer `hotline.log` shows no usage
      check. Put it back: the ring fills after the next answer.

### Plugins

- [ ] In **Settings › Plugins**, select **Install samples**. Hello and Service status appear with their id, capabilities,
      and command line, both off. Install again: existing sample files and switches stay. Check **Open folder** and the
      protocol README link.
- [ ] Turn on Hello and cancel the confirmation: it stays off. Turn it on again: the confirmation shows an absolute
      executable path and its arguments, and confirming saves `hello` in `plugins.enabled`.
- [ ] Export settings with Hello on. Remove the Hello folder and begin an import: the review says Hello stays off. Restore
      the folder before confirming: the import still leaves Hello off.
- [ ] Open **Usage limits** with Hello on: the Hello section shows its 50% reading below the connection's limits without
      filling or recoloring the ring. Switch to a local connection: **Usage limits** still opens, with an empty ring. Open
      it twice within a minute: Hello runs once.
- [ ] Turn on Service status and open **Usage limits**: Claude, OpenAI, and GitHub rows appear; healthy rows have no ring.
      Reopen within five minutes: the sample's cached reading shows. During separate slow reads, close the notice, switch
      connections, and hide the panel: each ends the read.
- [ ] Choose **From a plugin › Hello** in the attach menu: a removable text attachment named **Hello** appears without
      sending. Set a custom button to `"plugin": "hello"` and repeat. A meter-only plugin isn't in the attach menu; with
      Hello off, the custom button shows a notice.
- [ ] With a slow local text plugin, request an attachment and hide the panel. Repeat, opening another chat from Recent
      chats. Each ends the process, and the result never enters the draft.
- [ ] Replace Hello's script with one that returns invalid JSON. After the refresh interval, reopen **Usage limits**: one
      failure line with the reason, the connection's readings intact, and the last error in **Settings › Plugins**.

### Tools, Continue in, and App Actions

- [ ] **MCP approvals:** with an API connection on **Use Hotline's tools**, a read-only MCP tool asks in the panel
      (**Allow once**, **Always**, **Deny**); after **Always** it runs without asking; with `"trustReadOnlyHints": true` on its
      server it runs without asking from the start, and removing the key asks again at the next call. An `ask` rule hides
      **Always**. **Revoke** in **Settings › Tools** works.
- [ ] **MCP secrets:** **Move to Credential Locker** opens its dialog and leaves `backups\<stamp>-save\mcp.json`. A server
      with `${hotline:secret:…}` in `env`: its always-allowed tools ask once after upgrading from an older build, then
      not again; replacing the secret asks again. Servers shut down on exit.
- [ ] **Continue in:** each target works (CLIs, Open WebUI, llama.cpp, LM Studio).
- [ ] **Proxy bypass:** in the panel, use a recording HTTP proxy and a fake loopback server with a dummy API key. For each
      API connection type, run the model-list **Test** and send a chat; also run the Open WebUI target's **Test** and
      **Continue this chat in**. The local server receives the requests and the proxy sees none.
- [ ] **App Actions** (needs a Copilot+ PC): **Click to Do › Summarize** with a half-written draft in the box: the draft
      stays and the action waits in a notice with its own **Send**; the draft is never sent.
- [ ] **After a child-process run:** after the `-Checks child` [real-input check](#real-input-checks), restart Hotline
      and chat with a CLI, use an MCP tool, and refresh a model list (**Settings › AI connections › Test**): all work.
- [ ] **agy model list:** **Settings › AI connections** › the agy connection › refresh the model list: no console window
      opens.
- [ ] **Prompts:** **Settings › Prompts › Delete** on a custom prompt asks "Delete the prompt …?" first; **Cancel** keeps it;
      **Delete** removes it and leaves a copy under `backups\<time>-save\prompts`. With a file named `backups` in place of
      the folder, **Delete** shows the failure notice and the prompt stays.
- [ ] **Quick actions, memory, and voice:** test `/`, creating, renaming, and deleting a custom action (with the
      locked-file notice; delete leaves a copy under `backups\<time>-save\actions`), `/remember`, the model remember-tool
      approval, and hold-to-talk voice (`Esc` cancels, `chat.voiceAutoSend`, the missing-Speech-setting prompt). Tap the
      voice button and click another app: listening stops.

### Notices, support, and accessibility

- [ ] **First run:** set `chat.defaultConnection` to `""` and open the panel: the card lists the CLIs; **Use an API key…** ›
      Anthropic adds a Claude API connection and opens it in Settings for the key (also when Settings was already open on
      another connection). Send with no connection chosen: the card shows instead of an error.
- [ ] **Notices and guards:** clear `shown.firstRun` and `shown.supportNote` in `state.json` and check the one-time notices
      and `chat.notifyShowsText` on and off. Close Settings during failing saves or open dialogs, toggle flyouts rapidly,
      and quit and relaunch (`hotline://tray`) with one tray icon.
- [ ] **Settings notices:** a failed action, a save problem, **Reset settings**, and an outside `toolbar.json` edit all show
      their notice under the page title with the same spacing; every confirmation (remove a connection, delete an action,
      approve all tools, agy read-only rules, reset, **Reset all shortcuts**, import with programs) has **Cancel** as the
      default button.
- [ ] **Support bundle:** **Settings › Advanced › Create support bundle…**, save it, **Open folder**. The zip holds only
      `report.txt` and `hotline.log`; neither contains your user name, PC name, email, or an API key (paths read
      `%USERPROFILE%`). Break a connection file (for example `"tools": 7`): its problem line reads `[file].json`, never the
      file's name. Create a bundle and close Settings before it finishes: no error.
- [ ] **Narrator reads answers:** a finished answer is read as plain text (no asterisks or link addresses); a long one
      stops with "(continues in the chat)". `Ctrl+Shift+A` reads the last answer again; with no answer it says so. With
      **Settings › Chat › Read answers to screen readers** off: only "Answer ready".
- [ ] **Accessibility pass** (Narrator on, `Ctrl+Win+Enter`): a notice is read when it appears (a warning interrupts);
      "Answer ready" is read when an answer finishes, never the streaming text, and not when the panel is behind another
      app (the notification says it); a tool-approval bar is read; the support bundle's saved or failed banner is read;
      every bar button, ✎, **Regenerate**, More, attachment ✕, remove chip, Settings row, and **Settings › Window** sound ▶
      has a name. Accessibility Insights FastPass on the panel and Settings: no missing names. A contrast theme
      (`Win+U` › Contrast themes): the panel, pickers, notices, and Settings use the theme's colors. At 200% scaling,
      keyboard only (Tab, arrows, `Esc`, `Shift+F10`) reaches everything in the panel and Settings.

### Terminal alias

- [ ] On an installed MSIX, in Git Bash, PowerShell, and cmd, with the panel closed and then open, run `hotline --help`,
      `hotline ask`, and a successful ask. No window, panel, or tray icon appears. Check the exit status (`$?` in Git
      Bash, `$LASTEXITCODE` in PowerShell, `%ERRORLEVEL%` in cmd): 0 for help or success, 2 for the missing prompt.
- [ ] Select a keyed API connection that works in the panel: the alias uses the key from the same user's Credential
      Locker. From a folder with a UTF-8 `sample.txt`, run `hotline ask --file sample.txt --json "Repeat the attached text"`:
      the relative path resolves from the shell's folder. Pipe UTF-8 text with accented and non-Latin characters into
      `hotline ask --json "Repeat the attached text"`: the text survives the input and the redirected output.
- [ ] With ConPTY off in mintty, run `hotline ask "hello"` without redirection: it starts answering without waiting for
      EOF. Repeat with `printf 'piped text' | hotline ask "Repeat the attached text"` and with
      `hotline ask "Repeat the attached text" < sample.txt`: the input arrives as `stdin.txt`.
- [ ] With a controlled mapped network drive, pass one of its files to `hotline ask --file`: exit 1 before a backend
      request or a file open on the share.
- [ ] Press `Ctrl+C` once during a slow answer, then again while a pipe producer keeps stdin open without sending data.
      Repeat with a fake backend streaming a large answer while a consumer holds stdout open without reading, and again
      with `2>&1` before the pipe. Each returns exit 3 promptly. Snapshot `%USERPROFILE%\.hotline` before and after the
      terminal checks: the CLI created or changed no files there.

## Glossary

- **Marker file:** `%USERPROFILE%\.hotline\.allow-selftest-extras`, needed for the self-test options that read other apps,
  start servers, or run for minutes.
- **Self-test:** `hotline://selftest`, scripted checks in the hidden off-screen panel (needs `diagnostics.testLinks`).
