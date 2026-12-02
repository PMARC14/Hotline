# Hotline plugins

A plugin is a small program Hotline runs when it needs something from it. It never runs inside Hotline, so any language works
and a broken plugin can't crash the app. `hello/` is the smallest one; `usage-meter/` (to come) is the real example.

## Install one

1. Copy its folder to `%USERPROFILE%\.hotline\plugins\<id>\` (for example `plugins\hello\`).
2. Add the folder name to `plugins.enabled` in `settings.json`: `"plugins": { "enabled": ["hello"] }`.

Nothing in the plugins folder runs unless it is listed there. A plugin id is a plain folder name: letters, digits, `-` and `_`.
Importing a settings backup that turns a plugin on asks first and shows its command line.

## plugin.json

| Key | Meaning |
|---|---|
| `version` | `1` |
| `name` | Shown in Hotline |
| `command`, `args` | The program and its arguments, run in the plugin's folder. Found in that folder first, then on PATH; never on a network share. No quotes or line breaks; a `.cmd` or `.bat` program's arguments can't contain `& \| < > ^ % !`. |
| `provides` | What it answers: `["meters"]` |
| `refreshSeconds` | How long Hotline keeps an answer (at least 60) |

## The conversation

Hotline starts the program, writes one line of JSON to its standard input, closes it, and reads one line of JSON back. The
program then exits. Hotline ends it (and anything it started) when the answer is in or after 15 seconds.

```
Hotline → {"op":"meters","version":1}
plugin  → {"meters":[{"label":"Claude 5 h","fraction":0.42,"detail":"resets 18:00","resetsAt":"2026-12-02T18:00:00Z"}]}
```

- `label` is required (up to 40 characters); `fraction` (0–1) draws a ring; `detail` (up to 160 characters) and `resetsAt`
  (ISO 8601) are optional. At most 16 meters.
- An unknown `op` answers `{"error":"unsupported"}`; any other failure can answer `{"error":"…"}` with a short reason.
- Everything you write is shown as plain text on one line (control characters, escape codes and direction marks removed),
  never opened as a link. Standard error is read and thrown away.

## Try one by hand

```powershell
'{"op":"meters","version":1}' | powershell -NoProfile -File .\hello\hello.ps1
```
