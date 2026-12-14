using Hotline.App.Chat;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Plugins;
using Hotline.Core.Settings;
using Hotline.Core.Tools;

namespace Hotline.App;

internal sealed class ChatServices
{
    private volatile bool _panelShown; // the usage meter checks nothing while the panel is hidden

    public BackendCache Backends { get; }
    public HistoryStore? History { get; }
    public ChatController Chat { get; }
    public PluginSession Plugins { get; }
    public LocalServers LocalServers { get; }
    public string ScratchDirectory { get; }

    public ChatServices(string dataDir, string privateDir, string home, PopupWindow popup, SettingsService settingsService,
        PromptLibrary prompts, ISecretStore secrets, KillOnCloseJob job, FileLog log, Func<MemoryStore, HotlineToolHost> createTools)
    {
        LocalServers = new LocalServers(LocalServers.CreateHttpClient(), secrets);
        var settings = settingsService.Current;
        // Chat-only CLI chats run in folders named "Hotline": Claude Code and Codex list sessions by folder, agy names its
        // project after it (Plan 9). The older folders held only the agent file and temporary attachments.
        foreach (var old in new[] { "agy-workspace", "claude-workspace" })
            try { if (Directory.Exists(Path.Combine(privateDir, old))) Directory.Delete(Path.Combine(privateDir, old), recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error($"could not remove the old {old} folder", ex); }
        // CLI chats run in the home folder; their scratch files (agy's agent and attachments, Codex images, handoff
        // files) live in ~/.hotline/scratch. Earlier versions' folders under the package's LocalState stay: chats begun
        // there still resume there.
        var scratchDir = Path.Combine(dataDir, "scratch");
        ScratchDirectory = scratchDir;
        var pluginsDir = Path.Combine(dataDir, "plugins");
        Plugins = new PluginSession(pluginsDir, settingsService.EnabledPlugins);
        settingsService.EnabledPluginsChanged += () => Plugins.SetEnabled(settingsService.EnabledPlugins);
        var agyWorkspace = new AgyWorkspace(Path.Combine(scratchDir, "agy", "Hotline"), TimeProvider.System);
        try { agyWorkspace.PruneAttachments(TimeSpan.FromDays(1)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error("attachment prune failed", ex); }
        try { Hotline.Core.Backends.Codex.CodexBackend.PruneScratch(Path.Combine(scratchDir, "codex", "Hotline"), TimeSpan.FromDays(1), DateTime.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error("codex scratch prune failed", ex); }
        var memory = new MemoryStore(Path.Combine(dataDir, "memory.md"));
        try { memory.EnsureFile(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error("memory.md setup failed", ex); }
        var tools = createTools(memory);
        var deps = new BackendDeps(new SystemLineProcessFactory(job), agyWorkspace, log, File.Exists,
            Environment.GetEnvironmentVariable("LOCALAPPDATA"), Environment.GetEnvironmentVariable("PATH"),
            p => prompts.ReadForChat(p.Prompt, settings.Chat.DefaultPrompt, settings.Chat.Memory ? memory : null),
            home, secrets, BackendFactory.CreateApiHttpClient(), tools,
            new Hotline.Core.Backends.Agy.AgyProjects(Hotline.Core.Backends.Agy.AgyProjects.DirectoryFor(home), Path.Combine(privateDir, "agy", "Hotline")),
            Path.Combine(scratchDir, "codex", "Hotline"), () => popup.UsagePlaced);
        Backends = new BackendCache(() => settings.Chat.Connections, p => BackendFactory.Create(p, deps));
        HistoryStore? history = null;
        if (settings.Chat.SaveHistory)
        {
            history = new HistoryStore(Path.Combine(dataDir, "history"), TimeProvider.System);
            try { history.Prune(settings.Chat.HistoryRetentionDays); } catch (IOException ex) { log.Error("history prune failed", ex); }
        }
        // The usage meter: limits from answers, and checks (no model turn) only while the panel shows (docs/configuration.md › Usage meter).
        ConnectionProfile? Profile(string id) => settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
        var usageMeter = new Hotline.Core.Usage.UsageMeter(new Hotline.Core.Usage.UsageStore(() => DateTimeOffset.UtcNow),
            id => Profile(id) is { } p ? Hotline.Core.Usage.UsageProbes.Create(p, deps) : null, id => Profile(id)?.Type,
            () => settings.Chat.UsageMeter, () => _panelShown, () => DateTimeOffset.UtcNow) { Log = log.Info, Placed = () => popup.UsagePlaced };
        popup.Shown += () => _panelShown = true;
        popup.Hidden += () => { _panelShown = false; usageMeter.PanelHidden(); };
        History = history;
        // CLI chats live in the CLI's own history; Hotline keeps the messages too only for API/local connections or when asked.
        Chat = new ChatController(Backends.Get, history, TimeProvider.System, log,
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
    }

    public static ModelCatalog CreateModelCatalog(KillOnCloseJob job, ISecretStore secrets) =>
        new ModelCatalog(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) }, secrets, (p, ct) =>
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
}
