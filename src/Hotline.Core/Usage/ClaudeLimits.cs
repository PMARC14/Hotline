using System.Text.Json;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Usage;

/// <summary>
/// Claude Code's <c>rate_limit_event</c> (stream-json): <c>rate_limit_info.unifiedWindows</c> holds each window
/// (<c>five_hour</c>, <c>seven_day</c>, ...) with <c>utilization</c> 0–1 and <c>resetsAt</c> in Unix seconds; older events
/// carry one window at the top level (<c>rateLimitType</c>, <c>utilization</c>, <c>resetsAt</c>). A status alone gives nothing.
/// </summary>
public static class ClaudeLimits
{
    public static UsageReading? FromEvent(JsonElement info, DateTimeOffset now)
    {
        if (info.ValueKind != JsonValueKind.Object) return null;
        var windows = new List<UsageWindow>();
        if (info.TryGetProperty("unifiedWindows", out var unified))
        {
            if (unified.ValueKind != JsonValueKind.Object) return null;
            foreach (var w in unified.EnumerateObject())
                if (Window(w.Name, w.Value) is { } window) windows.Add(window);
        }
        else if (info.TryGetProperty("rateLimitType", out var type) && type.ValueKind == JsonValueKind.String
                 && Window(type.GetString()!, info) is { } window)
            windows.Add(window);
        return windows.Count == 0 ? null : new UsageReading(windows, now);
    }

    private static UsageWindow? Window(string name, JsonElement w)
    {
        if (w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("utilization", out var u) || u.ValueKind != JsonValueKind.Number
            || !u.TryGetDouble(out var used) || double.IsNaN(used))
            return null;
        DateTimeOffset? resets = w.TryGetProperty("resetsAt", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetInt64(out var s)
            && s is > 0 and < 253_402_300_800 ? DateTimeOffset.FromUnixTimeSeconds(s) : null;
        return new UsageWindow(Label(name), Math.Clamp(used, 0, 1), resets) { Kind = KindOf(name) };
    }

    private static UsageWindowKind KindOf(string name) =>
        name == "five_hour" ? UsageWindowKind.Short : name.StartsWith("seven_day", StringComparison.Ordinal) ? UsageWindowKind.Weekly : UsageWindowKind.Other;

    private static string Label(string name) => name switch
    {
        "five_hour" => Strings.Usage_FiveHour,
        "seven_day" => Strings.Usage_Weekly,
        _ => UsageText.Plain(name.Replace('_', ' ')),
    };
}
