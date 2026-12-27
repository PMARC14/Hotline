using Hotline.Core.Backends.Agy;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;

namespace Hotline.Core.Backends;

public sealed record BackendDeps(
    ILineProcessFactory Processes, AgyWorkspace AgyWorkspace, FileLog Log,
    Func<string, bool> FileExists, string? LocalAppData, string? PathEnv,
    Func<ConnectionProfile, string> SystemPrompt, string HomeDirectory,
    ISecretStore? Secrets = null, HttpClient? Http = null, Tools.IToolHost? ToolHost = null, AgyProjects? AgyProjects = null,
    string? CodexWorkspace = null, Func<bool>? ReadUsageLimits = null);

public static class BackendFactory
{
    public static bool IsAvailable(BackendType type) => Enum.IsDefined(type);

    private static readonly Lazy<HttpClient> SharedHttp = new(CreateApiHttpClient);

    /// <summary>
    /// For key-carrying API calls: never follows redirects (a redirect could carry the key header to another host),
    /// and no overall time limit (long, thinking-heavy answers stream for many minutes; Stop cancels).
    /// </summary>
    public static HttpClient CreateApiHttpClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan };
    private static HttpClient Http(BackendDeps deps) => deps.Http ?? SharedHttp.Value;
    private static ISecretStore Secrets(BackendDeps deps) => deps.Secrets ?? new InMemorySecretStore();

    /// <summary>Creates the backend for a profile, or null if the type is unavailable.</summary>
    public static IChatBackend? Create(ConnectionProfile p, BackendDeps deps) => p.Type switch
    {
        BackendType.Antigravity => new AgyBackend(p,
            () => AgyLocator.Find(p.CliPath, deps.FileExists, deps.LocalAppData, deps.PathEnv),
            deps.AgyWorkspace, deps.Processes, deps.Log, deps.SystemPrompt, deps.HomeDirectory, deps.AgyProjects),
        BackendType.ClaudeCode => new ClaudeCode.ClaudeCodeBackend(p,
            () => ClaudeCode.ClaudeLocator.Find(p.CliPath, deps.FileExists, deps.HomeDirectory, deps.PathEnv),
            deps.Processes, deps.Log, deps.SystemPrompt, deps.HomeDirectory),
        BackendType.Codex => new Codex.CodexBackend(p,
            () => Codex.CodexLocator.Find(p.CliPath, deps.FileExists, deps.PathEnv,
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64"),
            deps.CodexWorkspace ?? Path.Combine(Path.GetTempPath(), "hotline-codex", "Hotline"), deps.Processes, deps.Log, deps.SystemPrompt, deps.HomeDirectory,
            readLimits: deps.ReadUsageLimits),
        _ => Create(p, Http(deps), Secrets(deps), deps.SystemPrompt, deps.Log, deps.ToolHost),
    };

    /// <summary>Creates an API or local backend without dependencies for process-based connections.</summary>
    public static IChatBackend? Create(ConnectionProfile p, HttpClient http, ISecretStore secrets,
        Func<ConnectionProfile, string> systemPrompt, FileLog log, Tools.IToolHost? toolHost = null)
    {
        if (ConnectionTypes.Of(p.Type).Has(ConnectionField.Endpoint)
            && Uri.TryCreate(Api.ApiCommon.Endpoint(p), UriKind.Absolute, out var endpoint))
            http = LocalServers.HttpForEndpoint(endpoint, http);

        return p.Type switch
        {
            BackendType.OpenAiCompatible or BackendType.Local => new Api.OpenAiBackend(p, http, secrets, systemPrompt, log, toolHost),
            BackendType.Anthropic => new Api.AnthropicBackend(p, http, secrets, systemPrompt, log, toolHost),
            BackendType.Gemini => new Api.GeminiBackend(p, http, secrets, systemPrompt, log, toolHost),
            _ => null,
        };
    }
}

/// <summary>One live backend instance per profile id (backends like agy hold a running process).</summary>
public sealed class BackendCache(Func<IReadOnlyList<ConnectionProfile>> profiles, Func<ConnectionProfile, IChatBackend?> create)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, IChatBackend?> _instances = new(StringComparer.OrdinalIgnoreCase);

    public IChatBackend? Get(string id)
    {
        lock (_gate)
        {
            if (_instances.TryGetValue(id, out var existing)) return existing;
            var profile = profiles().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (profile is null) return null;
            return _instances[profile.Id] = create(profile);
        }
    }

    /// <summary>Drops the live instance for a connection (after its settings change); the next Get recreates it.</summary>
    public async ValueTask InvalidateAsync(string id)
    {
        IChatBackend? backend;
        lock (_gate)
            if (!_instances.Remove(id, out backend) || backend is null) return;
        await backend.DisposeAsync();
    }

    /// <summary>
    /// Stops the CLI processes a hidden panel keeps waiting. Only connections whose CLI keeps the conversation: the next
    /// message resumes it there. Without a kept conversation, a restart would replay the chat without its files.
    /// </summary>
    public async ValueTask StopIdleClisAsync()
    {
        List<IChatBackend> idle = [];
        lock (_gate)
            foreach (var p in profiles().Where(p => p.KeepCliSessions))
                if (_instances.TryGetValue(p.Id, out var live) && live is ICliSessionBackend && _instances.Remove(p.Id)) idle.Add(live);
        foreach (var b in idle) await b.DisposeAsync();
    }

    public async ValueTask DisposeAllAsync()
    {
        List<IChatBackend> live;
        lock (_gate)
        {
            live = _instances.Values.OfType<IChatBackend>().ToList();
            _instances.Clear();
        }
        foreach (var b in live) await b.DisposeAsync();
    }
}
