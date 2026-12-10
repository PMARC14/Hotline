# Usage meter (U) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A built-in `usage` bar item that shows the active connection's plan limits (5-hour, weekly, per-minute), read from each answer at no cost and checked on demand when missing or old.

**Architecture:** Core gets a `Hotline.Core.Usage` namespace: a reading model, per-source parsers, on-demand probes, and a `UsageMeter` that owns the per-connection store and the check rules. Backends report limits through a new `ChatDelta.Limits` field, the same way they report `Usage` today; `ChatController` hands them to the meter. The App adds `UsageMeterView`, a copy of the `ContextMeterView` pattern.

**Tech Stack:** C# / .NET 10, WinUI 3, xUnit (`tests/Hotline.Core.Tests`), resx localization (17 languages).

**Spec:** `docs/design-usage-meter.md` (approved 2026-12-09). Read it with this plan. Plugin sections in the notice are **out of scope** here: they land with the plugins work after #93 (`docs/design-x-plugins.md` › Order of work).

## Global Constraints

- Every reading costs no model turn; a check never runs while the panel is hidden; an in-flight check is cancelled on hide.
- On-demand gate: a reading older than **2 minutes** (or missing). One check in flight per connection; each ended after **15 s**.
- agy: also checked after every **5th** agy answer while the panel is open (obeys the gate, one-in-flight and hidden rules; dropped if hidden).
- agy is always started with `AGY_CLI_DISABLE_AUTO_UPDATE=true` (`AgyProtocol.Environment(p)` plus that variable).
- Ring colours: amber from **80 %**, red from **95 %** (same brushes as `ContextMeterView`). The ring shows the fullest window.
- A window past its reset time shows **0 %** with "reset since"; an out-of-date ring keeps its colour, dimmed.
- Setting `chat.usageMeter`, default `true`: `false` stops every automatic check; the notice's Refresh still runs one.
- Bar item id `usage`; shortcut `Ctrl+Shift+L`; not on the default bar; added to `PanelShortcuts.AddedAfterFreeze`.
- Codex logs: under `CODEX_HOME` (default `~/.codex`) `sessions/**/rollout-*-<threadId>.jsonl`, read the last **256 KB** with `FileShare.ReadWrite | Delete`; missing or locked → skipped silently.
- API fraction = 1 − remaining / limit; no `-limit` header → text only, not counted for the ring.
- Readings are keyed by connection id, in memory only; a failed check keeps the last reading, marked out of date.
- Logs: never a check's arguments or output text (as `AgyBackend` already does).
- Every new string in all 17 languages; no personal details in fixtures (scrub ids, emails, paths).

## Review Focus

1. **Connection switched while a check runs:** the result is stored under the connection that started it and never shown for the new one. Test in Task 6.
2. **CLI missing, signed out, or printing an error instead of usage:** a quiet "couldn't read" reason, last reading kept, no exception escapes. Tests in Tasks 5 and 6.
3. **Garbage or huge probe output / rollout line:** bounded read, parser returns null, nothing thrown. Tests in Tasks 2, 3, 5.
4. **Panel hidden mid-check:** the check's token is cancelled and its process ended; nothing is stored. Test in Task 6.
5. **Reset time already passed / clock skew:** window shows 0 % "reset since"; a `resetsAt` in seconds vs milliseconds is told apart (Claude and Codex use Unix seconds; agy ISO 8601). Tests in Tasks 1 and 2.

---

### Task 1: Reading model and store

**Files:**
- Create: `src/Hotline.Core/Usage/UsageReading.cs`, `src/Hotline.Core/Usage/UsageStore.cs`
- Test: `tests/Hotline.Core.Tests/UsageStoreTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record UsageWindow(string Label, double? Fraction, DateTimeOffset? ResetsAt, string? Detail = null)` with `UsageWindow At(DateTimeOffset now)` (returns Fraction 0 and `ResetSince = true` when `ResetsAt <= now`) and `bool ResetSince { get; init; }`.
  - `public sealed record UsageReading(IReadOnlyList<UsageWindow> Windows, DateTimeOffset TakenAt)` with `double? Fullest(DateTimeOffset now)` (max fraction of `At(now)` windows, null if none has one).
  - `public sealed class UsageStore(Func<DateTimeOffset> now)`: `void Put(string connectionId, UsageReading r)`, `void Failed(string connectionId, string reason)`, `UsageState? Get(string connectionId)`, `bool IsStale(string connectionId)` (missing or `TakenAt` older than `UsageStore.MaxAge = TimeSpan.FromMinutes(2)`).
  - `public sealed record UsageState(UsageReading? Reading, string? LastError, bool OutOfDate)`.

