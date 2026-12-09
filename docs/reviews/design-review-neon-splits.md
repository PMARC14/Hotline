### 1. Execution order for the four splits

Do them in this order (each step builds and keeps all unit tests green):
1. **`StateStore` + `JsonFile` (first, before 1.0):** foundation for every writer/test (`IFileSystem`, one `StateStore`, shared `JsonMerge` + version check); removes the plumbing debt that `ToolbarSession` and `PopupSessionState` build on.
2. **`PopupWindow` + step 5 Core policies (second, before 1.0):** highest risk reduction before P1 notices and 0.5 multi-monitor/DPI fixes.
3. **`ToolbarSession` + `ToolbarQuadrantEditor` session cleanup (third, before 1.0):** removes `ChatSettings.Toolbar`, `.prev` icon rollback, and triple conflict tracking.
4. **`ToolbarModel` split (fourth, after 1.0):** internal cleanup behind `ToolbarSession`; zero format risk if deferred.

### 2. Inventory of source files ≥ 450 lines (`src/`, `bin`/`obj` excluded)

| Lines | File | Verdict | Cost | When |
|---:|---|---|---|---|
| 953 | [PopupWindow.xaml.cs](../../src/Hotline.App/PopupWindow.xaml.cs) | **Split** (Core state/policy + App placement) | L | before 1.0 |
| 906 | [StateStore.cs](../../src/Hotline.Core/State/StateStore.cs) | **Redesign** (DTO + `JsonMerge` + `IFileSystem`) | M | before 1.0 |
| 589 | [ToolbarModel.cs](../../src/Hotline.Core/Windowing/ToolbarModel.cs) | **Split + redesign writer** (`JsonObject`) | M | after 1.0 |
| 576 | [ToolbarRenderer.cs](../../src/Hotline.App/ToolbarRenderer.cs) | **Split** (styler + picture loader) | S | after 1.0 |
| 546 | [ToolbarQuadrantEditor.cs](../../src/Hotline.App/Settings/ToolbarQuadrantEditor.cs) *(919 w/ partials)* | **Redesign** (Core `ToolbarSession`; split views later) | M / S | before / after 1.0 |
| 542 | [SettingsWindow.xaml.cs](../../src/Hotline.App/Settings/SettingsWindow.xaml.cs) *(~1,800 w/ partials)* | **Split** (shared UI helpers now; page classes later) | S / M | before / after 1.0 |
| 509 | [TranscriptView.cs](../../src/Hotline.App/Chat/TranscriptView.cs) | **Keep** (extract `CopyLastAnswer` rule only) | S | before 1.0 |
| 487 | [SettingsWindow.Connections.cs](../../src/Hotline.App/Settings/SettingsWindow.Connections.cs) | **Split** (Core lifecycle/models now; page class later) | S | before 1.0 |
| 464 | [ChatPresenter.cs](../../src/Hotline.App/Chat/ChatPresenter.cs) | **Keep** (move `OnPanelKey` + `IsRealAnswer` to Core; drop dead `UpdateSettings`) | S | before 1.0 |
| 459 | [SettingsPackage.cs](../../src/Hotline.Core/Settings/SettingsPackage.cs) | **Keep** (inject `IFileSystem` now; typed skip codes later) | S | before / after 1.0 |

### 3. Concrete splits, redesigns, and green build/test order

**A. `StateStore.cs` (906) — Redesign (M, before 1.0)**
- *Weakness:* 900 lines of manual `JsonObject` tree surgery (`EnsureObject`/`FindKey`/`ReadAnchor`/`AnchorsEqual`), direct `File.*`/`DurableFile` I/O (`:460-567`), and multiple throwaway instances relying on static `Gates` (`:39`).
- *Better design:*
  - `Core/Files/JsonFile.cs`: shared BOM-strip, case-insensitive `ReadVersion(bytes)`, case-preserving `JsonMerge` wrapper, single-read `SafeFile.Replace` returning `(SafeFileResult, int? DiskVersion)`.
  - `Core/State/StateDocument.cs`: typed record for `shown`, `panel`, `grants`, `lastWritten`, `upgrade` serialized via `JsonMerge` over `IFileSystem`.
  - `Core/State/StateStore.cs` (~200 lines): thin thread-safe facade (instance lock, no static `Gates`, injected `IFileSystem`).
  - Move `ResolvePanelSpot`/`AnchorsEqual` (`StateStore.cs:223-244,837-848`) into existing `PanelSpotPolicy` (eliminates duplicate `CloneAnchor`).
