# Design note: plugins and the usage meter (1.1, item X)

Status: design agreed 2026-12-01, not built. Owner idea 2026-11-29: plugin support, first plugin a usage meter per backend,
doubling as the example for anyone who wants to add something of their own to Hotline.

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

- **Process, not code in Hotline, one per request.** Hotline starts `command` with `ChildProcess.Start` (inside the
  kill-on-close job, its own pipes only) in the plugin's folder, writes one request line, reads one answer line and ends it
  (15 s at most). No assembly loading and no long-lived process: a broken plugin can't crash Hotline, and any language works.
  A `"mode": "persistent"` can be added later for plugins that need to keep running.
- **Protocol** (one request line, one answer line): `{"op":"meters","version":1}` →
  `{"meters":[{"label","fraction","detail","resetsAt"}]}` (16 meters, 40-character labels at most); full rules in
  [samples/plugins/README.md](../samples/plugins/README.md).
  Unknown ops answer `{"error":"unsupported"}`. Hotline caps line length and answer time (as `BoundedLineReader` and
  `CliRunner` already do) and treats every field as untrusted text (`LogText.Clean`, no links opened).
- **Trust:** a plugin runs with the user's rights, like an MCP server. Only ids listed in `plugins.enabled` (settings.json)
  run; Settings › Plugins will show the command line before enabling one. No network access is granted or blocked by Hotline.

**Built (2026-12-02):** `Core/Plugins` (`PluginManifest`, `PluginCatalog`, `PluginHost.MetersAsync`, `PluginText`), the
`plugins.enabled` setting (a backup import that turns one on asks first), and `samples/plugins/hello` with the protocol README.
Each request runs in a kill-on-close job of its own, so helpers a plugin starts end with the request. Not yet in the App: next
are the usage-meter sample and the context meter flyout section.
- **Why not MCP:** MCP tools are for the model to call. Meters are for the person; a plugin may later also offer MCP tools
  by pointing `mcp.json` at itself.

## The usage meter plugin

**The example plugin.** Its source lives in the repo as `samples/plugins/usage-meter/` with a short README that walks
through the manifest, the protocol and testing a plugin by hand, so it is the template for custom plugins. The package
includes it built, **off by default**: every refresh runs a `/usage` command on each CLI, which nobody should pay for
without asking. Sources, all without a model turn:

| Backend | Source | Notes |
|---|---|---|
| Claude Code | `claude -p /usage --no-session-persistence --output-format json` | parse "Current session" (5-hour) and "Current week" |
| Codex | `codex app-server` `account/rateLimits/read`; fallback newest `rate_limits` in session logs | primary = 5-hour, secondary = weekly |
| agy | `agy -p /usage --output-format json` with `AGY_CLI_DISABLE_AUTO_UPDATE=1` | per model group |
| Anthropic / OpenAI APIs | the `*-ratelimit-*` response headers of the last request | Hotline passes them in a `{"op":"observed"}` line; no extra request |
| Gemini API, local | none | shows nothing |

It fetches only when asked (the flyout opens), at most once per `refreshSeconds` (at least 60) per backend; never in the
background and never while the panel is hidden.

## In Hotline

- **Flyout first:** the context meter's flyout (click, or its shortcut) gains a section per enabled meter plugin, e.g.
  "Claude: 42 % of 5 h, resets 18:00", with a Refresh button. Nothing shows while no plugin is enabled.
- **Bar item later:** `usage` is reserved in the `toolbar.v3` schema now, so a later bar item (a ring per backend) needs no
  format change.
- **Settings › Plugins:** list, enable, show command line, last error, Open folder. A Guide section in all languages.
- **Core:** `Plugins/PluginManifest` (lenient reader, versioned like other files), `Plugins/PluginHost` (start, hello,
  poll, restart with backoff, stop on hide), `Plugins/MeterReading`. All testable with a fake line process.

## Decisions (owner, 2026-12-01)

1. The usage meter is **off by default**: refreshing means calling `/usage` on the CLIs.
2. **Flyout first**, bar item later.
3. It is a **separate program and the example plugin**: source in `samples/plugins/`, the template for custom plugins.

## Order of work

Manifest and host (Core, TDD) → usage-meter sample (Claude, Codex, agy) with its README → context meter flyout section →
Settings › Plugins and Guide (all languages) → API headers → review (Opus: process trust) → hand checks → later, the bar
item.
