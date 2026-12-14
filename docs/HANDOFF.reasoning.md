# Hotline handoff: reasoning

Why the current design is the way it is. Read only to answer a "why" question; [HANDOFF.md](HANDOFF.md) and
[configuration.md](configuration.md) state the rules.

## R7 (2026-12-13): PDFs go whole; page images only where a PDF can't be read

- **Decision:** send the PDF itself wherever the backend reads PDFs (the Claude, Gemini, and OpenAI-compatible APIs'
  document input; an inline document block for Claude Code; a saved file for agy). Codex and local servers get the first
  10 pages as images, or their OCR text for a text-only model.
- **Measurements:** in a live test Codex answered "can't access the PDF with the available file tools", so it gets page
  images. Claude Code and agy read PDFs in live tests on 2026-12-13. `Windows.Data.Pdf` renders at DIPs times the display
  scale (a 1,212-pixel-wide request gave 2,182 pixels at 180%), so `PdfPageRenderer` measures the scale with a 64 × 64
  test render and divides it out. The 16 MP page cap, 20 MB per-message page budget, and 40 MB retained budget bound the
  memory page images take.
- **Known gaps (accepted):** CLI follow-up turns can't reopen an earlier turn's PDF; OpenAI-compatible connections always
  advertise PDFs, so a provider that needs file uploads returns its own error.

## R6 (2026-12-12): `hotline ask` is a separate console executable

- **Decision:** ship `Hotline.Cli.exe` in the same MSIX with an app execution alias (`hotline.exe`, console subsystem).
  It runs the turn in its own process from a settings snapshot, with the Core backends and the same Credential Locker
  keys.
- **Rejected:** a console mode inside `Hotline.exe` (a `WinExe`: it would have to detect command mode before the
  single-instance redirect and `Application.Start`, and redirected activations exit 0 and hand control to the GUI); a
  named pipe to the running GUI (needs peer authentication, stream and cancel framing, and a running app).
- **Scope:** API and local connections only, always chat-only. No history and no `--save`; no image files; English-only CLI messages. Supporting
  a CLI connection in chat-only mode, `--save`, and images are open owner decisions.

## R5 (2026-12-10, 2026-12-11): usage meter refinements

- **Off the bar, off entirely** (owner, 2026-12-10): with the `usage` item on no row, the meter reads and runs nothing.
  People who don't want it pay nothing for it.
- **Ring window** (owner, 2026-12-11): `chat.usageRing` picks the fullest window by default, or only the short or weekly
  one; each window carries its kind.
- **Parsing:** Claude Code's `/usage` lines gained parts between "used" and "resets" in December 2026, so the parser
  finds "resets …" anywhere on the line.

## R4 (2026-12-09): the usage meter is built in

- **Decision:** a built-in `usage` bar item, on by default in settings but off the default bar. It reads limits from each
  answer (free) and runs one cheap check, never a model turn, when the notice opens and the reading is missing or over
  2 minutes old.
- **Rejected:**
  - A usage-meter plugin: plugins can't see answers, and opening answers to plugins just for this would add trust surface.
  - Only what answers bring: agy would never show, and Claude Code would show nothing before the first answer.
  - A refresh timer like Claude Code's status line: starts CLIs in the background, which Hotline avoids everywhere.
- **Rules settled with it:** plugin meters are display only and never color the ring, so a third-party plugin can't turn
  it red. API windows get a fraction only from `-limit` and `-remaining` headers. Readings are keyed by connection id and
  checks use that connection's own executable and settings, so each reads the right account. The every-fifth-agy-answer
  check obeys the 2-minute gate, one in flight, and never while hidden. Codex logs are read only from the turn's own file,
  its last 256 KB, sharing allowed.
- **Anti-goals:** a model turn spent on a reading; a process started while the panel is hidden; a dialog, popup, or
  console window because a reading failed; a broken button for a backend with no limits.

## R3 (2026-12-01, 2026-12-09): plugins are separate programs with two capabilities

- **Decision:** a plugin is an outside program that answers one JSON request per run (`meters` or `text`). Any language
  works and a broken plugin can't crash Hotline. New capabilities add a new `op` without changing existing plugins.
- **Text only on request** and shown as an attachment the person can remove before sending, so nothing reaches the model
  unseen.
- **Not for:** model tools (that's MCP), chat backends (connections), changing Hotline's UI, background polling or
  notifications, or reading the chat.
- **Demo:** Service status (public Statuspage APIs) is the template; it is off by default because it reaches the network.
  Hello stays as the smallest sample with both capabilities.

## R2 (2026-12-12): local models through presets and loopback probing

- **Decision:** LM Studio and llama.cpp presets, plus a first-run probe of loopback addresses only, with a short deadline.
  Loopback probing is cheap and never touches the network, so it runs on every first-run card rather than behind a button.
  `contextWindow` comes from the server's own metadata when unset.
- **Rejected:** Ollama (owner preference; port 11434 is skipped).

## R1 (2026-11-30): the toolbar writer stays hand-formatted text

- **Decision:** `ToolbarModel.Writing` writes `toolbar.json` as hand-formatted text, one row per line, for people who edit
  the file.
- **Rejected:** a `JsonObject` writer, which would lose that layout.
