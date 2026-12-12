using System.Diagnostics;
using Hotline.App.Chat;
using Hotline.App.Interop;
using Hotline.App.Settings;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Chat;
using Hotline.Core.Processes;
using Hotline.Core.Activation;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Files;
using Hotline.Core.State;
using Hotline.Core.Upgrade;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Hotline.App;

public partial class App : Application
{
    private readonly AppActivationArguments _initialActivation;
    private FileLog? _log;
    private ForegroundWindowTracker? _foreground;
    private PopupWindow? _popup;
    private ActivationRouter? _router;
    private TrayIcon? _tray;
    private ChatPresenter? _presenter;
    private BackendCache? _backends;
    private volatile bool _panelShown; // the usage meter checks nothing while the panel is hidden
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _heartbeat;
    private ProviderBar? _providerBar;
    private SettingsService? _settingsService;
    private PromptLibrary? _prompts;
    private ModelCatalog? _models;
    private ISecretStore? _secrets;
    private readonly HashSet<string> _pendingInvalidations = new(StringComparer.OrdinalIgnoreCase);
    private SettingsHost? _settingsHost;
    private Hotline.Core.Tools.McpToolHost? _toolHost;
    private IReadOnlyList<Hotline.Core.Tools.McpServerConfig> _odrServers = [];
    private string? _odrPath;
    private FileSystemWatcher? _settingsWatcher;
    /// <summary>Layout cycles since start (each one can leave the window undrawable).</summary>
    internal static int LayoutCycles;

    public App(AppActivationArguments initialActivation)
    {
        _initialActivation = initialActivation;
        InitializeComponent();
        // Log and keep running: an exception in one button handler must not take the whole app down.
        UnhandledException += (_, e) =>
        {
            // A layout cycle can stop WinUI drawing the window for good: count it so the self-test fails loudly.
            if (e.Exception is LayoutCycleException || e.Exception?.HResult == unchecked((int)0x802B0014)) Interlocked.Increment(ref LayoutCycles); // E_LAYOUTCYCLE
            _log?.Error("unhandled UI exception (kept running)", e.Exception);
            e.Handled = true;
        };
        // Last chance: record anything that is about to terminate the process.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            _log?.Error($"FATAL (terminating={e.IsTerminating})", e.ExceptionObject as Exception);
        // Lifecycle breadcrumbs: Hotline once vanished during Modern Standby without a crash record.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { _foreground?.Dispose(); _log?.Info($"process exiting (exit code {Environment.ExitCode})"); };
        Microsoft.Windows.System.Power.PowerManager.SystemSuspendStatusChanged += (_, _) =>
            _log?.Info($"system suspend status: {Microsoft.Windows.System.Power.PowerManager.SystemSuspendStatus}");
        TaskScheduler.UnobservedTaskException += (_, e) => _log?.Error("unobserved task exception", e.Exception);
    }

#if DEBUG
    internal const bool IsDebugBuild = true;
#else
    internal const bool IsDebugBuild = false;
#endif

