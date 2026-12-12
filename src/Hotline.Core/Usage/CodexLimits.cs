using System.Text;
using System.Text.Json;
using Hotline.Core.Chat;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Usage;

/// <summary>
/// Codex's limits as its own session log records them: each turn writes <c>rate_limits</c> (<c>primary</c> = 5 hours,
/// <c>secondary</c> = weekly, <c>used_percent</c> 0–100, <c>resets_at</c> Unix seconds) into
/// <c>sessions/YYYY/MM/DD/rollout-*-&lt;thread id&gt;.jsonl</c> under Codex's home. Only the file of the turn's own thread is
/// read, and only its end; a missing or locked file gives nothing.
/// </summary>
public static class CodexLimits
{
    public const int TailBytes = 256 * 1024;

    /// <summary>Codex's home: <c>CODEX_HOME</c> when set, else <c>~/.codex</c>.</summary>
    public static string Home(string? codexHomeVariable, string homeDirectory) =>
        string.IsNullOrWhiteSpace(codexHomeVariable) ? Path.Combine(homeDirectory, ".codex") : codexHomeVariable.Trim();

    public static UsageReading? ReadRollout(string codexHome, string threadId, DateTimeOffset now)
    {
        if (!CliSession.IsValidId(threadId)) return null;
        try
        {
            var sessions = Path.Combine(codexHome, "sessions");
            if (!Directory.Exists(sessions)) return null;
            var file = Directory.EnumerateFiles(sessions, $"rollout-*-{threadId}.jsonl", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (file is null) return null;
            var lines = Tail(file.FullName);
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                if (!lines[i].Contains("\"rate_limits\"", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(lines[i]);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    var limits = root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("rate_limits", out var inner) ? inner
                        : root.TryGetProperty("rate_limits", out var top) ? top : default;
                    if (FromRateLimits(limits, now) is { } reading) return reading;
                }
                catch (JsonException) { }
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A <c>rate_limits</c> object (snake case, as in the session log).</summary>
    public static UsageReading? FromRateLimits(JsonElement limits, DateTimeOffset now)
    {
        if (limits.ValueKind != JsonValueKind.Object) return null;
        var windows = new List<UsageWindow>();
        if (Window(limits, "primary", Strings.Usage_FiveHour) is { } five) windows.Add(five with { Kind = UsageWindowKind.Short });
        if (Window(limits, "secondary", Strings.Usage_Weekly) is { } week) windows.Add(week with { Kind = UsageWindowKind.Weekly });
        return windows.Count == 0 ? null : new UsageReading(windows, now);
    }

    private static UsageWindow? Window(JsonElement limits, string name, string label)
    {
        if (!limits.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object
            || !w.TryGetProperty("used_percent", out var u) || u.ValueKind != JsonValueKind.Number || !u.TryGetDouble(out var used))
            return null;
        return new UsageWindow(label, Math.Clamp(used / 100, 0, 1), UnixSeconds(w, "resets_at"));
    }

    internal static DateTimeOffset? UnixSeconds(JsonElement e, string name) =>
        e.TryGetProperty(name, out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetInt64(out var s) && s is > 0 and < 253_402_300_800
            ? DateTimeOffset.FromUnixTimeSeconds(s) : null;

    /// <summary>The whole lines in the file's last <see cref="TailBytes"/> (a line cut at the start is dropped).</summary>
    private static string[] Tail(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = Math.Max(0, f.Length - TailBytes);
        f.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[f.Length - start];
        f.ReadExactly(buffer);
        var lines = Encoding.UTF8.GetString(buffer).Split('\n');
        return start > 0 ? lines[1..] : lines;
    }
}
