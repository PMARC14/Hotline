namespace Hotline.Core.Usage;

/// <summary>
/// The latest usage reading per connection id, in memory only. A failed check keeps the last reading and marks it out of
/// date; a reading counts as stale when missing or older than <see cref="MaxAge"/>.
/// </summary>
public sealed class UsageStore(Func<DateTimeOffset> now)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, UsageState> _states = new(StringComparer.OrdinalIgnoreCase);

    public void Put(string connectionId, UsageReading reading)
    {
        lock (_gate) _states[connectionId] = new UsageState(reading, null, false);
    }

    public void Failed(string connectionId, string reason)
    {
        lock (_gate)
            _states[connectionId] = new UsageState(_states.GetValueOrDefault(connectionId)?.Reading, reason, true);
    }

    public UsageState? Get(string connectionId)
    {
        lock (_gate) return _states.GetValueOrDefault(connectionId);
    }

    public bool IsStale(string connectionId) =>
        Get(connectionId)?.Reading is not { } r || now() - r.TakenAt > MaxAge;
}
