using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Usage;

/// <summary>Text from a CLI's or server's usage report: shown on one line, so it is cleaned and cut.</summary>
public static partial class UsageText
{
    public const int MaxLabel = 40;

    /// <summary>One plain line: control characters, direction marks and line breaks removed, runs of spaces made one,
    /// cut to <paramref name="max"/> characters without splitting a character.</summary>
    public static string Plain(string? text, int max = MaxLabel)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, max * 2));
        foreach (var c in text)
        {
            var cat = char.GetUnicodeCategory(c);
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
            else if (cat == UnicodeCategory.Format && !char.IsSurrogate(c)) continue; // direction marks, zero-width characters
            else sb.Append(c);
        }
        var plain = sb.ToString().Trim();
        if (plain.Length <= max) return plain;
        var cut = new StringBuilder();
        var e = StringInfo.GetTextElementEnumerator(plain);
        while (e.MoveNext() && cut.Length + e.GetTextElement().Length <= max) cut.Append(e.GetTextElement());
        return cut.ToString().TrimEnd();
    }

    // ---- Claude Code: `claude -p /usage` ---------------------------------------------------------

    // "Current session: 57% used · 1h 15m of 5h · resets Dec 12, 1:10am (Zone)": the parts after "used" vary between Claude
    // Code versions, so the reset is found wherever it is.
    [GeneratedRegex(@"^\s*(?<name>[^:\r\n]{1,60}):\s*(?<pct>\d+(?:\.\d+)?)%\s*used(?<rest>[^\r\n]*)$", RegexOptions.Multiline)]
    private static partial Regex ClaudeLine();

    [GeneratedRegex(@"(?:^|·)\s*resets\s+(?<reset>[^·]+?)\s*(?=·|$)")]
    private static partial Regex ClaudeResetPart();

    [GeneratedRegex(@"^(?<when>.+?)\s*\((?<zone>[A-Za-z_/+\-0-9]+)\)$")]
    private static partial Regex ClaudeReset();

    /// <summary>The "Current session: N% used · resets …" (5 hours) and "Current week (…): N% used · resets …" lines.</summary>
    public static UsageReading? Claude(string text, DateTimeOffset now)
    {
        var windows = new List<UsageWindow>();
        foreach (Match m in ClaudeLine().Matches(text))
        {
            if (!double.TryParse(m.Groups["pct"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct)) continue;
            var name = m.Groups["name"].Value.Trim();
            var label = name == "Current session" ? Strings.Usage_FiveHour
                : name == "Current week (all models)" ? Strings.Usage_Weekly
                : Plain(name.Replace("Current ", "", StringComparison.Ordinal));
            var reset = ClaudeResetPart().Match(m.Groups["rest"].Value) is { Success: true } r ? r.Groups["reset"].Value.Trim() : null;
            var at = reset is null ? null : ClaudeResetTime(reset, now);
            var kind = name == "Current session" ? UsageWindowKind.Short
                : name.StartsWith("Current week", StringComparison.Ordinal) ? UsageWindowKind.Weekly : UsageWindowKind.Other;
            windows.Add(new UsageWindow(label, Math.Clamp(pct / 100, 0, 1), at,
                reset is not null && at is null ? L.F(Strings.Usage_Resets, Plain(reset, 80)) : null) { Kind = kind });
        }
        return windows.Count == 0 ? null : new UsageReading(windows, now);
    }

    private static readonly string[] ClaudeFormats = ["MMM d, h:mmtt", "MMM d, htt", "MMM d h:mmtt", "MMM d htt", "h:mmtt", "htt"];

    /// <summary>"Dec 10, 5:10am (Europe/Paris)": a local time in the named zone, this year or (when long past) next.</summary>
    private static DateTimeOffset? ClaudeResetTime(string text, DateTimeOffset now)
    {
        if (ClaudeReset().Match(text) is not { Success: true } m) return null;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(m.Groups["zone"].Value); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
        var when = m.Groups["when"].Value.Trim();
        if (when.Length == 0 || !DateTime.TryParseExact(when.ToUpperInvariant(), ClaudeFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowInnerWhite | DateTimeStyles.NoCurrentDateDefault, out var parsed)) return null;
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var hasDate = char.IsLetter(when[0]); // "Dec 10, 5:10am" or just "5:10am"
        var candidate = hasDate ? new DateTime(local.Year, parsed.Month, parsed.Day, parsed.Hour, parsed.Minute, 0) : local.Date + parsed.TimeOfDay;
        if (hasDate && candidate < local.AddDays(-1)) candidate = candidate.AddYears(1); // "Jan 2" seen in late December
        else if (!hasDate && candidate < local) candidate = candidate.AddDays(1);
        try { return new DateTimeOffset(candidate, zone.GetUtcOffset(candidate)).ToUniversalTime(); }
        catch (ArgumentException) { return null; }
    }

    // ---- agy: `agy -p /usage --output-format json` ----------------------------------------------

    /// <summary>
    /// <c>command.data.groups[]</c> with <c>buckets[]</c> (<c>window</c> "5h" or "weekly", <c>remaining_fraction</c>,
    /// <c>reset_time</c>); else the tab-separated <c>response</c> lines "&lt;group&gt;\t&lt;Five Hour|Weekly&gt; Limit
    /// Remaining\t&lt;N&gt;%\t&lt;time&gt;".
    /// </summary>
    public static UsageReading? Agy(string json, DateTimeOffset now)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
        using var _ = doc;
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        var windows = new List<UsageWindow>();
        if (root.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.Object && cmd.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in groups.EnumerateArray())
            {
                if (g.ValueKind != JsonValueKind.Object || !g.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array) continue;
                var group = AgyGroup(g.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null);
                foreach (var b in buckets.EnumerateArray())
                {
                    if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("remaining_fraction", out var rf) || rf.ValueKind != JsonValueKind.Number
                        || !rf.TryGetDouble(out var remaining) || !b.TryGetProperty("window", out var win) || win.ValueKind != JsonValueKind.String) continue;
                    var reset = b.TryGetProperty("reset_time", out var rt) && rt.ValueKind == JsonValueKind.String ? Iso(rt.GetString()) : null;
                    if (AgyWindow(win.GetString()) is { } label)
                        windows.Add(new UsageWindow($"{group} {label}", Math.Clamp(1 - remaining, 0, 1), reset) { Kind = AgyKind(win.GetString()) });
                }
            }
        }
        if (windows.Count == 0 && root.TryGetProperty("response", out var response) && response.ValueKind == JsonValueKind.String)
        {
            foreach (var line in response.GetString()!.Split('\n'))
            {
                var parts = line.Split('\t');
                if (parts.Length < 3 || !double.TryParse(parts[2].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct)) continue;
                var kind = parts[1].StartsWith("Five Hour", StringComparison.OrdinalIgnoreCase) ? "5h" : parts[1].StartsWith("Weekly", StringComparison.OrdinalIgnoreCase) ? "weekly" : null;
                if (AgyWindow(kind) is { } label)
                    windows.Add(new UsageWindow($"{AgyGroup(parts[0])} {label}", Math.Clamp(1 - pct / 100, 0, 1), parts.Length > 3 ? Iso(parts[3]) : null) { Kind = AgyKind(kind) });
            }
        }
        return windows.Count == 0 ? null : new UsageReading(windows, now);
    }

    private static UsageWindowKind AgyKind(string? window) => window switch { "5h" => UsageWindowKind.Short, "weekly" => UsageWindowKind.Weekly, _ => UsageWindowKind.Other };

    private static string? AgyWindow(string? window) => window switch { "5h" => Strings.Usage_FiveHour, "weekly" => Strings.Usage_Weekly, _ => null };

    private static string AgyGroup(string? name)
    {
        var plain = Plain(name, 30);
        foreach (var suffix in new[] { " Models", " models" })
            if (plain.EndsWith(suffix, StringComparison.Ordinal)) plain = plain[..^suffix.Length];
        return plain.Length == 0 ? "agy" : plain;
    }

    private static DateTimeOffset? Iso(string? text) =>
        DateTimeOffset.TryParse(text?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUniversalTime() : null;

    // ---- Codex: app-server account/rateLimits/read ----------------------------------------------

    /// <summary>The reply's <c>rateLimits</c> (camel case): <c>primary</c> 5 hours, <c>secondary</c> weekly.</summary>
    public static UsageReading? CodexLive(JsonElement result, DateTimeOffset now)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("rateLimits", out var limits) || limits.ValueKind != JsonValueKind.Object) return null;
        var windows = new List<UsageWindow>();
        foreach (var (name, label) in new[] { ("primary", Strings.Usage_FiveHour), ("secondary", Strings.Usage_Weekly) })
            if (limits.TryGetProperty(name, out var w) && w.ValueKind == JsonValueKind.Object && w.TryGetProperty("usedPercent", out var u)
                && u.ValueKind == JsonValueKind.Number && u.TryGetDouble(out var used))
                windows.Add(new UsageWindow(label, Math.Clamp(used / 100, 0, 1), CodexLimits.UnixSeconds(w, "resetsAt"))
                    { Kind = name == "primary" ? UsageWindowKind.Short : UsageWindowKind.Weekly });
        return windows.Count == 0 ? null : new UsageReading(windows, now);
    }
}
