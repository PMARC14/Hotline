using System.Net;
using System.Text;
using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Tools;

namespace Hotline.Core.Tests;

/// <summary>Tool calling in the API backends (OpenAI-compatible, Gemini, Anthropic) with a fake tool host.</summary>
public sealed class ToolLoopTests : TempDirTest
{

    internal sealed class FakeToolHost : IToolHost
    {
        public List<(string Name, string Args)> Calls { get; } = [];
        public Func<string, ToolResult> Result { get; set; } = name => new ToolResult($"{name} result", false);
        public Task<IReadOnlyList<ToolSpec>> GetToolsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ToolSpec>>(
        [
            new ToolSpec("files__read_file", "files", "read_file", "Reads a file", JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""").RootElement, true),
        ]);
        public Task<ToolResult> CallAsync(ToolSpec tool, JsonElement arguments, CancellationToken ct)
        {
            Calls.Add((tool.ApiName, arguments.GetRawText()));
            return Task.FromResult(Result(tool.ApiName));
        }
    }

    private sealed class Handler(Func<int, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Bodies.Add(body);
            return respond(Bodies.Count, body);
        }
    }

    private static HttpResponseMessage Sse(params string[] data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(data.Select(d => $"data: {d}\n\n")), Encoding.UTF8, "text/event-stream"),
    };

    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static ChatMessage U(string text) => new("u1", ChatRole.User, text, [], Now);

    private static async Task<string> Collect(IAsyncEnumerable<ChatDelta> s)
    {
        var text = "";
        await foreach (var d in s) text = d.ResetBefore ? d.Text : text + d.Text;
        return text;
    }

    private FileLog Log => new(Path.Combine(_dir, "h.log"));

    // ---- OpenAI-compatible -------------------------------------------------------------------

    private static string ToolCallChunk(int index, string? id, string? name, string args) => JsonSerializer.Serialize(new
    {
        choices = new[] { new { delta = new { tool_calls = new[] { new { index, id, type = id is null ? null : "function", function = new { name, arguments = args } } } } } },
    });

    private static string TextChunk(string text) => JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = text } } } });

    private OpenAiBackend Local(Handler handler, IToolHost host, ToolMode tools = ToolMode.Inherit) =>
        new(new ConnectionProfile { Id = "l", Name = "Local", Type = BackendType.Local, Tools = tools }, new HttpClient(handler), new InMemorySecretStore(), _ => "", Log, host);

    [Fact]
    public async Task OpenAi_runs_streamed_tool_calls_and_feeds_results_back()
    {
        var host = new FakeToolHost();
        var handler = new Handler((n, _) => n == 1
            ? Sse(TextChunk("Let me look."), ToolCallChunk(0, "call_1", "files__read_file", "{\"pa"), ToolCallChunk(0, null, null, "th\":\"a.txt\"}"),
                  """{"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""", "[DONE]")
            : Sse(TextChunk("It says hi."), "[DONE]"));
        var b = Local(handler, host);

        var text = await Collect(b.StreamAsync([U("what's in a.txt?")], default));

        Assert.Equal(("files__read_file", """{"path":"a.txt"}"""), Assert.Single(host.Calls));
        Assert.Contains("Let me look.", text);
        Assert.Contains("files", text);       // a visible note about the tool call
        Assert.EndsWith("It says hi.", text);
        var first = JsonDocument.Parse(handler.Bodies[0]).RootElement;
        Assert.Equal("files__read_file", first.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        var second = JsonDocument.Parse(handler.Bodies[1]).RootElement.GetProperty("messages").EnumerateArray().ToList();
        var assistant = second[^2];
        Assert.Equal("call_1", assistant.GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal(("tool", "call_1", "files__read_file result"),
            (second[^1].GetProperty("role").GetString(), second[^1].GetProperty("tool_call_id").GetString(), second[^1].GetProperty("content").GetString()));
    }

    [Fact]
    public async Task OpenAi_streams_tool_notices_before_continuing_and_emits_usage_at_the_end()
    {
        var host = new FakeToolHost { Result = _ => new ToolResult("file missing\ndetails", true) };
        var handler = new Handler((n, _) => n == 1
            ? Sse(ToolCallChunk(0, "call_1", "files__read_file", "{}"), """{"usage":{"total_tokens":12}}""", "[DONE]")
            : Sse(TextChunk("Done."), "[DONE]"));
        var b = Local(handler, host);
        var ct = TestContext.Current.CancellationToken;
        await using var stream = b.StreamAsync([U("read a.txt")], ct).GetAsyncEnumerator(ct);

        Assert.True(await stream.MoveNextAsync());
        Assert.Contains("files", stream.Current.Text);
        Assert.Empty(host.Calls);

        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("> ⚠ file missing\n\n", stream.Current.Text);
        Assert.Single(host.Calls);
        Assert.Single(handler.Bodies);

        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(new ChatDelta("Done."), stream.Current);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal(new ChatDelta("", Usage: new TokenUsage(12, null)), stream.Current);
        Assert.False(await stream.MoveNextAsync());
        Assert.Equal(2, handler.Bodies.Count);
    }

    [Fact]
    public async Task OpenAi_joins_continuation_chunks_that_have_no_index()
    {
        var host = new FakeToolHost();
        static string NoIndex(string? id, string? name, string args) => JsonSerializer.Serialize(new
        {
            choices = new[] { new { delta = new { tool_calls = new[] { new { id, type = id is null ? null : "function", function = new { name, arguments = args } } } } } },
        });
        var handler = new Handler((n, _) => n == 1
            ? Sse(NoIndex("call_1", "files__read_file", "{\"pa"), NoIndex(null, null, "th\":\"a"), NoIndex(null, null, ".txt\"}"),
                  """{"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""", "[DONE]")
            : Sse(TextChunk("ok"), "[DONE]"));
        var b = Local(handler, host);
        await Collect(b.StreamAsync([U("read a.txt")], default));
        Assert.Equal(("files__read_file", """{"path":"a.txt"}"""), Assert.Single(host.Calls));
    }

    [Fact]
    public async Task OpenAi_does_not_run_tool_calls_from_a_cut_off_stream()
    {
        var host = new FakeToolHost();
        var handler = new Handler((_, _) => Sse(ToolCallChunk(0, "call_1", "files__read_file", "{\"pa")));
        var b = Local(handler, host);
        await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("read a.txt")], default)));
        Assert.Empty(host.Calls);
    }

