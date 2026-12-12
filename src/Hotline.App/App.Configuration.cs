using System.Diagnostics;
using Hotline.App.Chat;
using Hotline.App.Settings;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Files;
using Hotline.Core.Plugins;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Hotline.Core.Upgrade;
using Hotline.WindowsInterop;

namespace Hotline.App;

public partial class App
{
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

    private (string DataDir, string PrivateDir, SettingsStore Store, StateStore State, UpgradeResult Upgrade) LoadConfiguration()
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
        return (dataDir, privateDir, store, state, upgrade);
    }

    private void InitializeSettingsWindow(string dataDir, SettingsStore store, StateStore state, UpgradeResult upgrade,
        HotlineSettings settings, BackendLifetime backends, PluginSession plugins)
    {
        _settingsHost = new SettingsHost(() => new SettingsWindow(_settingsService!, _secrets!, _models!, backends.InvalidateBackend,
            _prompts!, store.FilePath, Path.Combine(dataDir, "logs"), _log!, _toolHost, Path.Combine(dataDir, "mcp.json"), _odrPath,
            () => BarRoom(settings.Window), state, plugins), _log!);
        _presenter!.SettingsRequested += () => { _popup!.HidePopup(); _settingsHost.Show(); };
        void ShowUpgradeOnce()
        {
            _popup!.Shown -= ShowUpgradeOnce;
            if (state.IsShown(ShownFlag.UpgradeNotice)) return;
            if (!upgrade.Changed && upgrade.Failed.Count == 0 && state.GetUpgrade() is null) return;
            var lines = new List<string> { Strings.Upgrade_Notice };
            if (upgrade.Reset.Count > 0) lines.Add(L.F(Strings.Upgrade_Reset, string.Join(", ", upgrade.Reset)));
            var backup = upgrade.Changed ? upgrade.Backup : state.GetUpgrade()?.Backup;
            lines.Add(backup is null ? Strings.Upgrade_NoBackup : L.F(Strings.Upgrade_Backup, backup));
            if (upgrade.Failed.Count > 0) lines.Add(L.F(Strings.Upgrade_Retry, string.Join(", ", upgrade.Failed)));
            _presenter!.Notices.ShowTagged("upgrade", Strings.Guide_Upgrade_Title, string.Join("\n", lines),
                Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational, closable: true);
            state.MarkShown(ShownFlag.UpgradeNotice);
        }
        _popup!.Shown += ShowUpgradeOnce;
    }

    private void WatchConfiguration(string dataDir, SettingsStore store, HotlineSettings settings, ChatController chat, BackendLifetime backends)
    {
        ApplyToolbarFile(dataDir);
        ReportSettingsProblems(store);
        WatchSettingsFile(store);
        _settingsService!.ConnectionsChanged += ids =>
        {
            foreach (var id in ids) _ = backends.InvalidateBackend(id).AsTask();
            if (settings.Chat.Connections.All(b => !string.Equals(b.Id, chat.BackendId, StringComparison.OrdinalIgnoreCase))) chat.BackendId = settings.Chat.DefaultBackend;
        };
        SystemTheme.Changed += () => _popup!.DispatcherQueue.TryEnqueue(() =>
        {
            try { _popup!.ApplyAppearance(); _presenter!.ApplyAppearance(); } // Windows switched light/dark
            catch (Exception ex) { _log!.Error("applying the Windows theme failed", ex); }
        });
        _settingsService!.Changed += () =>
        {
            try
            {
                // First run: a default chosen in Settings › Connections or settings.json connects the panel too. The
                // panel's connection removed (Settings or its file): move to the default, not a blank picker.
                if ((string.IsNullOrEmpty(chat.BackendId) || settings.Chat.Connections.All(b => !string.Equals(b.Id, chat.BackendId, StringComparison.OrdinalIgnoreCase)))
                    && settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, settings.Chat.DefaultBackend, StringComparison.OrdinalIgnoreCase)) is { } def)
                    chat.BackendId = def.Id;
                _log!.Verbose = IsDebugBuild || settings.Diagnostics.VerboseLogging;
                _popup!.GrowMode = settings.Window.GrowMode;
                _popup!.ApplyAppearance();
                _presenter!.ApplyAppearance();
                _providerBar!.Refresh();
            }
            catch (Exception ex) { _log!.Error("applying settings failed", ex); }
        };
    }

    private async Task LogStartupStateAsync()
    {
        var state = await StartupRegistration.GetStateAsync();
        _log?.Info($"start with Windows: {state?.ToString() ?? "n/a"}");
    }
}
