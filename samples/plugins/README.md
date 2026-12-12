# Hotline plugins

A plugin is a small program Hotline runs when it needs something from it. It never runs inside Hotline, so any language works
and a broken plugin can't crash the app. [Hello](hello/) shows both capabilities. [Service status](service-status/README.md)
shows how to fetch and display public service status.

## Install one

1. In **Settings › Plugins**, choose **Install samples** or open the plugins folder and copy your own plugin to
   `%USERPROFILE%\.hotline\plugins\<id>\` (for example `plugins\hello\`).
2. Turn it on in **Settings › Plugins** and confirm its command line. The equivalent in `settings.json` is to add the
   folder ID to `plugins.enabled`, for example `"plugins": { "enabled": ["hello"] }`.

Nothing in the plugins folder runs unless it is listed there. A plugin id is a plain folder name: letters, digits, `-` and `_`.
Installing samples leaves their switches off. Importing a settings backup that enables a plugin asks first and shows its
command line and capabilities.

## plugin.json

| Key | Meaning |
|---|---|
| `version` | `1` |
| `name` | Shown in Hotline |
| `command`, `args` | Hotline looks for the program in the plugin's folder first, then on PATH. The program and working directory must be on local drives and their paths must be free of junctions, symlinks, and other reparse points. No quotes or line breaks in the command. A `.cmd` or `.bat` program's arguments can't contain `& \| < > ^ % !`. |
| `provides` | The operations it answers. Declare `meters`, `text`, or both. |
| `refreshSeconds` | How long Hotline keeps an answer (at least 60) |

## The conversation

Hotline starts the program, writes one line of JSON to its standard input, closes it, and reads one UTF-8 JSON line back
(at most 64 KiB before the line ending). The program then exits. Hotline ends it and anything it started when the answer is
in or the 15-second deadline expires. The deadline starts before command resolution.

```
Hotline → {"op":"meters","version":1}
plugin  → {"meters":[{"label":"Claude 5 h","fraction":0.42,"detail":"resets 18:00","resetsAt":"2026-12-02T18:00:00Z"}]}

Hotline → {"op":"text","version":1}
plugin  → {"title":"Hello","text":"Hello from a Hotline plugin.\nThis is the second line."}
```

- `label` is required (up to 40 characters); `fraction` (0–1) draws a ring; `detail` (up to 160 characters) and `resetsAt`
  (ISO 8601) are optional. At most 16 meters.
- For `text`, return a single-line `title` and a `text` string. Hotline caps the cleaned title at 60 characters and the
  cleaned body at 48 KB (UTF-8). Escape line breaks as `\n` inside the JSON string to keep the answer on one wire line.
- An unknown `op` answers `{"error":"unsupported"}`; any other failure can answer `{"error":"…"}` with a short reason.
- Hotline removes control characters, terminal escape codes and direction marks. Line breaks in the `text` string are
  kept as LF. Hotline treats output as plain text, opens no links from it, and discards standard error.

## Try one by hand

```powershell
'{"op":"meters","version":1}' | powershell -NoProfile -File .\hello\hello.ps1
'{"op":"text","version":1}' | powershell -NoProfile -File .\hello\hello.ps1
```
