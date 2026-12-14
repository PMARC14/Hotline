using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Chat;
using Hotline.Core.Text.Localization;
using Hotline.Core.Usage;

namespace Hotline.Core.Tests.Usage;

public sealed class UsageClaudeTests
{
    // Captured from `claude -p --output-format stream-json --verbose` on 2026-12-09 (ids removed).
    private const string Event =
        """{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning","resetsAt":1796879400,"rateLimitType":"five_hour","utilization":0.98,"overageStatus":"rejected","isUsingOverage":false,"surpassedThreshold":0.9,"unifiedWindows":{"five_hour":{"utilization":0.98,"resetsAt":1796879400,"status":"allowed_warning","surpassedThreshold":0.9},"seven_day":{"utilization":0.36,"resetsAt":1797440400,"status":"allowed"}},"overageEnabled":false}}""";

    private static List<ChatDelta> Feed(string line) => new ClaudeTurnParser().Feed(line).ToList();

    private static UsageReading? Limits(string line) => Feed(line).Select(d => d.Limits).LastOrDefault(l => l is not null);

    [Fact]
    public void Rate_limit_event_gives_five_hour_and_weekly()
    {
        var r = Limits(Event)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(Strings.Usage_FiveHour, r.Windows[0].Label);
        Assert.Equal(0.98, r.Windows[0].Fraction);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796879400), r.Windows[0].ResetsAt);
        Assert.Equal(Strings.Usage_Weekly, r.Windows[1].Label);
        Assert.Equal(0.36, r.Windows[1].Fraction);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797440400), r.Windows[1].ResetsAt);
    }

    [Fact]
    public void A_limits_delta_carries_no_text()
    {
        var d = Assert.Single(Feed(Event));
        Assert.Equal("", d.Text);
        Assert.Null(d.Usage);
    }

    [Fact]
    public void Event_without_unifiedWindows_uses_the_top_level_window()
    {
        var r = Limits("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed","resetsAt":1796879400,"rateLimitType":"seven_day","utilization":0.5}}""")!;
        var w = Assert.Single(r.Windows);
        Assert.Equal(Strings.Usage_Weekly, w.Label);
        Assert.Equal(0.5, w.Fraction);
    }

    [Fact]
    public void Event_with_only_a_status_gives_no_reading()
    {
        Assert.Null(Limits("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed"}}"""));
        Assert.Empty(Feed("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed"}}"""));
    }

    [Theory]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":[1,2]}}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":"lots"}}}}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":"x"}""")]
    [InlineData("""{"type":"rate_limit_event"}""")]
    public void Malformed_event_is_ignored(string line) => Assert.Null(Limits(line));

    [Fact]
    public void Utilization_above_1_is_clamped_to_1()
    {
        var r = Limits("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":1.7,"resetsAt":1796879400}}}}""")!;
        Assert.Equal(1, r.Windows[0].Fraction);
    }

    [Fact]
    public void Unknown_window_names_are_kept_with_a_plain_label()
    {
        var r = Limits("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"seven_day_opus":{"utilization":0.2}}}}""")!;
        Assert.Equal("seven day opus", Assert.Single(r.Windows).Label);
    }
}