- [ ] **Step 1: Write the failing tests** — `Put_then_Get_returns_the_reading`; `Ids_are_case_insensitive`; `Failed_keeps_the_last_reading_and_marks_it_out_of_date` (`OutOfDate == true`, `LastError == "signed out"`, reading unchanged); `Put_after_failure_clears_the_error`; `IsStale_is_true_when_missing_and_after_two_minutes` (fake clock: 1:59 → false, 2:01 → true); `Window_past_its_reset_shows_zero_and_reset_since`; `Fullest_ignores_windows_without_a_fraction`.
- [ ] **Step 2:** `dotnet test --project tests/Hotline.Core.Tests/Hotline.Core.Tests.csproj --filter UsageStoreTests` → FAIL (types missing).
- [ ] **Step 3:** Implement the records and store (a `Dictionary` under a `Lock`, `StringComparer.OrdinalIgnoreCase`).
- [ ] **Step 4:** Same command → PASS.
- [ ] **Step 5:** Commit `Usage meter: reading model and per-connection store`.

### Task 2: Limits from Claude Code answers

**Files:**
- Modify: `src/Hotline.Core/Chat/ChatModels.cs` (`ChatDelta`), `src/Hotline.Core/Backends/ClaudeCode/ClaudeTurnParser.cs`
- Create: `src/Hotline.Core/Usage/ClaudeLimits.cs`
- Test: `tests/Hotline.Core.Tests/UsageClaudeTests.cs`

**Interfaces:**
- Consumes: `UsageWindow`, `UsageReading` (Task 1).
- Produces: `ChatDelta` gains `UsageReading? Limits = null` (last parameter; no text; the last one in a turn counts). `ClaudeLimits.FromEvent(JsonElement rateLimitInfo, DateTimeOffset now) : UsageReading?`. `ClaudeTurnParser.Feed` yields `new ChatDelta("", Limits: …)` for a `rate_limit_event` line.

- [ ] **Step 1: Failing tests** with the captured line (scrub `uuid`/`session_id`):
  `{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning","resetsAt":1796879400,"rateLimitType":"five_hour","utilization":0.98,"unifiedWindows":{"five_hour":{"utilization":0.98,"resetsAt":1796879400,"status":"allowed_warning"},"seven_day":{"utilization":0.36,"resetsAt":1797440400,"status":"allowed"}}}}`
  - `Rate_limit_event_gives_five_hour_and_weekly` → 2 windows, fractions 0.98 and 0.36, `ResetsAt == DateTimeOffset.FromUnixTimeSeconds(1796879400)`; labels from `Strings.Usage_FiveHour` / `Strings.Usage_Weekly`.
  - `Event_without_unifiedWindows_uses_the_top_level_window` (rateLimitType `five_hour`, utilization).
  - `Event_with_only_a_status_gives_no_reading` → no `Limits` delta.
  - `Malformed_event_is_ignored` (utilization a string, `unifiedWindows` an array) → no delta, no throw.
  - `Utilization_above_1_is_clamped_to_1`.
- [ ] **Step 2:** `--filter UsageClaudeTests` → FAIL.
- [ ] **Step 3:** Add `Limits` to `ChatDelta`; add the `case "rate_limit_event"` to `ClaudeTurnParser.Feed`; add the two strings to `Strings.resx` (English only here; Task 8 translates).
- [ ] **Step 4:** `--filter UsageClaudeTests` → PASS; full `dotnet test` → PASS (no existing parser test changes).
- [ ] **Step 5:** Commit `Usage meter: Claude Code rate_limit_event`.

