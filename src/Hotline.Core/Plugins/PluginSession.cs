using Hotline.Core.Text.Localization;

namespace Hotline.Core.Plugins;

public sealed record PluginTextResult(TextAnswer? Answer, PluginEntry? Plugin);

/// <summary>The panel's plugin readings and last errors, shared across connections for this app session.</summary>
public sealed class PluginSession
{
    private const string MetersCapability = PluginManifest.MetersCapability, TextCapability = PluginManifest.TextCapability;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly Lock _gate = new();
    private readonly Lock _discoveryGate = new();
    private readonly Dictionary<string, MeterAttempt> _meterAttempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MeterAnswer> _meterAnswers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _errors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Request> _requests = [];
    private readonly Func<IReadOnlySet<string>?, IReadOnlyList<PluginEntry>> _discover;
    private readonly TimeProvider _clock;
    private readonly Func<PluginEntry, CancellationToken, Task<MeterAnswer>> _readMeters;
    private readonly Func<PluginEntry, CancellationToken, Task<TextAnswer>> _readText;
    private Dictionary<string, PluginEntry> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string>? _enabled;

    public PluginSession(string directory, IReadOnlyList<string> enabled)
        : this(ids => PluginCatalog.Find(directory, ids), TimeProvider.System,
            (p, ct) => PluginHost.MetersAsync(p.Manifest!, p.Folder, Timeout, ct),
            (p, ct) => PluginHost.TextAsync(p.Manifest!, p.Folder, Timeout, ct)) => SetEnabled(enabled);

    internal PluginSession(Func<IReadOnlyList<PluginEntry>> discover, TimeProvider? clock = null,
        Func<PluginEntry, CancellationToken, Task<MeterAnswer>>? readMeters = null,
        Func<PluginEntry, CancellationToken, Task<TextAnswer>>? readText = null)
        : this(ids => discover().Where(p => ids is null || ids.Contains(p.Id)).ToArray(), clock ?? TimeProvider.System,
            readMeters ?? ((p, ct) => PluginHost.MetersAsync(p.Manifest!, p.Folder, Timeout, ct)),
            readText ?? ((p, ct) => PluginHost.TextAsync(p.Manifest!, p.Folder, Timeout, ct))) { }

    private PluginSession(Func<IReadOnlySet<string>?, IReadOnlyList<PluginEntry>> discover, TimeProvider clock,
        Func<PluginEntry, CancellationToken, Task<MeterAnswer>> readMeters,
        Func<PluginEntry, CancellationToken, Task<TextAnswer>> readText)
    {
        _discover = discover;
        _clock = clock;
        _readMeters = readMeters;
        _readText = readText;
    }

    private sealed record MeterAttempt(long StartedAt, bool Running);

    private sealed class Request(PluginEntry plugin, CancellationToken caller) : IDisposable
    {
        private readonly CancellationTokenSource _source = CancellationTokenSource.CreateLinkedTokenSource(caller);
        public PluginEntry Plugin => plugin;
        public CancellationToken Token => _source.Token;
        public Task Cancellation { get; private set; } = Task.CompletedTask;
        public void Cancel() => Cancellation = _source.IsCancellationRequested ? Cancellation : _source.CancelAsync();
        public void Dispose() => _source.Dispose();
    }

    /// <summary>Publishes the saved IDs from Settings and cancels requests whose permission was revoked.</summary>
    public void SetEnabled(IReadOnlyList<string> enabled)
    {
        lock (_gate)
        {
            var ids = enabled.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _enabled = ids;
            foreach (var entry in _plugins.Values.Where(p => !ids.Contains(p.Id)).ToArray())
            {
                Invalidate(entry);
                _plugins.Remove(entry.Id);
            }
        }
    }

    public Task DiscoverAsync(CancellationToken ct) => Task.Run(() => Discover(ct), ct);

