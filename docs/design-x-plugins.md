# Design: plugins (1.1, item X)

**Built** — Settings › Plugins manages installed plugins and ships the Hello and Service status samples. Enabled plugins
add readings to the Usage limits notice and attach text on request from the attach menu or a custom button.

**Contents:** [What a plugin is](#what-a-plugin-is) | [What plugins do](#what-plugins-do) | [Useful for](#useful-for) |
[Not for](#not-for) | [What's expected of a plugin](#whats-expected-of-a-plugin) | [Manifest and protocol](#manifest-and-protocol) |
[In Hotline](#in-hotline) | [Demo plugin](#demo-plugin-service-status) | [Decisions](#decisions) | [Order of work](#order-of-work)

## What a plugin is

A small program outside Hotline that adds information to the panel. Hotline asks it one question, it answers with data, and
Hotline shows that data or attaches it. It never runs inside Hotline: any language works, and a broken plugin can't crash
the app. Core features stay in Hotline; plugins are for optional, outside things.

## What plugins do

A plugin offers one or more **capabilities** (`provides` in its manifest). Each is one question Hotline asks:

| Capability | Hotline asks | The plugin answers | Hotline shows |
|---|---|---|---|
| `meters` | `{"op":"meters","version":1}` | Short lines, each with an optional fraction (a ring) and reset time | A section in the `usage` item's notice, when that notice opens |
| `text` | `{"op":"text","version":1}` | A titled piece of text (up to 48 KB) | A text attachment on the message being written, which the person sees and can remove before sending |

`text` only runs when the person asks (a custom button or the attach menu). New capabilities are added the same way: a new
`op`, a new `provides` value, no change to existing plugins.

## Useful for

Things Hotline doesn't know but people check often:

- **Meters:** service status (Claude, OpenAI, GitHub outages: the demo); credits or quota on a service Hotline doesn't
  build in (OpenRouter, a cloud bill); a repository's CI result; a home server's health; a team dashboard number.
- **Text:** the current ticket or pull request; today's calendar; a server's recent log lines; notes from another app.

## Not for

- Tools the model calls: `mcp.json` (MCP servers).
- Chat backends: connections.
- Changing Hotline's buttons, windows or behaviour.
- Running in the background, polling, or showing notifications.
- Reading the chat or Hotline's answers: plugins see only the question Hotline sends.

## What's expected of a plugin

- Read one JSON line from standard input, write one UTF-8 JSON line (at most 64 KiB before the line ending) to standard
  output, and exit. Hotline ends the plugin and anything it started when the answer is in or the 15-second deadline expires.
  The deadline starts before command resolution.
- Open no windows and ask nothing interactively.
- Put no secrets in an answer: meters are shown as plain text; text is sent to the model if the person sends it.
- Answer an unknown `op` with `{"error":"unsupported"}`, any failure with `{"error":"<short reason>"}`.
- Keep its own settings and secrets in its own folder or the Credential Locker, not in Hotline's files.

## Manifest and protocol

A folder `%USERPROFILE%\.hotline\plugins\<id>\` (id: letters, digits, `-`, `_`) with `plugin.json`:

```json
{ "version": 1, "name": "Service status", "command": "powershell.exe",
  "args": ["-NoProfile", "-File", "status.ps1"], "provides": ["meters"], "refreshSeconds": 300 }
```

- **Start:** Hotline checks the plugin folder first, then PATH, for `command`. Discovery and launch require local drives
  and reject reparse points in the plugins root, its ancestors, and the executable and working directory paths.
  Commands cannot contain quotes, line breaks or NUL.
  `.cmd`/`.bat` arguments can't contain `& | < > ^ % !`. The plugin starts in its folder, in a kill-on-close job of its own,
  with only its own pipes.
- **Meters answer:** `{"meters":[{"label","fraction","detail","resetsAt"}]}`: `label` required (40 characters),
  `fraction` 0–1, `detail` 160 characters, `resetsAt` ISO 8601; at most 16.
- **Text answer:** `{"title":"…","text":"…"}`: `title` up to 60 characters (the attachment's name), `text` up to 48 KB.
- **Untrusted output:** Hotline strips control characters, escape codes and direction marks, keeping line breaks in
  `text`. Exports and handoff files write attachment names as literal Markdown text. Hotline discards standard error.
- **Trust:** a plugin runs with the person's rights, like an MCP server. Only saved ids in `plugins.enabled`
  (settings.json) run. Settings and backup import show and recheck the resolved executable path, arguments and
  capabilities before enabling. Backup import leaves missing or invalid plugins disabled. Disabling an id revokes its
  permission immediately, even if the save fails.

## In Hotline

- **Meters:** sections in the `usage` notice, read when it opens, at most once per `refreshSeconds` of elapsed time
  (at least 60). Closing the notice, switching connections or hiding the panel cancels the reads. A failing, silent or
  nonsense plugin gets one "couldn't read" line with the reason. Replacing a manifest clears its cached readings and
  errors while retaining the id's refresh interval.
- **Text:** a custom button action `"plugin": "<id>"` (toolbar.json, additive) and a "From a plugin" entry in the attach
  menu listing enabled `text` plugins. The answer becomes a text attachment named after `title`; a failure shows a notice.
  Hiding the panel or changing conversations cancels pending attachments. Revoking or replacing a plugin cancels its
  pending requests and discards their results.
- **Settings › Plugins:** the installed plugins (name, id, capabilities, command line), an on/off switch per plugin, the
  last error, **Open folder**, and a link to the protocol README.
- **Package:** `samples/plugins/` ships inside the app; Settings › Plugins offers **Install samples**, which copies them to
  the plugins folder (off).
- **Guide:** a Plugins section in all 17 languages; `docs/configuration.md` gains `plugins.enabled` and the button action.

## Demo plugin: service status

`samples/plugins/service-status/`: a PowerShell template for writing a plugin. It reads the public
Statuspage `api/v2/status.json` of the sites in its own `sites.json` (Claude, OpenAI, GitHub) and answers one meter per site
("Claude: all systems operational", or the incident's name; a fraction only when degraded). Each download is limited to
256 KiB and each detail to 160 characters. An unavailable site leaves the other readings intact. Its README walks through the
manifest, the protocol and testing by hand. Off until turned on, since it reaches the network. `samples/plugins/hello`
stays as the smallest example, with a `text` answer added so both capabilities have a sample.

## Decisions

1. 2026-12-09: the usage meter is **built in** and on by default; core features stay in Hotline.
2. 2026-12-09: the plugin system is the priority; **service status** is its demo and template (off by default).
3. 2026-12-09: plugins provide **meters and text**; text only on the person's request, shown as an attachment before send.
4. 2026-12-01: plugins are **separate programs**, one request per run; sample sources in `samples/plugins/`.

## Order of work

#93 (manifest and host, Core) → `text` capability in Core → usage meter ([design-usage-meter.md](design-usage-meter.md),
gives the notice) → plugins in the App (meter sections, text attachments, button action) → Settings › Plugins and Guide (all
languages) → service-status sample and `hello` text answer → review (process trust) → hand checks.
