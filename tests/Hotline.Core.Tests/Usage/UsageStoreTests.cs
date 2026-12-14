using Hotline.Core.Usage;

namespace Hotline.Core.Tests.Usage;

public sealed class UsageStoreTests
{
    private DateTimeOffset _now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private UsageStore Store() => new(() => _now);

    private UsageReading Reading(double fraction = 0.4) =>
        new([new UsageWindow("5 h", fraction, _now.AddHours(2))], _now);

    [Fact]
    public void Put_then_Get_returns_the_reading()
    {
        var s = Store();
        var r = Reading();
        s.Put("claude", r);
        var state = s.Get("claude")!;
        Assert.Same(r, state.Reading);
        Assert.Null(state.LastError);
        Assert.False(state.OutOfDate);
    }

    [Fact]
    public void Ids_are_case_insensitive()
    {
        var s = Store();
        s.Put("Claude", Reading());
        Assert.NotNull(s.Get("claude"));
    }

    [Fact]
    public void Failed_keeps_the_last_reading_and_marks_it_out_of_date()
    {
        var s = Store();
        var r = Reading();
        s.Put("claude", r);
        s.Failed("claude", "signed out");
        var state = s.Get("claude")!;
        Assert.Same(r, state.Reading);
        Assert.Equal("signed out", state.LastError);
        Assert.True(state.OutOfDate);
    }

    [Fact]
    public void Failed_without_a_reading_records_the_reason()
    {
        var s = Store();
        s.Failed("agy", "agy isn't installed");
        var state = s.Get("agy")!;
        Assert.Null(state.Reading);
        Assert.Equal("agy isn't installed", state.LastError);
    }

    [Fact]
    public void Put_after_failure_clears_the_error()
    {
        var s = Store();
        s.Failed("claude", "signed out");
        s.Put("claude", Reading());
        var state = s.Get("claude")!;
        Assert.Null(state.LastError);
        Assert.False(state.OutOfDate);
    }

    [Fact]
    public void IsStale_is_true_when_missing_and_after_two_minutes()
    {
        var s = Store();
        Assert.True(s.IsStale("claude"));
        s.Put("claude", Reading());
        _now = _now.AddSeconds(119);
        Assert.False(s.IsStale("claude"));
        _now = _now.AddSeconds(2);
        Assert.True(s.IsStale("claude"));
    }

    [Fact]
    public void A_failure_does_not_make_an_old_reading_fresh()
    {
        var s = Store();
        s.Put("claude", Reading());
        _now = _now.AddMinutes(5);
        s.Failed("claude", "timeout");
        Assert.True(s.IsStale("claude"));
    }

    [Fact]
    public void Window_past_its_reset_shows_zero_and_reset_since()
    {
        var w = new UsageWindow("5 h", 0.9, _now.AddMinutes(-1));
        var shown = w.At(_now);
        Assert.Equal(0, shown.Fraction);
        Assert.True(shown.ResetSince);
        var before = new UsageWindow("5 h", 0.9, _now.AddMinutes(1)).At(_now);
        Assert.Equal(0.9, before.Fraction);
        Assert.False(before.ResetSince);
    }

    [Fact]
    public void Fullest_ignores_windows_without_a_fraction()
    {
        var r = new UsageReading([
            new UsageWindow("a", null, null, "40 left"),
            new UsageWindow("b", 0.3, null),
            new UsageWindow("c", 0.7, _now.AddMinutes(-5)), // reset since: 0
        ], _now);
        Assert.Equal(0.3, r.Fullest(_now));
        Assert.Null(new UsageReading([new UsageWindow("a", null, null)], _now).Fullest(_now));
    }
}
