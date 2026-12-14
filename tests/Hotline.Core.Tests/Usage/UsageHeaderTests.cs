using System.Net.Http.Headers;
using Hotline.Core.Usage;

namespace Hotline.Core.Tests.Usage;

public sealed class UsageHeaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static Func<string, string?> H(params (string Name, string Value)[] headers)
    {
        var d = headers.ToDictionary(h => h.Name, h => h.Value, StringComparer.OrdinalIgnoreCase);
        return name => d.GetValueOrDefault(name);
    }

    [Fact]
    public void Anthropic_headers_give_requests_and_tokens_windows()
    {
        var r = HeaderLimits.Anthropic(H(
            ("anthropic-ratelimit-requests-limit", "50"), ("anthropic-ratelimit-requests-remaining", "40"),
            ("anthropic-ratelimit-requests-reset", "2026-12-10T12:00:30Z"),
            ("anthropic-ratelimit-tokens-limit", "100000"), ("anthropic-ratelimit-tokens-remaining", "75000"),
            ("anthropic-ratelimit-tokens-reset", "2026-12-10T12:01:00Z")), Now)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(0.2, r.Windows[0].Fraction!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 12, 0, 30, TimeSpan.Zero), r.Windows[0].ResetsAt);
        Assert.Equal(0.25, r.Windows[1].Fraction!.Value, 6);
        Assert.NotEqual(r.Windows[0].Label, r.Windows[1].Label);
    }

    [Fact]
    public void OpenAi_headers_give_windows_with_duration_resets()
    {
        var r = HeaderLimits.OpenAi(H(
            ("x-ratelimit-limit-requests", "500"), ("x-ratelimit-remaining-requests", "499"), ("x-ratelimit-reset-requests", "120ms"),
            ("x-ratelimit-limit-tokens", "30000"), ("x-ratelimit-remaining-tokens", "15000"), ("x-ratelimit-reset-tokens", "6m0s")), Now)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(0.002, r.Windows[0].Fraction!.Value, 6);
        Assert.Equal(Now.AddMilliseconds(120), r.Windows[0].ResetsAt);
        Assert.Equal(0.5, r.Windows[1].Fraction!.Value, 6);
        Assert.Equal(Now.AddMinutes(6), r.Windows[1].ResetsAt);
    }

    [Theory]
    [InlineData("1.5s", 1500)]
    [InlineData("1h2m3s", 3723000)]
    [InlineData("20ms", 20)]
    [InlineData("7m12.5s", 432500)]
    public void OpenAi_durations_parse(string text, int ms)
    {
        var r = HeaderLimits.OpenAi(H(("x-ratelimit-limit-requests", "10"), ("x-ratelimit-remaining-requests", "5"), ("x-ratelimit-reset-requests", text)), Now)!;
        Assert.Equal(Now.AddMilliseconds(ms), r.Windows[0].ResetsAt);
    }

    [Fact]
    public void Missing_limit_header_gives_text_only_window()
    {
        var w = Assert.Single(HeaderLimits.Anthropic(H(("anthropic-ratelimit-requests-remaining", "40")), Now)!.Windows);
        Assert.Null(w.Fraction);
        Assert.Contains("40", w.Detail);
    }

    [Fact]
    public void No_rate_limit_headers_gives_null()
    {
        Assert.Null(HeaderLimits.Anthropic(H(("content-type", "text/event-stream")), Now));
        Assert.Null(HeaderLimits.OpenAi(H(), Now));
    }

    [Theory]
    [InlineData("abc", "10")]
    [InlineData("50", "-3")]
    [InlineData("0", "0")]
    [InlineData("1e999", "5")]
    public void Nonnumeric_negative_or_zero_values_are_ignored(string limit, string remaining)
    {
        var r = HeaderLimits.OpenAi(H(("x-ratelimit-limit-requests", limit), ("x-ratelimit-remaining-requests", remaining)), Now);
        Assert.True(r is null || r.Windows.All(w => w.Fraction is null or >= 0 and <= 1));
    }

    [Fact]
    public void Remaining_above_limit_is_clamped()
    {
        var r = HeaderLimits.OpenAi(H(("x-ratelimit-limit-requests", "10"), ("x-ratelimit-remaining-requests", "25")), Now)!;
        Assert.Equal(0, r.Windows[0].Fraction);
    }

    [Fact]
    public void Works_with_http_response_headers()
    {
        using var response = new HttpResponseMessage();
        response.Headers.Add("x-ratelimit-limit-tokens", "100");
        response.Headers.Add("x-ratelimit-remaining-tokens", "10");
        Assert.Equal(0.9, HeaderLimits.OpenAi(HeaderLimits.Lookup(response.Headers), Now)!.Windows[0].Fraction!.Value, 6);
    }
}