- *Green steps:* (1) Add `JsonFile` + `IFileSystem` ctor param on `StateStore`; (2) move spot-resolution math into `PanelSpotPolicy`; (3) swap `StateStore` internals to `StateDocument` + `JsonMerge` + `IFileSystem` (existing `StateStoreTests` prove parity); (4) inject App's single `StateStore` into `SettingsService`, `SettingsReset`, `SettingsPackage.Import`, `ToolbarFile` and delete static `Gates`.

**B. `PopupWindow.xaml.cs` (953) — Split (L, before 1.0)**
- *Weakness:* Mixes Win32/WinUI window chrome with untestable focus, blur-reclaim, drag-end, monitor-fallback, and height-cap state machines.
- *New pieces:*
  - `Core/Windowing/MonitorChoice.cs`: `Pick(wanted, monitors, prevForegroundMonitor, cursorMonitor)` (from `HomeMonitor`, `:896-933`).
  - `Core/Windowing/PopupBlurPolicy.cs`: `OnDeactivated(...)`, `ConsiderBlur(...)`, `IsOurConsole(...)` → `Hide | Reclaim | Retry | Keep | ScheduleForgetPinned` (from `:429-552`).
  - `Core/Windowing/PopupSessionState.cs`: owns `SessionSpot`, `FixedPx`, `FixedWidth`, `ForgetOnHide`, `GrowsUp`, `DownTop`, `MaxHeightPx`, `ChatWidthPx`, `AfterDrag`, `RestoreSession`, `BackToDefault` (from `:599-646,706-792,803-882`).
  - `App/Windowing/PopupPlacement.cs`: WinUI/Win32 executor (`PlaceOnActiveMonitor`, `ApplyHeight`, `OnFrame` ease timer, `RecoverDisplay`, `EndUserDrag`, `MonitorAt`, `MoveTo`).
  - `App/PopupWindow.xaml.cs` (~260 lines): thin WinUI shell (`ApplyAppearance`, `ShowPopup`/`HidePopup`/`Toggle`, `Modal`/`HoldResize`, `ShowOffscreen`, scrollbar auto-hide).
- *Green steps:* (1) Extract `MonitorChoice` + tests → wire `HomeMonitor`; (2) extract `PopupBlurPolicy` + tests → wire `OnActivated`/`ConsiderBlur`; (3) extract `PopupSessionState` + tests (delete dead `PopupGeometry.ChatWidthPx`/`RelativeWidthPx`) → wire `PopupWindow`; (4) move WinUI placement/animation methods into `App/Windowing/PopupPlacement.cs`.

**C. `ToolbarQuadrantEditor.cs` (546; 919 total) & toolbar sessions — Redesign (M, before 1.0) + view split (S, after 1.0)**
- *Weakness:* Three separate fingerprint/conflict flows (`ToolbarShortcutSession` in `ToolbarFile.cs:13-40`, inline `stamp` in `SettingsWindow.Extras.cs:99-114`, `_pictureToolbarStamp` in `ToolbarQuadrantEditor.Custom.cs:13-21,109`), shadow `ChatSettings.Toolbar` (`HotlineSettings.cs:221`), and `CustomIcons` `.prev` + static `PendingPictures` (`CustomIcons.cs:109-167`).
- *Better design:*
  - `Core/Windowing/ToolbarSession.cs`: single owner of `Load`, `Fingerprint`, `Edit(Func<ToolbarModel, ToolbarModel>)`, `SetShortcut`, `ResetLayout`, conflict reload (`ChangedOnDisk`), and transactional icon staging (holds validated PNG bytes in memory; writes via `SafeFile`/`BackupSet` only after `toolbar.json` succeeds—removing `.prev` and `PendingPictures`).
  - *(After 1.0)* Replace 3-file partial `ToolbarQuadrantEditor` with `ToolbarQuadrantView`, `ToolbarStylePanel`, `ToolbarCustomButtonsView`.
- *Green steps:* (1) Add Core `ToolbarSession` + tests; (2) migrate `ToolbarShortcutCard` (`SettingsWindow.Extras.cs`) and remove `ChatSettings.Toolbar` + `SettingsSchema` shadow mutations; (3) migrate `BuildToolbarSection`, `ToolbarQuadrantEditor`, and custom icon staging, then delete `ToolbarShortcutSession` and `CustomIcons.Commit`/`Rollback`/`.prev`.

