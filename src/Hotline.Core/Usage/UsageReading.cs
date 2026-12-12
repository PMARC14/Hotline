namespace Hotline.Core.Usage;

/// <summary>What a window measures: the short one (5 hours, or per minute for an API key), the weekly one, or another.</summary>
public enum UsageWindowKind { Other, Short, Weekly }

/// <summary>Which window the bar's ring shows (chat.usageRing): the fullest, only the short one, or only the weekly one.</summary>
public enum UsageRing { Fullest, Short, Weekly }

/// <summary>
/// One limit of a plan or key: how much of it is used (<paramref name="Fraction"/> 0–1, null when only text is known, e.g.
/// an API header without its limit) and when it starts again. <paramref name="Detail"/> is extra text ("40 left").
/// </summary>
public sealed record UsageWindow(string Label, double? Fraction, DateTimeOffset? ResetsAt, string? Detail = null)
{
    /// <summary>The window has started again since the reading (it shows 0 % and says so).</summary>
    public bool ResetSince { get; init; }

    public UsageWindowKind Kind { get; init; }

    /// <summary>The window as it stands at <paramref name="now"/>: past its reset it is empty again.</summary>
    public UsageWindow At(DateTimeOffset now) =>
        ResetsAt is { } r && r <= now ? this with { Fraction = Fraction is null ? null : 0, ResetSince = true } : this;
}

/// <summary>What one source said about a connection's limits, and when.</summary>
public sealed record UsageReading(IReadOnlyList<UsageWindow> Windows, DateTimeOffset TakenAt)
{
    /// <summary>The fullest window at <paramref name="now"/> (the ring's value), or null when no window has a fraction.</summary>
    public double? Fullest(DateTimeOffset now) =>
        Windows.Select(w => w.At(now).Fraction).Where(f => f is not null).Max();

    /// <summary>The ring's value for <paramref name="ring"/>: the fullest window, or the fullest of that kind (null when
    /// the connection has no such window, e.g. weekly for an API key).</summary>
    public double? Ring(DateTimeOffset now, UsageRing ring) => ring switch
    {
        UsageRing.Short => Windows.Where(w => w.Kind == UsageWindowKind.Short).Select(w => w.At(now).Fraction).Where(f => f is not null).Max(),
        UsageRing.Weekly => Windows.Where(w => w.Kind == UsageWindowKind.Weekly).Select(w => w.At(now).Fraction).Where(f => f is not null).Max(),
        _ => Fullest(now),
    };
}

/// <summary>A connection's meter: the last reading, the last check's failure, and whether the reading is out of date.</summary>
public sealed record UsageState(UsageReading? Reading, string? LastError, bool OutOfDate);
