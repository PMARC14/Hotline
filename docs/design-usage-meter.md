# Design: the usage meter

Status: agreed with the owner 2026-12-09, not built. Built in, not a plugin (owner, 2026-12-09): plugins can't see answers, and opening that just for this meter would add trust surface. Not in the 0.7 Store update; it ships with or after 1.0.

**Contents:** [Intent](#intent) | [Goals](#goals) | [Approaches](#approaches) | [Sources](#sources) | [In Hotline](#in-hotline) |
[Plugins](#plugins) | [Rules](#rules) | [Tests and checks](#tests-and-checks) | [Left to the builder](#left-to-the-builder)

## Intent

See how much of the current backend's plan is left (Claude's 5-hour and weekly windows, Codex's, agy's model groups, an API
key's per-minute headroom) without leaving the panel, the way Claude Code's status line shows its own. It replaces the
"usage-meter plugin" of [design-x-plugins.md](design-x-plugins.md): the numbers come from the backends' own answers, which
only Hotline sees, so the meter is built in and on by default. Plugins stay a separate feature and can add meters of their
own ([Plugins](#plugins)).

## Goals

- **Goals:** the active connection's limits after every answer, at no quota cost; exact numbers and reset times one click
  away; plugin meters beside them.
- **Non-goals:** limits of connections other than the active one; history or charts; warnings before a send.
- **Anti-goals (a failure even if it works):** any model turn spent on a reading; a process started while the panel is
  hidden; an error dialog, popup or console window because a reading failed; a blank or broken button for a backend that has
  no limits.

## Approaches

| Approach | Trade-off | Chosen |
|---|---|---|
| **A. Read what answers bring, check on demand** | Free and current after each answer; one cheap check when the reading is missing or old | **Yes** |
| B. Only what answers bring | No processes at all, but agy never shows and Claude shows nothing before the first answer | No |
| C. Refresh on a timer (like Claude Code's status line) | Always current, but starts CLIs in the background, which Hotline avoids everywhere | No |

## Sources

Every source costs no model turn. "After an answer" means read from that answer's own output, with no extra process.

| Backend | After an answer | On demand (reading missing or older than 2 minutes) |
|---|---|---|
| Claude Code | `rate_limit_event` lines in the `stream-json` output Hotline already parses | `claude -p /usage --no-session-persistence --output-format json`: the "Current session" (5-hour) and "Current week" lines |
| Codex | The newest `rate_limits` record in that turn's session log (`~/.codex/sessions/**/rollout-*-<thread id>.jsonl`; thread id from `thread.started`): `primary` 5-hour, `secondary` weekly, `used_percent`, `resets_at` (Unix seconds) | `codex app-server` `account/rateLimits/read` |
| agy | none | `agy -p /usage --output-format json` with `AGY_CLI_DISABLE_AUTO_UPDATE=true`, per model group; also after every 5th agy answer while the panel is open |
| Anthropic API | `anthropic-ratelimit-*` response headers (requests and tokens left, reset) | none |
| OpenAI-compatible API | `x-ratelimit-*` response headers, when the server sends them | none |
| Gemini API, local servers, any server without those headers | none | none |

Claude's `rate_limit_event` (checked 2026-12-09) carries `rate_limit_info.unifiedWindows.five_hour` and `seven_day`, each
with `utilization` (0–1), `resetsAt` (Unix seconds) and `status` (`allowed`, `allowed_warning`, ...), so no check is needed
after an answer.

Each reading is a list of windows: label, fraction used (0–1, optional), resets-at (optional), detail (optional). Readings are
kept per connection id in memory (not on disk); a failed check keeps the last reading and marks it out of date.

## In Hotline

- **Bar item `usage`:** a ring like the `context` item (amber from 80 %, red from 95 %) showing the fullest window of the
  active connection; tooltip with every window; click (or `Ctrl+Shift+L`) shows a notice listing each window ("Claude 5 h:
  42 %, resets 18:00"; "Weekly: 12 %, resets Mon 09:00"), the reading's age, and a Refresh link. Not on the default bar,
  like `context`; added to `ToolbarModel.BuiltIn`, the toolbar schema and `PanelShortcuts.AddedAfterFreeze`.
- **Opening the notice** runs the on-demand check when the reading is missing or older than 2 minutes, one check at a time
  per connection, ended after 15 s.
- **No limits:** for a connection with no source (local, Gemini, a server without headers) the item hides itself; in the
  overflow menu it stays, disabled, with "This connection reports no usage limits". No checks run for it.
- **Failures** (CLI missing, signed out, timeout, unreadable output): one quiet line in the notice with the reason; the ring
  keeps the last reading, dimmed. Never a dialog. Logged without arguments or output text.
- **Never while hidden:** no check starts while the panel is hidden; one in flight is cancelled when it hides.
- **Settings:** `chat.usageMeter` (`true` by default) turns all checks off; the item then shows only what answers bring.
- **Strings:** every new string in all 17 languages; a Guide section; What's new gains a sentence when it ships.

## Plugins

Plugins from #93 that provide `meters` show as their own sections in the same notice, under the backend's windows, read on
the same rules (when the notice opens, at most once per the plugin's `refreshSeconds`). A plugin that fails, hangs or answers
nonsense gets one "couldn't read" line with the reason; it never hides the backend's windows or breaks the item. With no
backend limits and no plugin meters, the item hides as above. The plugin side (app host, Settings › Plugins, the
service-status demo plugin) is in [design-x-plugins.md](design-x-plugins.md).

## Rules

Settled after the builder check (Claude's calls; the owner can overrule any):

1. **Plugin meters are display only.** They show in their own sections and never colour or fill the ring, so a third-party
   plugin can't turn it red. They are global, not per connection. The item shows when a plugin has meters even for a
   connection with no limits; the ring then stays empty.
2. **API windows get a fraction** from the `-limit` and `-remaining` headers (used = 1 − remaining / limit); without a
   `-limit` header the window shows as text only and doesn't count for the ring.
3. **Readings are keyed by connection id,** and a check runs with that connection's own executable, environment and
   config (as its chats do), so it reads the right account. Two connections never share a reading.
4. **The 5th-answer agy check obeys every rule:** the 2-minute gate, one in flight, never while hidden (dropped, not
   deferred). The counter is per connection, in memory.
5. **Past its reset time** a window shows 0 % with "reset since"; an out-of-date ring keeps its colour, dimmed.
6. **`chat.usageMeter: false`** stops every automatic check; the notice's Refresh link still runs one, since the person
   asked. A connection with nothing from answers (agy) then shows the item only after such a refresh.
7. **Codex logs:** found under `CODEX_HOME` (default `~/.codex`), only the file named by the turn's thread id, read from its
   last 256 KB with sharing allowed. A missing or locked file is skipped silently; opening the notice then uses the
   `app-server` check.
8. **Off the bar, off entirely** (owner, 2026-12-10): while the `usage` item is on no row and not in the ⋯ menu, the meter
   keeps no readings, reads no Codex log, runs no check, and its shortcut does nothing.
9. **The ring's window** (owner, 2026-12-11): `chat.usageRing` picks the fullest window (default), only the short one or only
   the weekly one; each window carries its kind (short, weekly, other). Claude Code's `/usage` lines gained parts between
   "used" and "resets" in December 2026, so the parser finds "resets …" anywhere on the line.

## Tests and checks

- **Core (TDD):** parsers for each source with captured fixtures (Claude stream event and `/usage` text, a Codex rollout
  line, agy `/usage` JSON, Anthropic and OpenAI headers); the reading store (staleness, keep-last-on-failure, per connection);
  the check scheduler (no check while hidden, one in flight, 2-minute gate, every 5th agy answer); the hide rules; plugin
  sections with a fake host (good, failing, silent, nonsense).
- **Hand checks (TESTING.md):** each backend shows its windows after an answer; agy fills on opening; a local server hides
  the item; a signed-out CLI shows the quiet line; no console window or updater popup appears; nothing runs while hidden.
- **Review:** one adversarial pass by another vendor's model (process starts and parsing untrusted output).

## Left to the builder

Ring and notice layout details, string wording, where the store and scheduler live in Core, the exact 5-hour and weekly
labels per backend, and how the agy groups are named.
