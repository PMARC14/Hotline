# Design note: plugins and the usage meter (1.1, item X)

Status: draft 2026-11-30, not built. Owner idea 2026-11-29: plugin support, first plugin a usage meter per backend.

## Goal

See how much of each AI plan or key is left without leaving the panel: Claude's 5-hour and weekly windows, Codex's, agy's
model groups, and an API key's rate-limit headroom. Build it as the first **plugin**, so others (a weather line, a
company status) can follow without changes to Hotline.

## What a plugin is

A folder under `%USERPROFILE%\.hotline\plugins\<id>\` with `plugin.json`:

```json
{
  "version": 1,
  "name": "Usage meter",
  "command": "usage-meter.exe",
  "args": [],
  "provides": ["meters"],
  "refreshSeconds": 120
}
```

- **Process, not code in Hotline.** Hotline starts `command` with `ChildProcess.Start` (inside the kill-on-close job, its
  own pipes only) and speaks newline-delimited JSON over stdio, the way it already drives CLIs. No assembly loading: a broken
  plugin can't crash Hotline, and any language works.
- **Protocol** (one request per line, one answer per line): `{"op":"hello","version":1}` →
  `{"name":…,"provides":[…]}`; `{"op":"meters"}` → `{"meters":[{"id","label","fraction","detail","resetsAt","level"}]}`.
  Unknown ops answer `{"error":"unsupported"}`. Hotline caps line length and answer time (as `BoundedLineReader` and
  `CliRunner` already do) and treats every field as untrusted text (`LogText.Clean`, no links opened).
- **Trust:** a plugin runs with the user's rights, like an MCP server. It is off until enabled in Settings › Plugins, which
  shows the command line first (as MCP servers do). No network access is granted or blocked by Hotline.
- **Why not MCP:** MCP tools are for the model to call. Meters are for the person; a plugin may later also offer MCP tools
  by pointing `mcp.json` at itself.

## The usage meter plugin

Ships in the Hotline package as `plugins/usage-meter` (enabled by default only if the owner decides so). Sources, all
zero-cost (no model turn):

| Backend | Source | Notes |
|---|---|---|
| Claude Code | `claude -p /usage --no-session-persistence --output-format json` | parse "Current session" (5-hour) and "Current week" |
| Codex | `codex app-server` `account/rateLimits/read`; fallback newest `rate_limits` in session logs | primary = 5-hour, secondary = weekly |
| agy | `agy -p /usage --output-format json` with `AGY_CLI_DISABLE_AUTO_UPDATE=1` | per model group |
| Anthropic / OpenAI APIs | the `*-ratelimit-*` response headers of the last request | Hotline passes them in a `{"op":"observed"}` line; no extra request |
| Gemini API, local | none | shows nothing |

Results are cached (`refreshSeconds`, at least 60) and never fetched while the panel is hidden.

## In Hotline

- **Bar item `usage`** (reserved id in `toolbar.v3` schema): a small ring per backend, like the context meter; hover shows
  "Claude: 42 % of 5 h, resets 18:00"; click opens a flyout with every meter. Hidden when no plugin provides meters.
- **Settings › Plugins:** list, enable, show command line, last error, Open folder. A Guide section in all languages.
- **Core:** `Plugins/PluginManifest` (lenient reader, versioned like other files), `Plugins/PluginHost` (start, hello,
  poll, restart with backoff, stop on hide), `Plugins/MeterReading`. All testable with a fake line process.

## Open questions for the owner

1. Ship the usage meter enabled by default, or off until turned on?
2. Bar item or only a flyout from the context meter?
3. Is a separate executable acceptable, or should the first plugin be built into Hotline behind the same interface?

## Order of work

Manifest and host (Core, TDD) → usage-meter plugin (Claude, Codex, agy) → bar item and flyout → Settings › Plugins and Guide
→ API headers → review (Opus: process trust) → hand checks.