    private void Discover(CancellationToken ct)
    {
        lock (_discoveryGate)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                IReadOnlySet<string>? enabled;
                lock (_gate) enabled = _enabled;
                var found = _discover(enabled).ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
                lock (_gate)
                {
                    ct.ThrowIfCancellationRequested();
                    if (enabled != _enabled) continue;
                    foreach (var prior in _plugins.Values)
                    {
                        if (found.TryGetValue(prior.Id, out var entry) && SameIdentity(prior, entry))
                            found[prior.Id] = prior;
                        else Invalidate(prior);
                    }
                    _plugins = found;
                    return;
                }
            }
        }
    }

    private static bool SameIdentity(PluginEntry prior, PluginEntry current) =>
        string.Equals(prior.Folder, current.Folder, StringComparison.OrdinalIgnoreCase) && prior.Problem == current.Problem &&
        (prior.Manifest is { } before && current.Manifest is { } after
            ? before.Name == after.Name && before.RefreshSeconds == after.RefreshSeconds && before.SameCommandAndCapabilities(after)
            : prior.Manifest is null && current.Manifest is null);

    private void Invalidate(PluginEntry plugin)
    {
        _meterAnswers.Remove(plugin.Id);
        _errors.Remove(plugin.Id);
        foreach (var request in _requests.Where(r => ReferenceEquals(r.Plugin, plugin))) request.Cancel();
    }

    public bool IsCurrent(PluginEntry plugin)
    {
        lock (_gate) return ReferenceEquals(_plugins.GetValueOrDefault(plugin.Id), plugin);
    }

    public string? LastError(PluginEntry plugin)
    {
        lock (_gate)
            return _plugins.TryGetValue(plugin.Id, out var current) && SameIdentity(current, plugin)
                ? _errors.GetValueOrDefault(plugin.Id) : null;
    }

    private IEnumerable<PluginEntry> MeterPlugins() => _plugins.Values.Where(p => p.Manifest?.Provides(MetersCapability) == true);

    public bool HasMeters
    {
        get { lock (_gate) return MeterPlugins().Any(); }
    }

    public IReadOnlyList<(PluginEntry Plugin, MeterAnswer? Answer)> Meters()
    {
        lock (_gate) return MeterPlugins().Select(p => (p, _meterAnswers.GetValueOrDefault(p.Id))).ToArray();
    }

    public IReadOnlyList<PluginEntry> TextChoices()
    {
        lock (_gate) return _plugins.Values.Where(p => p.Manifest?.Provides(TextCapability) == true)
            .OrderBy(p => p.Manifest!.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public Task<PluginTextResult?> RequestTextAsync(string id, CancellationToken ct) => Task.Run(async () =>
    {
        Discover(ct);
        Request request;
        lock (_gate)
        {
            var plugin = _plugins.GetValueOrDefault(id);
            if (plugin?.Problem is { } problem)
                return new PluginTextResult(new TextAnswer.Failure(new(PluginErrorKind.LaunchFailed, problem)), plugin);
            if (plugin?.Manifest?.Provides(TextCapability) != true) return new PluginTextResult(null, null);
            request = new Request(plugin, ct);
            _requests.Add(request);
        }
        var answer = await ReadAsync(request, _readText, answer =>
        {
            if (answer is TextAnswer.Failure failure) _errors[id] = failure.Error.Message;
            else _errors.Remove(id);
        }).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return answer is null ? null : new PluginTextResult(answer, request.Plugin);
    }, ct);

    public Task RefreshMetersAsync(CancellationToken ct) => Task.Run(async () =>
    {
        Discover(ct);
        PluginEntry[] plugins;
        lock (_gate) plugins = MeterPlugins().ToArray();
        await Task.WhenAll(plugins.Select(p => RefreshMeterAsync(p, ct))).ConfigureAwait(false);
    }, ct);

    private async Task RefreshMeterAsync(PluginEntry plugin, CancellationToken ct)
    {
        Request request;
        lock (_gate)
        {
            if (ct.IsCancellationRequested || !IsCurrent(plugin)) return;
            var now = _clock.GetTimestamp();
            var minimum = TimeSpan.FromSeconds(Math.Max(PluginManifest.MinRefreshSeconds, plugin.Manifest!.RefreshSeconds));
            if (_meterAttempts.TryGetValue(plugin.Id, out var prior) &&
                (prior.Running || _clock.GetElapsedTime(prior.StartedAt, now) < minimum)) return;
            _meterAttempts[plugin.Id] = new(now, true);
            request = new Request(plugin, ct);
            _requests.Add(request);
        }
        try
        {
            await ReadAsync(request, _readMeters, answer =>
            {
                _meterAnswers[plugin.Id] = answer;
                if (answer.Problem is { } error) _errors[plugin.Id] = error;
                else _errors.Remove(plugin.Id);
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) _meterAttempts[plugin.Id] = _meterAttempts[plugin.Id] with { Running = false };
        }
    }

    private async Task<T?> ReadAsync<T>(Request request, Func<PluginEntry, CancellationToken, Task<T>> read, Action<T> accept)
        where T : class
    {
        using (request)
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(request.Token))
        {
            var watch = WatchWhileRunningAsync(stop.Token);
            try
            {
                request.Token.ThrowIfCancellationRequested();
                var answer = await read(request.Plugin, request.Token).ConfigureAwait(false);
                Discover(request.Token);
                lock (_gate)
                {
                    if (request.Token.IsCancellationRequested || !IsCurrent(request.Plugin)) return null;
                    accept(answer);
                    return answer;
                }
            }
            catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { return null; }
            finally
            {
                Task cancellation;
                lock (_gate)
                {
                    _requests.Remove(request);
                    cancellation = request.Cancellation;
                }
                await stop.CancelAsync().ConfigureAwait(false);
                await watch.ConfigureAwait(false);
                await cancellation.ConfigureAwait(false);
            }
        }
    }

    // Check for an edited or removed manifest while the process is still running, without watching linked folders.
    private async Task WatchWhileRunningAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                Discover(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public static string? MeterNotice(string name, MeterAnswer? answer) =>
        answer?.Problem is { } problem ? L.F(Strings.Plugin_ReadFailed, name, problem) : null;

    public static string? TextNotice(string id, TextAnswer? answer) => answer switch
    {
        TextAnswer.Success => null,
        TextAnswer.Failure failure => L.F(Strings.Plugin_ReadFailed, id, failure.Error.Message),
        _ => L.F(Strings.Plugin_TextUnavailable, id),
    };
}
