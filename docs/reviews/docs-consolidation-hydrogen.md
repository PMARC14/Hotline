Cut **~45% overall** (**2,395 → ~1,316 lines**) across the markdown docs, and **~71%** across the developer/test docs (`HANDOFF`, `TESTING`, `s1-design`, `simplification-plan`).

## Proposed Doc Map & Target Lengths

| File | Current → Target | Owns |
|---|---|---|
| [docs/HANDOFF.md](../../docs/HANDOFF.md) | 391 → ~100 (-74%) | Current branch/release state, open next work, code entry points, active invariants. |
| [docs/simplification-plan.md](../../docs/simplification-plan.md) | 117 → **0 (DELETE)** | Superseded; move open steps 5–6 and refactor/leave-alone notes to `HANDOFF.md`. |
| [docs/s1-design.md](../../docs/s1-design.md) | 283 → ~90 (-68%) | Settled 1.0 schema/safety invariants (`SafeFile`, `JsonMerge`, `Defaults`, `schemas/`, test gates). |
| [docs/s1-design.reasoning.md](../../docs/s1-design.reasoning.md) | 49 → ~40 (-18%) | Decision rationale `(R1..R6)` only. |
| [docs/TESTING.md](../../docs/TESTING.md) | 327 → ~115 (-65%) | Automated checks, `hotline://selftest`, one current release hand-test matrix. |
| [docs/configuration.md](../../docs/configuration.md) | 476 → ~385 (-19%) | Canonical `%USERPROFILE%\.hotline` schemas, live reload, shortcuts, tools, backup, links. |
| [docs/RELEASING.md](../../docs/RELEASING.md) | 129 → ~80 (-38%) | MSIX/CI/Promote/Store workflows, signing, Store image script entry points. |
| [README.md](../../README.md) | 141 → ~95 (-33%) | Overview, install routes, quick start, top-level doc index. |
| [store/listing.md](../../store/listing.md) | 252 → ~210 (-17%) | Partner Center submission steps and English Store listing copy. |
| [store/video/storyboard.md](../../store/video/storyboard.md) | 68 → ~55 (-19%) | Tour video shot list and `make-store-tour.sh` pipeline (or delete if tour stays dropped). |
| [PRIVACY.md](../../PRIVACY.md) | 91 → ~80 (-12%) | Data sent, local storage, Windows permissions. |
| [docs/TRANSLATING.md](../../docs/TRANSLATING.md) | 43 → ~40 (-7%) | Translation workflow, `.resx`/`.resw`/Store text sync, `pseudo-loc.sh`. |
| [docs/copilot-key.md](../../docs/copilot-key.md) | 28 → ~26 (-7%) | Copilot key Windows setup and troubleshooting. |
| [Guide.cs](../../src/Hotline.Core/Settings/Guide.cs) + [Strings.resx](../../src/Hotline.Core/Text/Localization/Strings.resx) | 15 → 16 sections; prune ~12 keys | Concise in-app guide (`Guide_*`) and active UI descriptions. |

## Whole Files & Sections to Delete

- **Delete file — [docs/simplification-plan.md](../../docs/simplification-plan.md)** (checked against code): steps 1–4, 7, old 2026-11-12 `Owner decisions` (`42-73`), `Tests` (`93-102`), and `Dead code` line `83` are shipped in 0.6.3/S1. Move only open steps 5–6 (`29-39`), remaining refactor targets (`75-91`), and `Leave alone` (`114-117`) to `HANDOFF.md`.
- **[HANDOFF.md](../../docs/HANDOFF.md) — delete whole sections** (checked against code + doc only):
  - `36-53`: 2026-11-12 review/PR #60 changelog wave, security pass, Right Ctrl note (in git history).
  - `62-90, 119-132`: `Decisions made in this work` (duplicates `s1-design.md`), `Done and pushed` commit table, `Owner hand tests for S1` (move to `TESTING.md`), `Traps met in this work` (agent/quota meta).
  - `147-176`: `0.6.3` hand-test checklist (move needed items to `TESTING.md`), `Findings... not fixed` (job IDs `979681f0` et al., temp paths), `Cleanup left on this PC` (`171`), `Fixed in PR #60` (`173-176`), `Store trailer` (`168-169`, link `storyboard.md`).
  - `177-211, 246-250, 327-385`: shrink `Panel memory`/`Notices` to 2-line open bullets; cut `Versions` (`RELEASING.md` owns it), `Working with the tools (this machine)` (machine-local agent instructions), `Process that worked` (repeats `CLAUDE.md`/`TESTING.md`), and stale 2026-10-17 bullets in `Deferred` (`349-369`).
