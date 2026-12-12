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
    // A check, and the panel showing it started under: one that a hide cancelled no longer counts as running.
    private readonly Dictionary<string, (Task Task, CancellationToken Visible)> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _answers = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource _visible = new();

    public UsageStore Store => store;

    /// <summary>Whether the usage item is on the bar (a row or the ⋯ menu). Off it, the meter does nothing at all: it keeps no
    /// readings and runs no checks, so nobody pays for a meter they can't see. Null: always on.</summary>
    public Func<bool>? Placed { get; init; }

    public bool Active => Placed?.Invoke() ?? true;

    /// <summary>Where a failed check is noted: the connection and the reason, never a CLI's arguments or output.</summary>
    public Action<string>? Log { get; init; }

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

    /// <summary>A turn reported limits: kept even when it then failed or was stopped (a refused turn's limits matter most).</summary>
    public void OnLimits(string connectionId, UsageReading limits)
    {
        if (!Active) return;
        store.Put(connectionId, limits);
        Changed?.Invoke(connectionId);
    }

    /// <summary>An answer finished: keep the limits it reported; count agy answers for the every-fifth check.</summary>
    public void OnAnswer(string connectionId, UsageReading? limits)
    {
        if (!Active) return;
        if (limits is not null) OnLimits(connectionId, limits);
        if (typeOf(connectionId) != BackendType.Antigravity) return;
        int count;
        lock (_gate) count = _answers[connectionId] = _answers.GetValueOrDefault(connectionId) + 1;
        if (count % AgyAnswersPerCheck == 0 && panelVisible()) _ = RefreshAsync(connectionId, force: false, CancellationToken.None);
    }

    /// <summary>
    /// The meter was opened (<paramref name="force"/> false: only when automatic checks are on and the reading is missing
    /// or old) or Refresh was pressed (<paramref name="force"/> true). Nothing runs while the panel is hidden: there is nowhere to show the result. Never throws; a failure is kept with the reading.
    /// </summary>
    public Task RefreshAsync(string connectionId, bool force, CancellationToken ct)
    {
        if (!Active || !panelVisible() || !force && (!autoChecks() || !store.IsStale(connectionId))) return Task.CompletedTask;
        lock (_gate)
        {
            if (_inflight.TryGetValue(connectionId, out var running) && !running.Visible.IsCancellationRequested) return running.Task;
            if (probeFor(connectionId) is not { } probe) return Task.CompletedTask;
            var visible = _visible.Token;
            var check = CheckAsync(connectionId, probe, visible, ct);
            _inflight[connectionId] = (check, visible);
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
        lock (_gate) return Task.WhenAll(_inflight.Values.Select(v => v.Task).ToArray());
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
            catch (UsageProbeException ex)
            {
                store.Failed(connectionId, ex.Message);
                Log?.Invoke($"usage check {connectionId} failed: {ex.Message}");
            }
            catch (Exception ex)
            {
                store.Failed(connectionId, Strings.Usage_CheckFailed);
                Log?.Invoke($"usage check {connectionId} failed: {ex.GetType().Name}"); // never the message: it may hold CLI output
            }
            Changed?.Invoke(connectionId);
        }
        finally
        {
            lock (_gate)
                if (_inflight.TryGetValue(connectionId, out var mine) && mine.Visible == visible) _inflight.Remove(connectionId); // not a newer check's
        }
    }
}