    /// <summary>Package-private folder (agy workspace); falls back for unpackaged dev runs.</summary>
    internal static string PrivateDirectory
    {
        get
        {
            try { return Windows.Storage.ApplicationData.Current.LocalFolder.Path; }
            catch (Exception) // no package identity: running unpackaged (dev smoke run)
            { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hotline"); }
        }
    }

    /// <summary>User-visible data folder: %USERPROFILE%\.hotline (settings.json, logs, history).</summary>
    internal static string DataDirectory => HotlinePaths.DataDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>
    /// general.language: "system" follows the Windows display language; a tag picks one (Languages.Supported). Sets
    /// .NET's interface culture (Hotline's own text) and the app's MRT language (the Start menu description and
    /// WinUI's built-in control text). Takes effect at start, so the setting says "applies after restarting".
    /// </summary>
    private void ApplyLanguage(string? setting)
    {
        var culture = Languages.Apply(setting);
        try { Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = culture?.Name ?? ""; }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        { /* unpackaged dev run: .NET's culture alone still switches Hotline's text */ }
        _log?.Info($"interface language: {(culture?.Name ?? "Windows (" + System.Globalization.CultureInfo.CurrentUICulture.Name + ")")}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var dataDir = DataDirectory;
        var privateDir = PrivateDirectory;
        bool migrated = false, migrationFailed = false;
        try { migrated = HotlinePaths.MigrateFromLegacy(privateDir, dataDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { migrationFailed = true; Debug.WriteLine(ex); }
        // If the move failed, keep using the old settings this session (never write defaults over the user data).
        if (migrationFailed) dataDir = privateDir;
        _log = new FileLog(Path.Combine(dataDir, "logs", "hotline.log"));
        _secrets = new PasswordVaultSecretStore(_log);
        var state = new StateStore(Path.Combine(dataDir, StateStore.FileName));
        var files = new RealFileSystem();
        var upgrade = PreFreezeUpgrade.Run(dataDir, files, state, _secrets);
        var starterFailures = StarterFiles.Ensure(dataDir, files, state, _secrets);
        foreach (var name in starterFailures) _log.Error($"starter file could not be written: {name}");
        var store = new SettingsStore(dataDir, state: state);
        var settings = store.Load();
        ApplyLanguage(settings.General.Language); // before any window or text is created
        _log.Verbose = IsDebugBuild || settings.Diagnostics.VerboseLogging;
        _log.Info($"starting {(IsDebugBuild ? "DEBUG" : "release")} build {typeof(App).Assembly.GetName().Version}; verbose={_log.Verbose}; settings at {store.FilePath}");
        if (migrated) _log.Info($"migrated settings and history from {privateDir} to {dataDir}");
        foreach (var broken in store.BrokenConnectionFiles) // left exactly as it is; never dropped or rewritten
            _log.Error($"connection file {broken} could not be read; it is left as it is (fix it and Hotline picks it up)");
        _ = LogStartupStateAsync();
        _settingsService = new SettingsService(store, settings, _log);
        _prompts = new PromptLibrary(Path.Combine(dataDir, "prompts"));
        try { _prompts.EnsureDefault(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Error("prompt folder setup failed", ex); }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var prompts = _prompts;

        var job = new KillOnCloseJob(message => _log.Error(message)); // lives as long as the app: closing it kills every CLI
        _foreground = new ForegroundWindowTracker(_log, job.Owns);
        _popup = new PopupWindow(settings.Window, settings.Window.GrowMode, new PopupToggleGuard(TimeProvider.System, TimeSpan.FromMilliseconds(300)), _log, showDebugStatus: _log.Verbose, _foreground, state);
        _router = new ActivationRouter(_popup, settings.Activation,
            new KeyEventDeduper(TimeProvider.System, TimeSpan.FromMilliseconds(1000)), _log,
            testLinksEnabled: () => _settingsService.Current.Diagnostics.TestLinks);
        _popup.IsOurProcess = job.Owns;
        // Chat-only CLI chats run in folders named "Hotline": Claude Code and Codex list sessions by folder, agy names its
        // project after it (Plan 9). The older folders held only the agent file and temporary attachments.
        foreach (var old in new[] { "agy-workspace", "claude-workspace" })
            try { if (Directory.Exists(Path.Combine(privateDir, old))) Directory.Delete(Path.Combine(privateDir, old), recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Error($"could not remove the old {old} folder", ex); }
        // CLI chats run in the home folder; their scratch files (agy's agent and attachments, Codex images, handoff
        // files) live in ~/.hotline/scratch. Earlier versions' folders under the package's LocalState stay: chats begun
        // there still resume there.
        var scratchDir = Path.Combine(dataDir, "scratch");
        var agyWorkspace = new AgyWorkspace(Path.Combine(scratchDir, "agy", "Hotline"), TimeProvider.System);
        try { agyWorkspace.PruneAttachments(TimeSpan.FromDays(1)); } catch (IOException ex) { _log.Error("attachment prune failed", ex); }
        var memory = new MemoryStore(Path.Combine(dataDir, "memory.md"));
        try { memory.EnsureFile(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Error("memory.md setup failed", ex); }
        // Hotline's own tools (remember) + the MCP tools; saving a memory asks in the panel unless chat.memoryTool says otherwise.
        var tools = new Hotline.Core.Tools.HotlineToolHost(ToolHost(dataDir, job, state), memory,
            () => settings.Chat.Memory ? settings.Chat.MemoryTool : MemoryToolMode.Off, // memory off: nothing to save into
            (request, ct) => _presenter?.AskToolApprovalAsync(request, ct) ?? Task.FromResult(Hotline.Core.Tools.ToolDecision.Deny),
            () => _popup.DispatcherQueue.TryEnqueue(() => _settingsService!.Update(s => s.Chat.MemoryTool = MemoryToolMode.Allow, UpdateSource.Automatic)), // Update may Reload: UI thread
            fact => _popup.DispatcherQueue.TryEnqueue(() =>
                _presenter?.Notice(L.F(Strings.Memory_Saved, fact), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success)));
        var deps = new BackendDeps(new SystemLineProcessFactory(job), agyWorkspace, _log, File.Exists,
            Environment.GetEnvironmentVariable("LOCALAPPDATA"), Environment.GetEnvironmentVariable("PATH"),
            p => MemoryStore.Compose(prompts.Read(p.Prompt ?? settings.Chat.DefaultPrompt), settings.Chat.Memory ? memory.Read() : ""),
            home, _secrets, BackendFactory.CreateApiHttpClient(), tools,
            new Hotline.Core.Backends.Agy.AgyProjects(Hotline.Core.Backends.Agy.AgyProjects.DirectoryFor(home), Path.Combine(privateDir, "agy", "Hotline")),
            Path.Combine(scratchDir, "codex", "Hotline"), () => _popup.UsagePlaced);
        _backends = new BackendCache(() => settings.Chat.Connections, p => BackendFactory.Create(p, deps));
        HistoryStore? history = null;
        if (settings.Chat.SaveHistory)
        {
            history = new HistoryStore(Path.Combine(dataDir, "history"), TimeProvider.System);
            try { history.Prune(settings.Chat.HistoryRetentionDays); } catch (IOException ex) { _log.Error("history prune failed", ex); }
        }
        // The usage meter: limits from answers, and checks (no model turn) only while the panel shows (design-usage-meter.md).
        ConnectionProfile? Profile(string id) => settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
        var usageMeter = new Hotline.Core.Usage.UsageMeter(new Hotline.Core.Usage.UsageStore(() => DateTimeOffset.UtcNow),
            id => Profile(id) is { } p ? Hotline.Core.Usage.UsageProbes.Create(p, deps) : null, id => Profile(id)?.Type,
            () => settings.Chat.UsageMeter, () => _panelShown, () => DateTimeOffset.UtcNow) { Log = _log.Info, Placed = () => _popup.UsagePlaced };
        _popup.Shown += () => _panelShown = true;
        _popup.Hidden += () => { _panelShown = false; usageMeter.PanelHidden(); };
        // CLI chats live in the CLI's own history; Hotline keeps the messages too only for API/local connections or when asked.
        var chat = new ChatController(_backends.Get, history, TimeProvider.System, _log,
            id => settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } profile || ConnectionTypes.HotlineKeepsTranscript(profile))
        {
            BackendId = settings.Chat.DefaultBackend,
            ModelOf = id => settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase))?.Model,
            UsageMeter = usageMeter,
            // A chat Hotline kept only a record of shows its messages from the CLI's own history (chat.cliTranscripts).
            CliTranscript = (backendId, sessionId, ct) => settings.Chat.CliTranscripts
                && settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, backendId, StringComparison.OrdinalIgnoreCase)) is { } owner
                ? CliTranscripts.ReadAsync(owner.Type, sessionId, home, backendId, ct)
                : Task.FromResult<IReadOnlyList<HistoryStore.Entry>?>(null),
        };
        _presenter = new ChatPresenter(_popup, chat, new AttachmentTray(new AttachmentLimits()), settings, store, _log, dataDir, state)
        {
            UpdateSettings = change => _settingsService!.Update(change, UpdateSource.Automatic),
        };
        _popup.BeforeShow = foreground =>
        {
            if (Interop.SelectionReader.Read(foreground, _settingsService.Current.Chat.AttachSelection, _log) is { } selection)
                _presenter.AttachSelection(selection.Text, selection.App);
        };
        if (history is not null)
        {
            _presenter.RecentChats = count => history.Recent(count);
            _presenter.History = history;
        }
        _presenter.ContinueIn = new Chat.ContinueIn(chat, settings, Path.Combine(scratchDir, "handoff"), StopForHandoffAsync, _log, _secrets,
            new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) }, m => _presenter.Notice(m, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational));
        try { _presenter.Initialize(); }
        catch (Exception ex) { _log.Error("chat panel failed to initialize", ex); }

        _models = new ModelCatalog(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) }, _secrets, (p, ct) =>
        {
            var exe = AgyLocator.Find(p.CliPath, File.Exists, Environment.GetEnvironmentVariable("LOCALAPPDATA"), Environment.GetEnvironmentVariable("PATH"))
                      ?? throw new ModelListException(Strings.Agy_NotInstalled);
            return CliRunner.RunAsync(exe, ["models"], TimeSpan.FromSeconds(30), ct, job, Hotline.Core.Backends.Agy.AgyProtocol.Environment(p));
        }, TimeProvider.System, new Hotline.Core.Backends.Codex.CodexModelLister(new SystemLineProcessFactory(job),
            p => Hotline.Core.Backends.Codex.CodexLocator.Find(p.CliPath, File.Exists, Environment.GetEnvironmentVariable("PATH"),
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64"),
            () =>
            {
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "models_cache.json");
                return File.Exists(cache) ? File.ReadAllText(cache) : null;
            }, typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0").ListAsync);
        _providerBar = new ProviderBar(_popup, _settingsService, chat, InvalidateBackend, _models, _prompts, _presenter.Notice, _log);
        chat.Event += e => { if (e is ConversationResumed) _providerBar.Refresh(); }; // a CLI chat brings its connection back
        try { _providerBar.Initialize(); } catch (Exception ex) { _log.Error("provider bar failed to initialize", ex); }
        var chooser = new Chat.ConnectionChooser(_popup, _presenter.Notices, _settingsService, _providerBar.Select,
            id => { _popup.HidePopup(); _settingsHost?.Show("Connections", id); }, _log);
        chooser.Initialize();
        _presenter.ConnectionMissing = chooser.Show;
        // Don't keep an idle CLI session (claude/agy) around after New chat or switching provider.
        var lastBackend = chat.BackendId;
        chat.Event += e => { if (e is ConversationReset) _ = InvalidateBackend(chat.BackendId).AsTask(); };
        _settingsService.Changed += () =>
        {
            if (string.Equals(chat.BackendId, lastBackend, StringComparison.OrdinalIgnoreCase)) return;
            _ = InvalidateBackend(lastBackend).AsTask();
            lastBackend = chat.BackendId;
        };
        _presenter.BusyChanged += busy =>
        {
            _providerBar.SetEnabled(!busy);
            if (!busy) _ = FlushInvalidationsAsync();
        };
        var selfTests = new SelfTestLinks(_presenter, () => _settingsHost, () => _toolHost, () => _odrPath, DataDirectory, _log);
        _router.SelfTestRequested += selfTests.Run;
        _router.DemoRequested += scene => _presenter.Demo(scene);
        _router.GripsRequested += show => _presenter.ShowGrips(show);
        _router.VoiceRequested += command => _presenter.Voice(command);
        _router.AppActionRequested += action => _presenter.RunAppAction(action);
        _settingsHost = new SettingsHost(() => new SettingsWindow(_settingsService, _secrets, _models, InvalidateBackend,
            _prompts, store.FilePath, Path.Combine(dataDir, "logs"), _log, _toolHost, Path.Combine(dataDir, "mcp.json"), _odrPath,
            () => BarRoom(settings.Window), state), _log);
        _presenter.SettingsRequested += () => { _popup.HidePopup(); _settingsHost.Show(); };
        void ShowUpgradeOnce()
        {
            _popup.Shown -= ShowUpgradeOnce;
            if (state.IsShown(ShownFlag.UpgradeNotice)) return;
            if (!upgrade.Changed && upgrade.Failed.Count == 0 && state.GetUpgrade() is null) return;
            var lines = new List<string> { Strings.Upgrade_Notice };
            if (upgrade.Reset.Count > 0) lines.Add(L.F(Strings.Upgrade_Reset, string.Join(", ", upgrade.Reset)));
            var backup = upgrade.Changed ? upgrade.Backup : state.GetUpgrade()?.Backup;
            lines.Add(backup is null ? Strings.Upgrade_NoBackup : L.F(Strings.Upgrade_Backup, backup));
            if (upgrade.Failed.Count > 0) lines.Add(L.F(Strings.Upgrade_Retry, string.Join(", ", upgrade.Failed)));
            _presenter.Notices.ShowTagged("upgrade", Strings.Guide_Upgrade_Title, string.Join("\n", lines),
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational, closable: true);
            state.MarkShown(ShownFlag.UpgradeNotice);
        }
        _popup.Shown += ShowUpgradeOnce;
        _router.OpenSettingsRequested += page => _settingsHost.Show(page);
        ApplyToolbarFile(dataDir);
        ReportSettingsProblems(store);
        WatchSettingsFile(store);
        _settingsService.ConnectionsChanged += ids =>
        {
            foreach (var id in ids) _ = InvalidateBackend(id).AsTask();
            if (settings.Chat.Connections.All(b => !string.Equals(b.Id, chat.BackendId, StringComparison.OrdinalIgnoreCase))) chat.BackendId = settings.Chat.DefaultBackend;
        };
        SystemTheme.Changed += () => _popup.DispatcherQueue.TryEnqueue(() =>
        {
            try { _popup.ApplyAppearance(); _presenter.ApplyAppearance(); } // Windows switched light/dark
            catch (Exception ex) { _log.Error("applying the Windows theme failed", ex); }
        });
        _settingsService.Changed += () =>
        {
            try
            {
                // First run: a default chosen in Settings › Connections or settings.json connects the panel too. The
                // panel's connection removed (Settings or its file): move to the default, not a blank picker.
                if ((string.IsNullOrEmpty(chat.BackendId) || settings.Chat.Connections.All(b => !string.Equals(b.Id, chat.BackendId, StringComparison.OrdinalIgnoreCase)))
                    && settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, settings.Chat.DefaultBackend, StringComparison.OrdinalIgnoreCase)) is { } def)
                    chat.BackendId = def.Id;
                _log.Verbose = IsDebugBuild || settings.Diagnostics.VerboseLogging;
                _popup.GrowMode = settings.Window.GrowMode;
                _popup.ApplyAppearance();
                _presenter.ApplyAppearance();
                _providerBar.Refresh();
            }
            catch (Exception ex) { _log.Error("applying settings failed", ex); }
        };

        AppInstance.GetCurrent().Activated += (_, a) =>
        {
            // Snapshot now, on the event thread, while the redirecting process is still alive.
            ActivationRequest request;
            try { request = ActivationRouter.Snapshot(a, isFirstLaunch: false); }
            catch (Exception ex) { _log.Error("could not read redirected activation", ex); return; }
            // Exceptions escaping a DispatcherQueue callback fail-fast the process, so contain them.
            _popup.DispatcherQueue.TryEnqueue(() =>
            {
                try { _router.OnActivation(request); }
                catch (Exception ex) { _log.Error("activation handling failed", ex); }
            });
        };

        // Open/close sounds (off by default); Hotline's own sound is put in ~/.hotline/sounds for the pickers.
        var soundsDir = Interop.SoundPlayer.Directory(DataDirectory);
        try { Hotline.Core.Windowing.Sounds.EnsureShipped(soundsDir, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", Hotline.Core.Windowing.Sounds.ShippedFile))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Error("could not set up the sounds folder", ex); }
        _popup.PlayOpenClose = open => Interop.SoundPlayer.Play(open ? _settingsService!.Current.Window.OpenSound : _settingsService!.Current.Window.CloseSound, soundsDir, _log);
        void PreloadSounds() => Interop.SoundPlayer.Preload([_settingsService!.Current.Window.OpenSound, _settingsService.Current.Window.CloseSound], soundsDir, _log);
        PreloadSounds();
        _settingsService!.Changed += () => _popup.DispatcherQueue.TryEnqueue(PreloadSounds);
        var hook = new WindowMessageHook(_popup.Hwnd, _log);
        // Alt alone would open the (hidden) window menu and swallow the next keys, or beep: Alt is for the panel's grips.
        hook.On(0x0112 /* WM_SYSCOMMAND */, (wParam, _) => ((long)wParam & 0xFFF0) == 0xF100 /* SC_KEYMENU */);
        hook.On(0x02E0 /* WM_DPICHANGED */, _popup.OnDpiChanged);
        CopilotFastPath.Register(hook, e => _router.OnKey(e, KeySource.FastPath), _log);
        var hotkey = new HotkeyRegistration(hook, () => _router.OnKey(KeyEvent.Tap, KeySource.Hotkey), _log);
        hotkey.Apply(settings.Activation.FallbackHotkey);
        // A changed activation.fallbackHotkey applies at once (Settings or settings.json), on the window's thread.
        _settingsService!.Changed += () => _popup.DispatcherQueue.TryEnqueue(() => hotkey.Apply(_settingsService.Current.Activation.FallbackHotkey));
        _tray = new TrayIcon(hook, Path.Combine(AppContext.BaseDirectory, "Assets", "Hotline.ico"),
            onToggle: _router.TogglePopup,
            onOpenSettings: () => _settingsHost?.Show(),
            onRestart: () => { _foreground?.Dispose(); _tray?.Dispose(); StopToolServers(); AppInstance.Restart(string.Empty); },
            onQuit: () =>
            {
                _foreground?.Dispose();
                _tray?.Dispose();
                // Both at once: a slow backend shutdown must not use up the time the MCP servers need (they're not in the job).
                try
                {
                    Task.Run(() => Task.WhenAll(
                        _toolHost is null ? Task.CompletedTask : _toolHost.DisposeAsync().AsTask(),
                        _backends is null ? Task.CompletedTask : _backends.DisposeAllAsync().AsTask())).Wait(TimeSpan.FromSeconds(3));
                }
                catch (Exception ex) { _log?.Error("shutdown cleanup failed", ex); } // still exit
                Exit();
            });

        _heartbeat = _popup.DispatcherQueue.CreateTimer();
        _heartbeat.Interval = TimeSpan.FromMinutes(30);
        _heartbeat.Tick += (_, _) => _log?.Info($"alive; working set {Environment.WorkingSet / (1024 * 1024)} MB");
        _heartbeat.Start();

        try { _router.OnActivation(ActivationRouter.Snapshot(_initialActivation, isFirstLaunch: true)); }
        catch (Exception ex) { _log.Error("initial activation handling failed", ex); }
    }

    private ValueTask StopForHandoffAsync(string id) => _backends?.InvalidateAsync(id) ?? ValueTask.CompletedTask;

    /// <summary>
    /// Restarts a connection's backend after its settings change, but never mid-answer: while an answer streams the
    /// restart waits until it finishes (changes apply to the next message).
    /// </summary>
    private ValueTask InvalidateBackend(string id)
    {
        if (_presenter?.IsBusy == true) { lock (_pendingInvalidations) _pendingInvalidations.Add(id); return ValueTask.CompletedTask; }
        return _backends?.InvalidateAsync(id) ?? ValueTask.CompletedTask;
    }

    private async Task FlushInvalidationsAsync()
    {
        string[] ids;
        lock (_pendingInvalidations) { ids = [.. _pendingInvalidations]; _pendingInvalidations.Clear(); }
        foreach (var id in ids)
        {
            try { if (_backends is not null) await _backends.InvalidateAsync(id); }
            catch (Exception ex) { _log?.Error($"restarting backend {id} failed", ex); }
        }
    }

    private async Task LogStartupStateAsync()
    {
        var state = await StartupRegistration.GetStateAsync();
        _log?.Info($"start with Windows: {state?.ToString() ?? "n/a"}");
    }
}
