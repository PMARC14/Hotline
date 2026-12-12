using Hotline.Core.Text.Localization;

namespace Hotline.Core.Plugins;

/// <summary>The panel's plugin readings and last errors, shared across connections for this app session.</summary>
public sealed class PluginSession(Func<IReadOnlyList<PluginEntry>> enabled, Func<DateTimeOffset>? now = null,
    Func<PluginEntry, CancellationToken, Task<MeterAnswer>>? readMeters = null,
    Func<PluginEntry, CancellationToken, Task<TextAnswer>>? readText = null)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, MeterState> _meters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _errors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private readonly Func<PluginEntry, CancellationToken, Task<MeterAnswer>> _readMeters = readMeters ??
        ((p, ct) => PluginHost.MetersAsync(p.Manifest!, p.Folder, Timeout, ct));
    private readonly Func<PluginEntry, CancellationToken, Task<TextAnswer>> _readText = readText ??
        ((p, ct) => PluginHost.TextAsync(p.Manifest!, p.Folder, Timeout, ct));

    private sealed record MeterState(DateTimeOffset StartedAt, bool Running, MeterAnswer? Answer);

    private IEnumerable<PluginEntry> MeterPlugins() => enabled().Where(p => p.Manifest?.Provides("meters") == true);

    public bool HasMeters => MeterPlugins().Any();

    public IReadOnlyList<(PluginEntry Plugin, MeterAnswer? Answer)> Meters()
    {
        var plugins = MeterPlugins().ToArray();
        lock (_gate) return plugins.Select(p => (p, _meters.GetValueOrDefault(p.Id)?.Answer)).ToArray();
    }

    public IReadOnlyList<PluginEntry> TextChoices() => enabled().Where(p => p.Manifest?.Provides(PluginManifest.TextCapability) == true)
        .OrderBy(p => p.Manifest!.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToArray();

    public async Task<TextAnswer?> RequestTextAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var plugin = enabled().FirstOrDefault(p => string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase));
        if (plugin is null) return null;
        if (plugin.Problem is { } problem) return new TextAnswer.Failure(new(PluginErrorKind.LaunchFailed, problem));
        if (plugin.Manifest?.Provides(PluginManifest.TextCapability) != true) return null;
        var answer = await _readText(plugin, ct).ConfigureAwait(false);
        if (answer is TextAnswer.Failure failure)
            lock (_gate) _errors[id] = failure.Error.Message;
        return answer;
    }

    public string? LastError(string id)
    {
        lock (_gate) return _errors.GetValueOrDefault(id);
    }

    public Task RefreshMetersAsync(CancellationToken ct) => Task.WhenAll(MeterPlugins().Select(p => RefreshMeterAsync(p, ct)));

    private async Task RefreshMeterAsync(PluginEntry plugin, CancellationToken ct)
    {
        MeterAnswer? answer = null;
        lock (_gate)
        {
            if (ct.IsCancellationRequested) return;
            var now = _now();
            var prior = _meters.GetValueOrDefault(plugin.Id);
            var minimum = TimeSpan.FromSeconds(Math.Max(PluginManifest.MinRefreshSeconds, plugin.Manifest!.RefreshSeconds));
            if (prior is not null && (prior.Running || now - prior.StartedAt < minimum)) return;
            _meters[plugin.Id] = new(now, true, prior?.Answer);
        }
        try { answer = await _readMeters(plugin, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
            {
                var attempt = _meters[plugin.Id];
                _meters[plugin.Id] = attempt with { Running = false };
                if (!ct.IsCancellationRequested && answer is not null)
                {
                    _meters[plugin.Id] = attempt with { Running = false, Answer = answer };
                    if (answer.Problem is { } error) _errors[plugin.Id] = error;
                }
            }
        }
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