### Task 3: Limits from Codex session logs

**Files:**
- Create: `src/Hotline.Core/Usage/CodexLimits.cs`
- Modify: `src/Hotline.Core/Backends/Codex/CodexBackend.cs` (after the turn completes, before the final `Session` delta)
- Test: `tests/Hotline.Core.Tests/UsageCodexTests.cs` (derive from `TempDirTest`)

**Interfaces:**
- Produces: `CodexLimits.FromRateLimits(JsonElement rateLimits) : UsageReading?` (`primary` → 5-hour, `secondary` → weekly; `used_percent` / 100; `resets_at` Unix seconds). `CodexLimits.ReadRollout(string codexHome, string threadId, DateTimeOffset now) : UsageReading?` (newest line containing `"rate_limits"`). `CodexLimits.Home(IReadOnlyDictionary<string,string?> env, string homeDirectory) : string` (`CODEX_HOME` or `~/.codex`).

- [ ] **Step 1: Failing tests** with the captured shape `{"rate_limits":{"limit_id":"codex","primary":{"used_percent":0.0,"window_minutes":300,"resets_at":1796789554},"secondary":{"used_percent":55.0,"window_minutes":10080,"resets_at":1796936875},"plan_type":"plus"}}` wrapped as a rollout `event_msg` line:
  - `Rollout_newest_rate_limits_line_wins` (two lines, second has 60 %) → secondary 0.60.
  - `Finds_the_file_by_thread_id_in_dated_folders` (`sessions/2026/12/10/rollout-2026-12-10T01-00-00-<id>.jsonl`).
  - `Missing_folder_or_file_gives_null`; `Locked_file_gives_null` (open with `FileShare.None` in the test).
  - `Reads_only_the_last_256_KB` (300 KB of padding before the line → found; a line only in the first 40 KB → null).
  - `Thread_id_with_path_characters_is_refused` (`..\x`, `a/b`) → null without touching the disk (use `CliSession.IsValidId`).
  - `Home_uses_CODEX_HOME_when_set`.
- [ ] **Step 2:** `--filter UsageCodexTests` → FAIL.
- [ ] **Step 3:** Implement; in `CodexBackend.StreamAsync` after a completed turn with a thread id, `yield return new ChatDelta("", Limits: reading)` when non-null. Search with `Directory.EnumerateFiles(…, $"rollout-*-{threadId}.jsonl", SearchOption.AllDirectories)` limited to the `sessions` folder.
- [ ] **Step 4:** PASS; full `dotnet test` PASS.
- [ ] **Step 5:** Commit `Usage meter: Codex limits from the turn's session log`.

### Task 4: Limits from API response headers

**Files:**
- Create: `src/Hotline.Core/Usage/HeaderLimits.cs`
- Modify: `src/Hotline.Core/Backends/Api/OpenAiBackend.cs`, `src/Hotline.Core/Backends/Api/AnthropicBackend.cs`
- Test: `tests/Hotline.Core.Tests/UsageHeaderTests.cs`