    [Fact]
    public async Task OpenAi_chat_only_connections_get_no_tools()
    {
        var handler = new Handler((_, _) => Sse(TextChunk("hi"), "[DONE]"));
        var b = Local(handler, new FakeToolHost(), ToolMode.ChatOnly);
        await Collect(b.StreamAsync([U("hi")], default));
        Assert.False(JsonDocument.Parse(handler.Bodies[0]).RootElement.TryGetProperty("tools", out _));
    }

    [Fact]
    public async Task OpenAi_stops_after_the_round_limit()
    {
        var host = new FakeToolHost();
        var handler = new Handler((_, _) => Sse(ToolCallChunk(0, "c", "files__read_file", "{}"), """{"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""", "[DONE]"));
        var b = Local(handler, host);
        var text = await Collect(b.StreamAsync([U("loop forever")], default));
        Assert.Equal(ToolLoop.MaxRounds, host.Calls.Count);
        Assert.Contains("Stopped", text);
    }

    // ---- Gemini --------------------------------------------------------------------------------

    private static string GeminiParts(params object[] parts) => JsonSerializer.Serialize(new { candidates = new[] { new { content = new { role = "model", parts } } } });

    [Theory]
    [InlineData(null)]
    [InlineData("OTHER")]
    [InlineData("LANGUAGE")]
    [InlineData("IMAGE_SAFETY")]
    [InlineData("SPII")]
    [InlineData("UNEXPECTED_TOOL_CALL")]
    [InlineData("STOP")]
    public async Task Gemini_requires_STOP_before_running_collected_calls(string? finishReason)
    {
        var host = new FakeToolHost();
        var callChunk = GeminiParts(new { text = "Checking." }, new { functionCall = new { name = "files__read_file", args = new { path = "a.txt" } } });
        var handler = new Handler((n, _) => n == 1
            ? finishReason is null ? Sse(callChunk) : Sse(callChunk, JsonSerializer.Serialize(new { candidates = new[] { new { finishReason } } }))
            : Sse(GeminiParts(new { text = "Done." })));
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("g"), "k");
        var backend = new GeminiBackend(new ConnectionProfile { Id = "g", Name = "Gemini", Type = BackendType.Gemini, Model = "gemini-3.8-flash", Tools = ToolMode.Inherit },
            new HttpClient(handler), secrets, _ => "", Log, host);
        var deltas = new List<ChatDelta>();
        var error = await Record.ExceptionAsync(async () =>
        {
            await foreach (var delta in backend.StreamAsync([U("read a.txt")], default)) deltas.Add(delta);
        });
        if (finishReason == "STOP")
        {
            Assert.Null(error);
            Assert.Single(host.Calls);
        }
        else
        {
            Assert.Equal(BackendErrorKind.Failed, Assert.IsType<BackendException>(error).Kind);
            Assert.Empty(host.Calls);
            Assert.Single(handler.Bodies);
        }
        Assert.StartsWith("Checking.", string.Concat(deltas.Select(d => d.Text)));
    }

    [Theory]
    [InlineData("MAX_TOKENS", false)]
    [InlineData("MAX_TOKENS", true)]
    [InlineData("MALFORMED_FUNCTION_CALL", false)]
    [InlineData("MALFORMED_FUNCTION_CALL", true)]
    public async Task Gemini_does_not_run_function_calls_from_a_truncated_candidate(string finishReason, bool separateChunk)
    {
        var host = new FakeToolHost();
        // Valid JSON can still contain incomplete arguments; parsing them is not enough.
        var parts = new[] { new { functionCall = new { name = "files__read_file", args = new { path = "a" } } } };
        var stopped = JsonSerializer.Serialize(new
        {
            candidates = new[] { new { content = new { role = "model", parts }, finishReason } },
        });
        var finish = JsonSerializer.Serialize(new { candidates = new[] { new { finishReason } } });
        var handler = new Handler((n, _) => n > 1 ? Sse(GeminiParts(new { text = "done" }))
            : separateChunk ? Sse(GeminiParts(parts), finish) : Sse(stopped));
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("g"), "k");
        var backend = new GeminiBackend(new ConnectionProfile { Id = "g", Name = "Gemini", Type = BackendType.Gemini, Model = "gemini-3.8-flash", Tools = ToolMode.Inherit },
            new HttpClient(handler), secrets, _ => "", Log, host);

        var error = await Record.ExceptionAsync(() => Collect(backend.StreamAsync([U("read a.txt")], default)));

        Assert.Empty(host.Calls);
        Assert.Contains(finishReason, Assert.IsType<BackendException>(error).Message);
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task Gemini_runs_function_calls_and_echoes_the_models_parts()
    {
        var host = new FakeToolHost();
        var handler = new Handler((n, _) => n == 1
            ? Sse(GeminiParts(new { text = "Checking." }), GeminiParts(new { functionCall = new { name = "files__read_file", args = new { path = "a.txt" }, id = "fc1" }, thoughtSignature = "sig==" }),
                """{"candidates":[{"finishReason":"STOP"}]}""")
            : Sse(GeminiParts(new { text = "It says hi." })));
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("g"), "k");
        var b = new GeminiBackend(new ConnectionProfile { Id = "g", Name = "Gemini", Type = BackendType.Gemini, Model = "gemini-3.8-flash", Tools = ToolMode.Inherit },
            new HttpClient(handler), secrets, _ => "", Log, host);

        var text = await Collect(b.StreamAsync([U("read a.txt")], default));

        Assert.Equal(("files__read_file", """{"path":"a.txt"}"""), Assert.Single(host.Calls));
        Assert.EndsWith("It says hi.", text);
        var first = JsonDocument.Parse(handler.Bodies[0]).RootElement;
        Assert.Equal("files__read_file", first.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("name").GetString());
        Assert.True(first.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].TryGetProperty("parametersJsonSchema", out _));
        var contents = JsonDocument.Parse(handler.Bodies[1]).RootElement.GetProperty("contents").EnumerateArray().ToList();
        var model = contents[^2];
        Assert.Equal("model", model.GetProperty("role").GetString());
        Assert.Contains(model.GetProperty("parts").EnumerateArray(), p => p.TryGetProperty("thoughtSignature", out var sig) && sig.GetString() == "sig==");
        var response = contents[^1].GetProperty("parts")[0].GetProperty("functionResponse");
        Assert.Equal(("files__read_file", "fc1"), (response.GetProperty("name").GetString(), response.GetProperty("id").GetString()));
        Assert.Equal("files__read_file result", response.GetProperty("response").GetProperty("content").GetString());
    }
}
