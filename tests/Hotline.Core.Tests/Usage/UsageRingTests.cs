using System.Text.Json;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;
using Hotline.Core.Usage;

namespace Hotline.Core.Tests.Usage;

/// <summary>Which window the usage ring shows (chat.usageRing), and the 2026-12 Claude /usage format.</summary>
public sealed class UsageRingTests : TempDirTest
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static UsageReading Reading(params UsageWindow[] windows) => new(windows, Now);

    [Fact]
    public void The_ring_shows_the_fullest_the_short_or_the_weekly_window()
    {
        var r = Reading(new UsageWindow("5 hours", 0.2, null) { Kind = UsageWindowKind.Short },
            new UsageWindow("Weekly", 0.9, null) { Kind = UsageWindowKind.Weekly });
        Assert.Equal(0.9, r.Ring(Now, UsageRing.Fullest));
        Assert.Equal(0.2, r.Ring(Now, UsageRing.Short));
        Assert.Equal(0.9, r.Ring(Now, UsageRing.Weekly));
    }

    [Fact]
    public void A_ring_for_a_window_the_connection_lacks_is_empty()
    {
        var apiKey = Reading(new UsageWindow("Requests", 0.4, null) { Kind = UsageWindowKind.Short });
        Assert.Null(apiKey.Ring(Now, UsageRing.Weekly));
        Assert.Equal(0.4, apiKey.Ring(Now, UsageRing.Short));
    }

    [Fact]
    public void Claude_usage_lines_with_extra_parts_still_read()
    {
        const string text = "You are currently using your subscription to power your Claude Code usage\n\n"
            + "Current session: 57% used · 1h 15m of 5h · resets Dec 12, 1:10am (UTC)\n"
            + "Current week (all models): 90% used · day 3 of 7 · resets Dec 16, 12pm (UTC)\n\n"
            + "Last 24h · 282 requests · 6 sessions\n  93%  Start fresh when you switch tasks · run /clear\n";
        var r = UsageText.Claude(text, Now)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(0.57, r.Windows[0].Fraction!.Value, 6);
        Assert.Equal(UsageWindowKind.Short, r.Windows[0].Kind);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 1, 10, 0, TimeSpan.Zero), r.Windows[0].ResetsAt);
        Assert.Equal(0.90, r.Windows[1].Fraction!.Value, 6);
        Assert.Equal(UsageWindowKind.Weekly, r.Windows[1].Kind);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero), r.Windows[1].ResetsAt);
    }

    [Fact]
    public void Every_source_marks_its_window_kinds()
    {
        var claude = new ClaudeTurnParser().Feed("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.5},"seven_day":{"utilization":0.1}}}}""")
            .Select(d => d.Limits).Single(l => l is not null)!;
        Assert.Equal([UsageWindowKind.Short, UsageWindowKind.Weekly], claude.Windows.Select(w => w.Kind));

        var codex = CodexLimits.FromRateLimits(JsonDocument.Parse("""{"primary":{"used_percent":1},"secondary":{"used_percent":2}}""").RootElement, Now)!;
        Assert.Equal([UsageWindowKind.Short, UsageWindowKind.Weekly], codex.Windows.Select(w => w.Kind));

        var agy = UsageText.Agy(JsonSerializer.Serialize(new { response = "G\tWeekly Limit Remaining\t13%\t\nG\tFive Hour Limit Remaining\t90%\t\n" }), Now)!;
        Assert.Equal(UsageWindowKind.Weekly, agy.Windows.Single(w => w.Label.EndsWith(Strings.Usage_Weekly, StringComparison.Ordinal)).Kind);
        Assert.Equal(UsageWindowKind.Short, agy.Windows.Single(w => w.Label.EndsWith(Strings.Usage_FiveHour, StringComparison.Ordinal)).Kind);

        var api = HeaderLimits.OpenAi(name => name switch { "x-ratelimit-limit-requests" => "10", "x-ratelimit-remaining-requests" => "5", _ => null }, Now)!;
        Assert.Equal(UsageWindowKind.Short, Assert.Single(api.Windows).Kind);
    }

    [Fact]
    public void The_ring_setting_defaults_to_fullest_and_round_trips()
    {
        Assert.Equal(UsageRing.Fullest, new HotlineSettings().Chat.UsageRing);
        Directory.CreateDirectory(_dir);
        var store = new SettingsStore(_dir);
        var settings = new HotlineSettings();
        settings.Chat.UsageRing = UsageRing.Weekly;
        store.Save(settings);
        Assert.Contains("\"usageRing\": \"weekly\"", File.ReadAllText(Path.Combine(_dir, "settings.json")), StringComparison.Ordinal);
        Assert.Equal(UsageRing.Weekly, Assert.IsType<HotlineSettings>(store.TryRead()).Chat.UsageRing);
        Assert.Contains(SettingsSchema.Items.OfType<ChoiceItem>(), i => i.Header == nameof(Strings.Set_UsageRing));
    }
}