**D. `ToolbarModel.cs` (589) — Split + redesign writer (M, after 1.0)**
- *Weakness:* Data record, lenient parser, string-concat JSON writer (`:534-588`), and shortcut policy in one file; `Settings` ↔ `Windowing` namespace cycle via `ChatShortcuts`.
- *New pieces:* `ToolbarModel.cs` (records, `Defaults`, `EffectiveStyle`/`Span`), `ToolbarReader.cs` (`Resolve`, `Parse`, `Read*`), `ToolbarWriter.cs` (`ToJsonObject`/`ToJson` via `JsonObject`, zero string interpolation), `PanelShortcuts.cs` (moves `ChatShortcuts` from `Settings/` into `Windowing/`).
- *Green steps:* (1) Extract `ToolbarWriter` backed by `JsonObject` (existing `Resolve(ToJson(x)) == x` tests verify parity); (2) extract `ToolbarReader`; (3) move `ChatShortcuts` → `Windowing/PanelShortcuts.cs` and update callers.

**E. `SettingsWindow.xaml.cs` (542) + `.Connections.cs` (487) + `ToolbarRenderer.cs` (576)**
- *Before 1.0 (S):* Extract `Core/Backends/ConnectionLifecycle.cs` (duplicate/remove/reset + `ISecretStore`) and `Core/Backends/ModelSelection.cs` (shared by `ProviderBar` & `Connections`, tagged default item replacing `"Default"` sentinel at `Connections.cs:428`); add `App/Settings/SettingsUi.cs` (`Card`, `ConfirmDialogAsync`, single page `InfoBar` helper).
- *After 1.0 (M + S):* Replace `SettingsWindow.*.cs` partials with `ISettingsPage` builders (`ConnectionsPage`, `BackupPage`, `ToolsPage`, `PromptsPage`, `ActionsPage`, `AboutGuidePage`, `SchemaPageBuilder`) sharing a `SettingsPageContext` record (`SettingsWindow.xaml.cs` shrinks to ~160 lines); split `ToolbarRenderer.cs` into `App/Windowing/ToolbarRenderer.cs` (grid + overflow + shortcuts), `ToolbarStyler.cs` (`:340-437`), and `CustomButtonPicture.cs` (`:522-576`).

### 4. Target folder/class layout

```text
src/Hotline.Core/
  Activation/   ActivationPlanner, AppActionRequest, Hotkey, KeyActionResolver, PanelKeyRouter*
  Backends/     BackendFactory, ConnectionEditor, ConnectionLifecycle*, ModelCatalog, ModelSelection*, Agy/, Api/, ClaudeCode/, Codex/
  Chat/         ChatController, HistoryStore, AttachmentIntake*, TranscriptEligibility*, PromptLibrary, QuickActions, MemoryStore
  Files/        IFileSystem, RealFileSystem, SafeFile, BackupSet, JsonMerge, JsonFile*
  Settings/     HotlineSettings, SettingsDefaults, SettingsRanges, SettingsStore, SettingsService, SettingsSchema, SettingsReset, SettingsPackage*
  State/        StateStore (slim), StateDocument*, StateModels (IGrantStore, PanelSpot, ToolGrant, ShownFlag)
  Tools/        McpConfig, McpToolHost, McpProcess, McpSecrets, ToolPolicy, ToolRules, OdrDiscovery
  Upgrade/      PreFreezeUpgrade, StarterFiles
  Windowing/    PanelWidth, PanelPlacement, PanelSpotPolicy, PanelDisplayRecovery, PopupGeometry,
                PopupSessionState*, PopupBlurPolicy*, MonitorChoice*,
                ToolbarModel, ToolbarReader*, ToolbarWriter*, ToolbarFile, ToolbarSession*, ToolbarEditor, ToolbarPlan, ToolbarLayout, PanelShortcuts*, CustomIcons
  (unchanged: Defaults/, Diagnostics/, Platform/, Processes/, Text/, Theming/)

src/Hotline.App/
  (root)        App*.cs, PopupWindow.xaml(.cs) (thin shell), ActivationRouter, FlyoutHold, SelfTestLinks
  Windowing/    PopupPlacement*, ToolbarRenderer, ToolbarStyler*, CustomButtonPicture*
  Chat/         ChatPresenter, Composer, AttachmentPanel, TranscriptView, ProviderBar, PanelGrips, NoticeArea, AnswerNotifier, ContinueIn, RecentChatsMenu, ...
  Settings/     SettingsWindow.xaml(.cs) (shell), SettingsHost, SettingsUi*, SettingsPageContext*,
                SchemaPageBuilder*, ConnectionsPage*, BackupPage*, ToolsPage*, PromptsPage*, ActionsPage*, AboutGuidePage*,
                ToolbarQuadrantView*, ToolbarStylePanel*, ToolbarCustomButtonsView*, ToolbarCustomButtonDialog
  (unchanged: Assets/, Capture/, Interop/, Public/, Strings/)
```
*\* = new or moved class/folder.*