- **[TESTING.md](../../docs/TESTING.md) — delete `2B. The older checklist` (`136-325`) & `0.4 leftovers` (`322-325`)** (checked against code): full of dead pre-S1 rules (`minWidth: 400`, `widthPercent`, real pixels, `chatWidth: 0`, `About › This PC` for settings errors, `.bak`, `backups\import-*`, `.first-run-shown`, Voice toggle). Merge surviving checks into one matrix with `35-134`.
- **[s1-design.md](../../docs/s1-design.md) — delete `Formats` field tables (`46-145`), `The one-time upgrade` (`199-215`), `Behaviour changes` (`217-240`), `Work split` + quotas (`253-273`)** (checked against code): duplicates `configuration.md` and describes already-committed waves/renames.
- **[RELEASING.md](../../docs/RELEASING.md) — delete `Still open` (`45-53`), `Automatic submission` unused Entra setup (`82-100`), and duplicate Partner Center steps (`68-80`)** (doc only).

## High-Value Contradictions, Duplications & Gaps

1. **[Strings.resx:132](../../src/Hotline.Core/Text/Localization/Strings.resx#L132) (`Tools_Servers_Desc`)** — *Checked against code:* says *"approvals live in the same file"* (`mcp.json`); `McpConfig.cs:55-56` ignores `approvals` (`settings.json` owns `tools.approvals`, `HotlineSettings.cs:260-263`). **Rewrite.**
2. **[Strings.resx:823](../../src/Hotline.Core/Text/Localization/Strings.resx#L823) (`Guide_Rows_Body`)** — *Checked against code:* cites string `width` values (`compact`/`normal`/`wide`) and omits `style.fill`; `ToolbarModel.cs:484-490` accepts numbers `0.5, 1, 2, 3, 4` only. **Rewrite.**
3. **[store/listing.md:169](../../store/listing.md#L169) & [storyboard.md:54](../../store/video/storyboard.md#L54)** — *Doc only:* advertise Hotline's removed Right Ctrl mode (removed in 0.4 per `copilot-key.md:15`). **Delete both**; strip `0.6` and fixed-bug notes from `storyboard.md:3-4,53,62`.
4. **[HANDOFF.md:21,99,248,258](../../docs/HANDOFF.md#L21)** — *Checked against code:* still claims `version.txt` is `0.6` (`version.txt:1` = `0.7`), schema `v15` (`SettingsMigrations.cs:33` = `1`), and `BackendProfile`→`ConnectionProfile` / `Backends`→`Connections` pending (`HotlineSettings.cs:122,191` already done). **Delete/update.**
5. **[Strings.resx:599](../../src/Hotline.Core/Text/Localization/Strings.resx#L599) (`Set_CopilotKeyApp_Desc`) & unused keys** — *Checked against code:* update Windows Settings path to lead with `Bluetooth & devices › Keyboard` (`copilot-key.md:11-13`); **delete** unused pre-S1 keys (`Set_Width_Desc`, `Set_MinWidth_Desc`, `Set_MaxWidth_Desc`, `Set_ChatWidth*`, `Set_FixedWidth*`, `Set_Voice_Desc`, `Conn_ExtraArgs_Desc`, `Bar_spacer`, `Settings_WidthUnitsMigrated`).
6. **[configuration.md:55-63,94,139-142,156,368-370](../../docs/configuration.md#L94)** — *Checked against code:* backup rules appear 3× (merge into one block); move `window.growMode` (`94`) into `window.*` (`74-88`); note `McpToolHost.cs:70,96-102` keeps `_lastGood` when `mcp.json` breaks mid-session; cut stale `2026-10-15`/`0.3`/`0.6` notes (`133,203,238`).
7. **[README.md:57-72,105,115](../../README.md#L57-L72)** — *Doc only:* duplicates `copilot-key.md` and `PRIVACY.md`. **Trim to concise summaries + links**; add a top doc index and message-box keys (`Enter`/`Shift+Enter`, `Ctrl+↑`, `Esc`).
8. **Gaps** (*checked against code*): (a) [Guide.cs](../../src/Hotline.Core/Settings/Guide.cs) needs `Tools` and `Backup` sections, plus non-CLI `Continue in` and `mcp.json`/`state.json` updates in `Guide_History_Body`/`Guide_Files_Body`; (b) `HANDOFF.md` needs `.NET 10.0.401+` / `dotnet test` entry point, `Defaults/*.json` ↔ `schemas/` ↔ `tests/fixtures/` invariant, and `SettingsSchema` UI-gen note; (c) `configuration.md` needs `connection:<id>:apiKey` Locker key format and `hotline.log` tags (`toggle:`, `deactivated:`, `settings:`).
