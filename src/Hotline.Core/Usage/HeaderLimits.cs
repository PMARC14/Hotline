using System.Globalization;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Usage;

/// <summary>
/// An API key's limits from the response headers of a request Hotline made anyway: Anthropic's
/// <c>anthropic-ratelimit-{requests,tokens}-{limit,remaining,reset}</c> (reset in RFC 3339) and the OpenAI style
/// <c>x-ratelimit-{limit,remaining,reset}-{requests,tokens}</c> (reset as a duration such as <c>6m0s</c>). Used = 1 −
/// remaining / limit; without a limit the window is text only.
/// </summary>
public static partial class HeaderLimits
{
    public static Func<string, string?> Lookup(HttpResponseHeaders headers) =>
        name => headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    public static UsageReading? Anthropic(Func<string, string?> header, DateTimeOffset now) =>
        Reading(now,
            Window(Strings.Usage_Requests, header("anthropic-ratelimit-requests-limit"), header("anthropic-ratelimit-requests-remaining"), Rfc3339(header("anthropic-ratelimit-requests-reset"))),
            Window(Strings.Usage_Tokens, header("anthropic-ratelimit-tokens-limit"), header("anthropic-ratelimit-tokens-remaining"), Rfc3339(header("anthropic-ratelimit-tokens-reset"))));

    public static UsageReading? OpenAi(Func<string, string?> header, DateTimeOffset now) =>
        Reading(now,
            Window(Strings.Usage_Requests, header("x-ratelimit-limit-requests"), header("x-ratelimit-remaining-requests"), After(now, header("x-ratelimit-reset-requests"))),
            Window(Strings.Usage_Tokens, header("x-ratelimit-limit-tokens"), header("x-ratelimit-remaining-tokens"), After(now, header("x-ratelimit-reset-tokens"))));

    private static UsageReading? Reading(DateTimeOffset now, params UsageWindow?[] windows)
    {
        var found = windows.OfType<UsageWindow>().ToList();
        return found.Count == 0 ? null : new UsageReading(found, now);
    }

    private static UsageWindow? Window(string label, string? limitText, string? remainingText, DateTimeOffset? resets)
    {
        var remaining = Number(remainingText);
        if (remaining is null) return null;
        var limit = Number(limitText);
        return (limit is > 0
            ? new UsageWindow(label, Math.Clamp(1 - remaining.Value / limit.Value, 0, 1), resets)
            : new UsageWindow(label, null, resets, L.F(Strings.Usage_Left, remaining.Value.ToString("N0", CultureInfo.CurrentCulture))))
            with { Kind = UsageWindowKind.Short }; // per-minute limits: the short window
    }

    private static double? Number(string? text) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n >= 0 ? n : null;

    private static DateTimeOffset? Rfc3339(string? text) =>
        DateTimeOffset.TryParse(text?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    [GeneratedRegex(@"^(?:(\d+(?:\.\d+)?)h)?(?:(\d+(?:\.\d+)?)m(?!s))?(?:(\d+(?:\.\d+)?)s)?(?:(\d+(?:\.\d+)?)ms)?$")]
    private static partial Regex Duration();

    private static DateTimeOffset? After(DateTimeOffset now, string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || Duration().Match(text.Trim()) is not { Success: true } m || m.Length == 0) return null;
        double Part(int i) => m.Groups[i].Success ? double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        var ms = Part(1) * 3_600_000 + Part(2) * 60_000 + Part(3) * 1000 + Part(4);
        return ms is > 0 and < 31_536_000_000 ? now.AddMilliseconds(ms) : null;
    }
}
