using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Usage;

/// <summary>Where a connection type's limits come from.</summary>
public enum UsageSource { None, Answers, AnswersAndChecks, ChecksOnly }

/// <summary>
/// The usage meter's rules. Answers bring limits for free (<see cref="OnAnswer"/>); a check (<see cref="IUsageProbe"/>,
/// no model turn) runs only when the meter is opened and its reading is missing or older than two minutes, when the person
/// asks (Refresh), or after every fifth agy answer while the panel shows. Never while the panel is hidden: hiding cancels
/// every check in flight. One check per connection at a time; its result goes to the connection that started it.
/// </summary>
public sealed class UsageMeter(UsageStore store, Func<string, IUsageProbe?> probeFor, Func<string, BackendType?> typeOf,
    Func<bool> autoChecks, Func<bool> panelVisible, Func<DateTimeOffset> now)
{
    public const int AgyAnswersPerCheck = 5;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Task> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _answers = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource _visible = new();

    public UsageStore Store => store;

    /// <summary>A connection's reading changed (or a check failed).</summary>
    public event Action<string>? Changed;

    public static UsageSource SourceOf(BackendType? type) => type switch
    {
        BackendType.ClaudeCode or BackendType.Codex => UsageSource.AnswersAndChecks,
        BackendType.Antigravity => UsageSource.ChecksOnly,
        BackendType.Anthropic or BackendType.OpenAiCompatible => UsageSource.Answers,
        _ => UsageSource.None,
    };

    /// <summary>Whether the bar item shows for this connection: never for local and Gemini; for API keys once their
    /// headers gave a reading; always for the CLIs.</summary>
    public bool Shows(string connectionId) => SourceOf(typeOf(connectionId)) switch
    {
        UsageSource.None => false,
        UsageSource.Answers => store.Get(connectionId)?.Reading is not null,
        _ => true,
    };

    /// <summary>An answer finished: keep the limits it reported; count agy answers for the every-fifth check.</summary>
    public void OnAnswer(string connectionId, UsageReading? limits)
    {
        if (limits is not null)
        {
            store.Put(connectionId, limits);
            Changed?.Invoke(connectionId);
        }
        if (typeOf(connectionId) != BackendType.Antigravity) return;
        int count;
        lock (_gate) count = _answers[connectionId] = _answers.GetValueOrDefault(connectionId) + 1;
        if (count % AgyAnswersPerCheck == 0 && panelVisible()) _ = RefreshAsync(connectionId, force: false, CancellationToken.None);
    }

    /// <summary>
    /// The meter was opened (<paramref name="force"/> false: only when automatic checks are on and the reading is missing
    /// or old) or Refresh was pressed (<paramref name="force"/> true). Never throws; a failure is kept with the reading.
    /// </summary>
    public Task RefreshAsync(string connectionId, bool force, CancellationToken ct)
    {
        if (!force && (!autoChecks() || !store.IsStale(connectionId))) return Task.CompletedTask;
        lock (_gate)
        {
            if (_inflight.TryGetValue(connectionId, out var running)) return running;
            if (probeFor(connectionId) is not { } probe) return Task.CompletedTask;
            var check = CheckAsync(connectionId, probe, _visible.Token, ct);
            _inflight[connectionId] = check;
            return check;
        }
    }

    /// <summary>The panel hid: every check in flight ends, and none of them stores anything.</summary>
    public void PanelHidden()
    {
        CancellationTokenSource old;
        lock (_gate)
        {
            old = _visible;
            _visible = new CancellationTokenSource();
        }
        old.Cancel();
    }

    /// <summary>Completes when no check is in flight (tests; and before the app exits).</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate) return Task.WhenAll(_inflight.Values.ToArray());
    }

    private async Task CheckAsync(string connectionId, IUsageProbe probe, CancellationToken visible, CancellationToken ct)
    {
        await Task.Yield(); // always registered in _inflight before it can finish
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(visible, ct);
            try
            {
                var reading = await probe.ReadAsync(linked.Token);
                if (linked.IsCancellationRequested) return; // hidden as it finished
                store.Put(connectionId, reading with { TakenAt = now() });
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { return; }
            catch (UsageProbeException ex) { store.Failed(connectionId, ex.Message); }
            catch (Exception) { store.Failed(connectionId, Strings.Usage_CheckFailed); }
            Changed?.Invoke(connectionId);
        }
        finally
        {
            lock (_gate) _inflight.Remove(connectionId);
        }
    }
}