**Load the `claude-api` skill before touching `AnthropicBackend`** (official C# SDK; get the response headers through the SDK's raw-response access, not a second request).

**Interfaces:**
- Produces: `HeaderLimits.Anthropic(HttpResponseHeaders h, DateTimeOffset now) : UsageReading?` (`anthropic-ratelimit-requests-{limit,remaining,reset}`, `anthropic-ratelimit-tokens-{limit,remaining,reset}`; reset is RFC 3339). `HeaderLimits.OpenAi(HttpResponseHeaders h, DateTimeOffset now) : UsageReading?` (`x-ratelimit-{limit,remaining,reset}-{requests,tokens}`; reset is a duration like `6m0s`, `1.5s`, `20ms`).

- [ ] **Step 1: Failing tests:** `Anthropic_headers_give_requests_and_tokens_windows` (limit 50, remaining 40 → 0.2); `OpenAi_headers_give_windows_with_duration_resets` (`6m0s` → now + 6 min); `Missing_limit_header_gives_text_only_window` (Fraction null, Detail "40 left"); `No_rate_limit_headers_gives_null`; `Nonnumeric_or_negative_values_are_ignored`; `Remaining_above_limit_is_clamped`.
- [ ] **Step 2:** `--filter UsageHeaderTests` → FAIL.
- [ ] **Step 3:** Implement the parsers; in both backends yield one `ChatDelta("", Limits: …)` per turn from the first successful response's headers (OpenAI: `SendStep.Response.Headers`; Anthropic: via the SDK). Gemini and Local: no change.
- [ ] **Step 4:** PASS; full `dotnet test` PASS.
- [ ] **Step 5:** Commit `Usage meter: API rate-limit headers`.

### Task 5: On-demand probes (Claude, Codex, agy)

**Files:**
- Create: `src/Hotline.Core/Usage/UsageProbes.cs` (interface, factory, three probes), `src/Hotline.Core/Usage/UsageText.cs` (the `/usage` parsers)
- Test: `tests/Hotline.Core.Tests/UsageProbeTests.cs`, fixtures in `tests/Hotline.Core.Tests/Fixtures/usage/` (`claude-usage.json`, `agy-usage.json`, `codex-ratelimits.jsonl`), captured from the real CLIs once (free, no model turn) and scrubbed.

**Interfaces:**
- Consumes: `ILineProcessFactory` (`Start(exe, args, cwd, env)`), `BackendDeps`, the locators used in `BackendFactory.Create`, `AgyProtocol.Environment(p)`.
- Produces:
  - `public interface IUsageProbe { Task<UsageReading> ReadAsync(CancellationToken ct); }` — throws `UsageProbeException(string reason)` on any failure (missing CLI, signed out, timeout, unparseable).
  - `public static class UsageProbes { public static IUsageProbe? Create(ConnectionProfile p, BackendDeps deps); }` — non-null only for `ClaudeCode`, `Codex`, `Antigravity`.
  - `UsageText.Claude(string resultText, DateTimeOffset now) : UsageReading?` — lines `Current session: N% used · resets …` (5-hour) and `Current week (all models): N% used · resets …` (weekly); the reset text kept as `Detail` when it can't be parsed to a time.
  - `UsageText.Agy(string json, DateTimeOffset now) : UsageReading?` — `command.data.groups[]` with `fiveHour`/`weekly` `{usedPercent, resetsAt}`, else the tab-separated `response` lines `<group>\t<Five Hour|Weekly> Limit Remaining\t<N>%\t<ISO time>` (fraction = 1 − N/100). Labels `"<group> 5 h"`, `"<group> weekly"`.
  - `UsageText.CodexLive(JsonElement result) : UsageReading?` — `account/rateLimits/read` reply (camelCase `primary`/`secondary`, `usedPercent`, `resetsAt`).
- Commands (cwd `Path.GetTempPath()`, stdin closed, read to end bounded at 64 KB, 15 s):
  - Claude: `claude -p /usage --no-session-persistence --output-format json` → `result` field into `UsageText.Claude`.
  - agy: `agy -p /usage --output-format json`, env `AgyProtocol.Environment(p)` + `AGY_CLI_DISABLE_AUTO_UPDATE=true`.
  - Codex: `codex app-server`, then `{"method":"initialize",…}` as `CodexModels` does, then `{"method":"account/rateLimits/read","id":2}`; read until the reply with id 2.

- [ ] **Step 1: Failing tests** (fake `ILineProcessFactory` returning scripted lines): `Claude_usage_text_gives_two_windows`; `Agy_groups_json_gives_windows_per_group`; `Agy_tab_lines_give_remaining_as_used`; `Codex_live_reply_gives_windows`; `Probe_passes_AGY_CLI_DISABLE_AUTO_UPDATE_true`; `Missing_cli_throws_UsageProbeException_with_reason`; `Not_signed_in_text_throws_with_reason` (Claude result `Please run /login`); `Unparseable_output_throws`; `Silent_process_is_ended_after_15_s` (fake clock or a short injected timeout); `Output_over_64_KB_is_cut_and_throws`; `Create_returns_null_for_api_and_local_types`.
- [ ] **Step 2:** `--filter UsageProbeTests` → FAIL.
- [ ] **Step 3:** Implement. Capture the three fixtures by running the commands once and scrubbing them; check them in.
- [ ] **Step 4:** PASS.
- [ ] **Step 5:** Commit `Usage meter: on-demand probes for Claude Code, Codex and agy`.

### Task 6: The meter (rules and scheduling)

**Files:**
- Create: `src/Hotline.Core/Usage/UsageMeter.cs`
- Modify: `src/Hotline.Core/Chat/ChatController.cs` (pass `d.Limits` on; count agy answers)
- Test: `tests/Hotline.Core.Tests/UsageMeterTests.cs`

**Interfaces:**
- Consumes: `UsageStore` (Task 1), `IUsageProbe` (Task 5), `ChatDelta.Limits` (Task 2).
- Produces:
  - `public enum UsageSource { None, Answers, AnswersAndChecks, ChecksOnly }` and `static UsageSource UsageMeter.SourceOf(BackendType t)`: ClaudeCode/Codex → AnswersAndChecks; Antigravity → ChecksOnly; Anthropic/OpenAiCompatible → Answers; Gemini/Local → None. OpenAI-compatible with no reading yet counts as None for showing (the item hides until headers arrive).
  - `public sealed class UsageMeter(UsageStore store, Func<string, IUsageProbe?> probeFor, Func<bool> autoChecks, Func<DateTimeOffset> now)`:
    - `void OnAnswer(string connectionId, BackendType type, UsageReading? limits, bool panelVisible)` — stores `limits`; for agy counts answers and starts a check on every 5th when visible and stale.
    - `Task RefreshAsync(string connectionId, bool force, CancellationToken ct)` — the notice opening (`force: false`, obeys `autoChecks` and the 2-minute gate) and the Refresh link (`force: true`); one in flight per id (a second call awaits the first); 15 s timeout; failures go to `store.Failed`.
    - `void PanelHidden()` — cancels every in-flight check.
    - `event Action<string>? Changed` (connection id).
    - `bool Shows(string connectionId, BackendType type)` — the hide rule: `None` → false; `Answers` → true only once a reading exists; others → true.
  - `ChatController` gains `UsageMeter? Usage { get; init; }` and calls `OnAnswer` after a completed turn (with the turn's last `Limits`, or null).

- [ ] **Step 1: Failing tests** (fake probe with a `TaskCompletionSource`, fake clock): `Answer_limits_are_stored_without_a_check`; `Refresh_checks_when_missing_or_older_than_two_minutes_only`; `Refresh_force_checks_even_when_fresh_and_when_auto_checks_are_off`; `Auto_checks_off_skips_the_unforced_check`; `Two_refreshes_share_one_check`; `Fifth_agy_answer_starts_a_check_when_visible_and_stale`; `Fifth_agy_answer_while_hidden_is_dropped`; `PanelHidden_cancels_and_stores_nothing`; `Check_result_goes_to_the_connection_that_started_it` (switch ids mid-check; the other id has no reading); `Failure_keeps_the_last_reading_with_the_reason`; `Check_over_15_s_fails_with_timeout_reason`; `Shows_hides_local_gemini_and_headerless_api`; `Controller_passes_the_turns_last_limits_to_the_meter`.
- [ ] **Step 2:** `--filter UsageMeterTests` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** PASS; full `dotnet test` PASS.
- [ ] **Step 5:** Commit `Usage meter: check rules, per-connection results, hide rule`.

### Task 7: Setting, bar item and shortcut

**Files:**
- Modify: `src/Hotline.Core/Defaults/settings.json` (`chat.usageMeter: true`), `schemas/settings.v1.schema.json`, `src/Hotline.Core/Settings/HotlineSettings.cs` (`ChatSettings.UsageMeter`), `src/Hotline.Core/Windowing/ToolbarModel.cs` (`BuiltIn` += `"usage"`), `src/Hotline.Core/Windowing/PanelShortcuts.cs` (`AddedAfterFreeze` += `"usage"`), `src/Hotline.Core/Defaults/toolbar.json` (`"usage": "Ctrl+Shift+L"` in `shortcuts`), `schemas/toolbar.v3.schema.json` (shortcut entry next to `context`, and `usage` in the item enum), `tests/fixtures/toolbar/v3/default.json`
- Test: existing `OwnerDefaultsTests`, `ToolbarPlanTests`, `CustomButtonShortcutTests`, settings schema tests; add `Usage_item_and_shortcut_are_built_in` and `UsageMeter_setting_defaults_to_true_and_round_trips`.

- [ ] **Step 1:** Add the two failing tests; `dotnet test` → those FAIL.
- [ ] **Step 2:** Make the changes; `Ctrl+Shift+L` must not collide (a test asserts every default shortcut is unique; extend it if missing).
- [ ] **Step 3:** Full `dotnet test` → PASS (update fixture snapshots the schema change requires, nothing else).
- [ ] **Step 4:** Commit `Usage meter: chat.usageMeter, usage bar item, Ctrl+Shift+L`.

### Task 8: App view, strings, docs

**Files:**
- Create: `src/Hotline.App/Chat/UsageMeterView.cs`
- Modify: `src/Hotline.App/PopupWindow.xaml` (`UsageButton` beside `ContextButton`, same style, glyph `&#xEC4A;` or similar), `src/Hotline.App/Chat/ChatPresenter.cs` (construct the meter and view like `_meter`; call `PanelHidden` on hide; refresh on connection change and on `Changed`), the toolbar item mapping where `context` maps to `ContextButton`, `Strings*.resx` (17 languages), `docs/configuration.md` (`chat.usageMeter`, `usage` item, shortcut), `docs/TESTING.md` (hand checks below), the Guide's usage section, `docs/HANDOFF.md` (state).

**Interfaces:**
- Consumes: `UsageMeter` (`Shows`, `RefreshAsync`, `PanelHidden`, `Changed`), `UsageStore.Get`, `UsageReading.Fullest`.

- [ ] **Step 1:** `UsageMeterView`: ring = `Fullest(now)`; colours as `ContextMeterView`; dim (`Opacity 0.5`) when `OutOfDate`; tooltip lists windows; click/shortcut → `notices.ShowTagged("usage-meter", …)` with one line per window (`"{label}: {pct} %, resets {local time}"` or `"reset since"`), the age ("as of 3 min ago"), the last error as one quiet line, and a Refresh link that calls `RefreshAsync(id, force: true)`; opening calls `RefreshAsync(id, force: false)`. Hidden when `Shows` is false; in the overflow menu disabled with `Strings.Usage_NoLimits`.
- [ ] **Step 2:** Strings: English first, then the 16 translations (a Sonnet subagent per batch, as for the Store listings; check with the existing resx consistency tests).
- [ ] **Step 3:** `bash scripts/ci-local.sh --repeat 3` → green (x64 and ARM64 build, MSIX).
- [ ] **Step 4:** TESTING.md hand checks: Claude Code shows 5 h and weekly after an answer; Codex after an answer; agy fills when the notice opens; Anthropic key shows per-minute windows; a Local connection hides the item; a signed-out CLI shows the quiet line; no console window or updater popup; nothing runs while hidden (Task Manager); Refresh works with `chat.usageMeter: false`.
- [ ] **Step 5:** Commit `Usage meter: bar item, notice, strings in 17 languages, docs`.

### Task 9: Review and PR

- [ ] **Step 1:** One adversarial review by another vendor's model (agy Carbon, or Opus if agy is short; check `quota-meters` first) over the branch diff, focus: process starts, parsing untrusted output, the Review Focus list. Verify every finding against the code; fix real ones with a test.
- [ ] **Step 2:** `bash scripts/ci-local.sh --repeat 3` → green.
- [ ] **Step 3:** Delete this plan file (the design doc stays), update HANDOFF state, push, open the PR; merge after `build-test` passes and the owner's hand check.
