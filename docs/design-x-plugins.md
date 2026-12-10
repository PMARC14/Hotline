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

## The demo plugin: service status

**Changed 2026-12-09 (owner):** the usage meter is built into Hotline ([design-usage-meter.md](design-usage-meter.md)),
because its numbers come from answers that plugins don't see. The plugin system stays the priority; its demo and template
is **service status**: `samples/plugins/service-status/` (PowerShell, about 40 lines, README that walks through manifest,
protocol and testing by hand). It reads the public Statuspage `api/v2/status.json` of Claude, OpenAI and GitHub (list in
its own `sites.json`) and answers one meter per site ("Claude: all systems operational", or the incident's name); no
fraction unless degraded. Shipped in the package, **off** until turned on in Settings › Plugins, since it reaches the
network.

## In Hotline

- **Meters in the usage notice:** each enabled meter plugin gets a section in the `usage` item's notice
  ([design-usage-meter.md](design-usage-meter.md) › Plugins). Nothing shows while no plugin is enabled.
- **Bar item later:** `usage` is reserved in the `toolbar.v3` schema now, so a later bar item (a ring per backend) needs no
  format change.
- **Settings › Plugins:** list, enable, show command line, last error, Open folder. A Guide section in all languages.
- **Core:** `Plugins/PluginManifest` (lenient reader, versioned like other files), `Plugins/PluginHost` (start, hello,
  poll, restart with backoff, stop on hide), `Plugins/MeterReading`. All testable with a fake line process.

## Decisions (owner)

1. 2026-12-09: the usage meter is **built in** and on by default, not a plugin; core features stay in Hotline. Plugins are
   for optional, outside things.
2. 2026-12-09: the plugin system is the priority; **service status** is the demo and template (off by default).
3. 2026-12-01: plugins are **separate programs**; source of samples in `samples/plugins/`.

## Order of work

#93 (manifest and host, Core) → plugins in the App (host wiring, meter sections in the usage notice) → Settings › Plugins
and Guide (all languages) → service-status sample with its README → review (process trust) → hand checks. The usage meter
([design-usage-meter.md](design-usage-meter.md)) is built alongside and provides the notice the sections go into.
