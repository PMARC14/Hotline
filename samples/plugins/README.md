# Hotline plugins

A plugin is a small program Hotline runs when it needs something from it. It never runs inside Hotline, so any language works
and a broken plugin can't crash the app. `hello/` is the smallest one; `usage-meter/` (to come) is the real example.

## Install one

1. Copy its folder to `%USERPROFILE%\.hotline\plugins\<id>\` (for example `plugins\hello\`).
2. Add the folder name to `plugins.enabled` in `settings.json`: `"plugins": { "enabled": ["hello"] }`.

Nothing in the plugins folder runs unless it is listed there.

## plugin.json

| Key | Meaning |
|---|---|
| `version` | `1` |
| `name` | Shown in Hotline |
| `command`, `args` | The program and its arguments, run in the plugin's folder. A program file in that folder can be named without a path. |
| `provides` | What it answers: `["meters"]` |
| `refreshSeconds` | How long Hotline keeps an answer (at least 60) |

## The conversation

Hotline starts the program, writes one line of JSON to its standard input, closes it, and reads one line of JSON back. The
program then exits (Hotline ends it after 15 seconds otherwise).

```
Hotline → {"op":"meters","version":1}
plugin  → {"meters":[{"label":"Claude 5 h","fraction":0.42,"detail":"resets 18:00","resetsAt":"2026-12-02T18:00:00Z"}]}
```

- `label` is required (up to 40 characters); `fraction` (0–1) draws a ring; `detail` (up to 160 characters) and `resetsAt`
  (ISO 8601) are optional. At most 16 meters.
- An unknown `op` answers `{"error":"unsupported"}`; any other failure can answer `{"error":"…"}` with a short reason.
- Everything you write is shown as plain text, never opened as a link.

## Try one by hand

```powershell
'{"op":"meters","version":1}' | powershell -NoProfile -File .\hello\hello.ps1
```
