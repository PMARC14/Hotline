using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Tests.Backends.Api;

/// <summary>Shared streaming behaviour of the API backends: effort and thinking settings, 429/503/529 retries, cut-off answers,
/// status notes and rate-limit headers.</summary>
public sealed class ApiStreamingTests : TempDirTest
{

    private static readonly DateTimeOffset Now = new(2026, 10, 4, 12, 0, 0, TimeSpan.Zero);

    private sealed class Handler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return respond(Bodies.Count);
        }
    }

    private static HttpResponseMessage Sse(params string[] data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(data.Select(d => $"data: {d}\n\n")), Encoding.UTF8, "text/event-stream"),
    };

    private static HttpResponseMessage Status(int code, string body = "{\"error\":{\"message\":\"slow down\"}}", TimeSpan? retryAfter = null)
    {
        var r = new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (retryAfter is { } wait) r.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        return r;
    }

    private static string OpenAiChunk(string text) => JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = text } } } });

    private static string GeminiPart(string text) => JsonSerializer.Serialize(new
    {
        candidates = new[] { new { content = new { role = "model", parts = new[] { new { text } } } } },
    });

    private static string GeminiFinish(string finishReason = "STOP") => JsonSerializer.Serialize(new
    {
        candidates = new[] { new { finishReason } },
    });

    private OpenAiBackend OpenAi(Handler handler, string? effort = null)
    {
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("oa"), "sk-test");
        var p = new ConnectionProfile { Id = "oa", Name = "OpenAI", Type = BackendType.OpenAiCompatible, Model = "gpt-x", Effort = effort };
        return new OpenAiBackend(p, new HttpClient(handler), secrets, _ => "", new FileLog(Path.Combine(_dir, "h.log")));
    }

    private GeminiBackend Gemini(Handler handler, string model, string? effort)
    {
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("g"), "AIza-test");
        var p = new ConnectionProfile { Id = "g", Name = "Gemini API", Type = BackendType.Gemini, Model = model, Effort = effort };
        return new GeminiBackend(p, new HttpClient(handler), secrets, _ => "", new FileLog(Path.Combine(_dir, "h.log")));
    }

    private static async Task<(string Text, List<string> Status)> Collect(IAsyncEnumerable<ChatDelta> s)
    {
        var text = "";
        var status = new List<string>();
        await foreach (var d in s)
        {
            if (d.Status is { } note) { status.Add(note); continue; }
            text = d.ResetBefore ? d.Text : text + d.Text;
        }
        return (text, status);
    }

    private static ChatMessage User(string text) => new("1", ChatRole.User, text, [], Now);

    // ---- effort levels ------------------------------------------------------------------------

    [Theory]
    [InlineData("gemini-3.8-flash", "High", "high", null)]
    [InlineData("gemini-3.1-pro-preview", "medium", "medium", null)]
    [InlineData("gemini-4-flash", "medium", "medium", null)]
    [InlineData("models/gemini-2.5-flash", "low", null, 1024)] // 2.5 takes a budget instead of a level
    public async Task Gemini_sends_a_thinking_level_or_for_2_5_a_budget(string model, string effort, string? level, int? budget)
    {
        var handler = new Handler(_ => Sse(GeminiPart("ok")));
        await Collect(Gemini(handler, model, effort).StreamAsync([User("hi")], default));
        var config = JsonDocument.Parse(handler.Bodies[0]).RootElement.GetProperty("generationConfig").GetProperty("thinkingConfig");
        if (level is null) Assert.False(config.TryGetProperty("thinkingLevel", out _));
        else Assert.Equal(level, config.GetProperty("thinkingLevel").GetString());
        if (budget is null) Assert.False(config.TryGetProperty("thinkingBudget", out _));
        else Assert.Equal(budget, config.GetProperty("thinkingBudget").GetInt32());
    }

    [Theory]
    [InlineData("gemini-3.8-flash", null)]
    [InlineData("gemini-3.8-flash", "max")]
    [InlineData("gemini-1.5-pro", "high")] // no thinking at all
    [InlineData("gemini-2.0-flash", "high")]
    [InlineData("gemma-3-27b-it", "high")]
    [InlineData("gemini-flash-latest", "high")] // alias: generation unknown
    public async Task Gemini_without_a_known_effort_sends_no_thinking_config(string model, string? effort)
    {
        var handler = new Handler(_ => Sse(GeminiPart("ok")));
        await Collect(Gemini(handler, model, effort).StreamAsync([User("hi")], default));
        Assert.False(JsonDocument.Parse(handler.Bodies[0]).RootElement.TryGetProperty("generationConfig", out _));
    }

    // ---- retry policy -------------------------------------------------------------------------

    [Fact]
    public void Retry_after_header_is_honoured()
    {
        Assert.Equal(TimeSpan.FromSeconds(7), ApiCommon.RetryDelay(Status(429, retryAfter: TimeSpan.FromSeconds(7)), "", attempt: 1, Now));
        var dated = Status(503);
        dated.Headers.RetryAfter = new RetryConditionHeaderValue(Now.AddSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(5), ApiCommon.RetryDelay(dated, "", attempt: 1, Now));
    }

    [Fact]
    public void Gemini_retry_delay_in_the_body_is_honoured()
    {
        const string body = """{"error":{"code":429,"status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"12.5s"}]}}""";
        Assert.Equal(TimeSpan.FromSeconds(12.5), ApiCommon.RetryDelay(Status(429), body, attempt: 1, Now));
    }

    [Fact]
    public void Without_a_hint_waits_back_off_2_then_4_seconds_and_stop_after_three_tries()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), ApiCommon.RetryDelay(Status(529), "", attempt: 1, Now));
        Assert.Equal(TimeSpan.FromSeconds(4), ApiCommon.RetryDelay(Status(529), "", attempt: 2, Now));
        Assert.Null(ApiCommon.RetryDelay(Status(529), "", attempt: 3, Now));
    }

    [Theory]
    [InlineData(400, "", null)]
    [InlineData(401, "", null)]
    [InlineData(500, "", null)]
    [InlineData(429, """{"error":{"code":"insufficient_quota","message":"You exceeded your current quota"}}""", null)]
    [InlineData(429, "", 61)] // a wait longer than a minute
    public void Other_failures_exhausted_quota_and_long_waits_are_not_retried(int code, string body, int? retryAfterSeconds) =>
        Assert.Null(ApiCommon.RetryDelay(Status(code, retryAfter: retryAfterSeconds is { } s ? TimeSpan.FromSeconds(s) : null), body, attempt: 1, Now));

    // ---- retries in the backends --------------------------------------------------------------

    [Fact]
    public async Task OpenAi_retries_a_429_and_shows_a_status_note()
    {
        var handler = new Handler(n => n == 1 ? Status(429, retryAfter: TimeSpan.Zero) : Sse(OpenAiChunk("Hello"), "[DONE]"));
        var (text, status) = await Collect(OpenAi(handler).StreamAsync([User("hi")], default));
        Assert.Equal("Hello", text);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal(handler.Bodies[0], handler.Bodies[1]);
        Assert.Equal(["OpenAI is rate limited, retrying in 0 s…"], status);
    }

    [Fact]
    public async Task Gemini_retries_a_503_as_busy()
    {
        var handler = new Handler(n => n == 1 ? Status(503, retryAfter: TimeSpan.Zero) : Sse(GeminiPart("ok"), GeminiFinish()));
        var (text, status) = await Collect(Gemini(handler, "gemini-3.8-flash", null).StreamAsync([User("hi")], default));
        Assert.Equal("ok", text);
        Assert.Equal(["Gemini API is busy, retrying in 0 s…"], status);
    }

    [Fact]
    public async Task Gives_up_after_three_tries_with_the_rate_limit_error()
    {
        var handler = new Handler(_ => Status(429, retryAfter: TimeSpan.Zero));
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(OpenAi(handler).StreamAsync([User("hi")], default)));
        Assert.Equal(BackendErrorKind.RateLimited, ex.Kind);
        Assert.Contains("slow down", ex.Message);
        Assert.Equal(3, handler.Bodies.Count);
    }

    [Fact]
    public async Task Gemini_bad_key_400_is_still_unauthorized()
    {
        var handler = new Handler(_ => Status(400, """{"error":{"message":"API key not valid. Please pass a valid API key."}}"""));
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(Gemini(handler, "gemini-3.8-flash", null).StreamAsync([User("hi")], default)));
        Assert.Equal(BackendErrorKind.Unauthorized, ex.Kind);
        Assert.Single(handler.Bodies);
    }

    [Theory]
    [InlineData("openai")]
    [InlineData("gemini")]
    public async Task Text_EOF_without_terminal_marker_preserves_text_and_warns(string backend)
    {
        var handler = new Handler(_ => backend == "openai"
            ? Sse(OpenAiChunk("Partial answer."))
            : Sse(GeminiPart("Partial answer.")));
        IChatBackend b = backend == "openai"
            ? OpenAi(handler)
            : Gemini(handler, "gemini-3.8-flash", null);
        var (text, status) = await Collect(b.StreamAsync([User("hi")], default));
        Assert.Equal("Partial answer.", text);
        Assert.Equal([Strings.Api_AnswerCutOff], status);
    }

    [Fact]
    public async Task OpenAi_text_answer_at_the_token_limit_keeps_its_text_and_says_so()
    {
        var handler = new Handler(_ => Sse(OpenAiChunk("Partial answer."), """{"choices":[{"delta":{},"finish_reason":"length"}]}""", "[DONE]"));
        var (text, status) = await Collect(OpenAi(handler).StreamAsync([User("hi")], default));
        Assert.Equal("Partial answer.", text);
        Assert.Contains(status, s => s.Contains("length", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpenAi_content_filtered_text_answer_is_flagged_cut_off()
    {
        var handler = new Handler(_ => Sse(OpenAiChunk("Partial answer."), """{"choices":[{"delta":{},"finish_reason":"content_filter"}]}""", "[DONE]"));
        var deltas = new List<ChatDelta>();
        await foreach (var d in OpenAi(handler).StreamAsync([User("hi")], default)) deltas.Add(d);
        Assert.Equal("Partial answer.", string.Concat(deltas.Select(d => d.Text)));
        Assert.Contains(deltas, d => d.CutOff);
    }

    [Theory]
    [InlineData("openai_done")]
    [InlineData("openai_stop")]
    [InlineData("gemini_stop")]
    public async Task Terminal_markers_suppress_cutoff_warning(string variant)
    {
        var handler = new Handler(_ => variant switch
        {
            "openai_done" => Sse(OpenAiChunk("Complete."), "[DONE]"),
            "openai_stop" => Sse(OpenAiChunk("Complete."), """{"choices":[{"finish_reason":"stop"}]}"""),
            "gemini_stop" => Sse(GeminiPart("Complete."), """{"candidates":[{"finishReason":"STOP"}]}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(variant)),
        });
        IChatBackend b = variant.StartsWith("openai")
            ? OpenAi(handler)
            : Gemini(handler, "gemini-3.8-flash", null);
        var (text, status) = await Collect(b.StreamAsync([User("hi")], default));
        Assert.Equal("Complete.", text);
        Assert.Empty(status);
    }

    // ---- status notes reach the panel, not the answer -----------------------------------------

    [Fact]
    public async Task Status_deltas_become_status_events_and_stay_out_of_the_answer()
    {
        var events = new List<ChatEvent>();
        var backend = new FakeBackend(ChatDelta.StatusNote("waiting"), new ChatDelta("Hi"));
        var c = new ChatController(_ => backend, null, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        c.Event += events.Add;
        await c.SendAsync("q", []);
        Assert.Contains(events, e => e is AssistantStatus { Message: "waiting" });
        Assert.DoesNotContain(events, e => e is AssistantDelta { Text: "" });
        Assert.Equal("Hi", c.Messages[1].Text);
    }

    [Fact]
    public async Task OpenAi_reports_the_rate_limit_headers_as_limits()
    {
        var b = OpenAi(new Handler(_ =>
        {
            var r = Sse(OpenAiChunk("hi"), "[DONE]");
            r.Headers.Add("x-ratelimit-limit-requests", "100");
            r.Headers.Add("x-ratelimit-remaining-requests", "75");
            return r;
        }));
        Hotline.Core.Usage.UsageReading? limits = null;
        await foreach (var d in b.StreamAsync([new ChatMessage("1", ChatRole.User, "hi", [], Now)], default)) limits = d.Limits ?? limits;
        Assert.Equal(0.25, limits!.Windows[0].Fraction!.Value, 6);
    }

    [Fact]
    public async Task OpenAi_without_rate_limit_headers_reports_no_limits()
    {
        var b = OpenAi(new Handler(_ => Sse(OpenAiChunk("hi"), "[DONE]")));
        await foreach (var d in b.StreamAsync([new ChatMessage("1", ChatRole.User, "hi", [], Now)], default)) Assert.Null(d.Limits);
    }
}
