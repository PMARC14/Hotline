using Hotline.App.Chat;
using Hotline.App.Interop;
using Hotline.App.Settings;
using Hotline.Core.Activation;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Hotline.App;

public partial class App : Application
{
    private readonly AppActivationArguments _initialActivation;
    private FileLog? _log;
    private ForegroundWindowTracker? _foreground;
    private PopupWindow? _popup;
    private TrayIcon? _tray;
    private ChatPresenter? _presenter;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _heartbeat;
    private ProviderBar? _providerBar;
    private SettingsService? _settingsService;
    private PromptLibrary? _prompts;
    private ModelCatalog? _models;
    private ISecretStore? _secrets;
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

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var (dataDir, privateDir, store, state, upgrade) = LoadConfiguration();
        var settings = _settingsService!.Current;
        var log = _log!;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var job = new KillOnCloseJob(message => log.Error(message)); // lives as long as the app: closing it kills every CLI
        _foreground = new ForegroundWindowTracker(log, job.Owns);
        _popup = new PopupWindow(settings.Window, settings.Window.GrowMode, new PopupToggleGuard(TimeProvider.System, TimeSpan.FromMilliseconds(300)), log, showDebugStatus: log.Verbose, _foreground, state);
        var activation = new DesktopActivation(_popup, _settingsService, log);
        _popup.IsOurProcess = job.Owns;

        var services = new ChatServices(dataDir, privateDir, home, _popup, _settingsService, _prompts!, _secrets!, job, log,
            memory => CreateChatToolHost(dataDir, job, state, memory, settings));
        var backends = new BackendLifetime(services.Backends, () => _presenter?.IsBusy == true, log);
        InitializeChatPanel(dataDir, store, state, settings, services, backends);
        _models = ChatServices.CreateModelCatalog(job, _secrets!);
        InitializeProviderBar(services.Chat, backends, services.LocalServers);
        backends.WatchChanges(services.Chat, _settingsService, _presenter!, _providerBar!);
        backends.WatchIdle(_popup, _presenter!, () => settings.Chat.CliIdleMinutes);

        var selfTests = new SelfTestLinks(_presenter!, () => _settingsHost, () => _toolHost, () => _odrPath, DataDirectory, log);
        activation.ConnectPresenter(_presenter!, selfTests);
        InitializeSettingsWindow(dataDir, store, state, upgrade, settings, backends, services.Plugins);
        activation.ConnectSettings(_settingsHost!);
        WatchConfiguration(dataDir, store, settings, services.Chat, backends);

        activation.WatchRedirectedLaunches();
        InitializeSounds();
        var hook = activation.RegisterWindowInput();
        CreateTray(hook, activation, backends);
        StartHeartbeat();
        activation.HandleInitialLaunch(_initialActivation);
    }

    private void InitializeChatPanel(string dataDir, SettingsStore store, StateStore state, HotlineSettings settings,
        ChatServices services, BackendLifetime backends)
    {
        var chat = services.Chat;
        _presenter = new ChatPresenter(_popup!, chat, new AttachmentTray(new AttachmentLimits()), settings, store, _log!, dataDir, state, services.Plugins, services.LocalServers)
        {
            UpdateSettings = change => _settingsService!.Update(change, UpdateSource.Automatic),
        };
        _settingsService!.EnabledPluginsChanged += _presenter.RefreshPlugins;
        _popup!.BeforeShow = foreground =>
        {
            if (Interop.SelectionReader.Read(foreground, _settingsService!.Current.Chat.AttachSelection, _log!) is { } selection)
                _presenter.AttachSelection(selection.Text, selection.App);
        };
        if (services.History is { } history)
        {
            _presenter.RecentChats = count => history.Recent(count);
            _presenter.History = history;
        }
        _presenter.ContinueIn = new Chat.ContinueIn(chat, settings, Path.Combine(services.ScratchDirectory, "handoff"), backends.StopForHandoffAsync, _log!, _secrets!,
            new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) }, m => _presenter.Notice(m, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational));
        try { _presenter.Initialize(); }
        catch (Exception ex) { _log!.Error("chat panel failed to initialize", ex); }
    }

    private void InitializeProviderBar(ChatController chat, BackendLifetime backends, LocalServers localServers)
    {
        _providerBar = new ProviderBar(_popup!, _settingsService!, chat, backends.InvalidateBackend, _models!, _prompts!, _presenter!.Notice, _log!);
        chat.Event += e => { if (e is ConversationResumed) _providerBar.Refresh(); }; // a CLI chat brings its connection back
        try { _providerBar.Initialize(); } catch (Exception ex) { _log!.Error("provider bar failed to initialize", ex); }
        var chooser = new Chat.ConnectionChooser(_popup!, _presenter!.Notices, _settingsService!, _providerBar.Select,
            id => { _popup!.HidePopup(); _settingsHost?.Show("Connections", id); }, localServers, _secrets!, _log!);
        chooser.Initialize();
        _presenter.ConnectionMissing = chooser.Show;
    }

    private void InitializeSounds()
    {
        // Open/close sounds (off by default); Hotline's own sound is put in ~/.hotline/sounds for the pickers.
        var soundsDir = Interop.SoundPlayer.Directory(DataDirectory);
        try { Hotline.Core.Windowing.Sounds.EnsureShipped(soundsDir, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", Hotline.Core.Windowing.Sounds.ShippedFile))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log!.Error("could not set up the sounds folder", ex); }
        _popup!.PlayOpenClose = open => Interop.SoundPlayer.Play(open ? _settingsService!.Current.Window.OpenSound : _settingsService!.Current.Window.CloseSound, soundsDir, _log!);
        void PreloadSounds() => Interop.SoundPlayer.Preload([_settingsService!.Current.Window.OpenSound, _settingsService.Current.Window.CloseSound], soundsDir, _log!);
        PreloadSounds();
        _settingsService!.Changed += () => _popup!.DispatcherQueue.TryEnqueue(PreloadSounds);
    }

    private void CreateTray(WindowMessageHook hook, DesktopActivation activation, BackendLifetime backends)
    {
        _tray = new TrayIcon(hook, Path.Combine(AppContext.BaseDirectory, "Assets", "Hotline.ico"),
            onToggle: activation.TogglePopup,
            onOpenSettings: () => _settingsHost?.Show(),
            onRestart: () => { _foreground?.Dispose(); _tray?.Dispose(); backends.StopToolServers(_toolHost); AppInstance.Restart(string.Empty); },
            onQuit: () =>
            {
                _foreground?.Dispose();
                _tray?.Dispose();
                backends.DisposeForQuit(_toolHost);
                Exit();
            });
    }

    private void StartHeartbeat()
    {
        _heartbeat = _popup!.DispatcherQueue.CreateTimer();
        _heartbeat.Interval = TimeSpan.FromMinutes(30);
        _heartbeat.Tick += (_, _) => _log?.Info($"alive; working set {Environment.WorkingSet / (1024 * 1024)} MB");
        _heartbeat.Start();
    }
}
