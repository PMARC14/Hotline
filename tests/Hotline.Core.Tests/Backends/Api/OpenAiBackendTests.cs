using static Hotline.Core.Tests.TestStreams;
using static Hotline.Core.Tests.TestMsg;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends.Api;

public sealed class OpenAiBackendTests : TempDirTest
{

    private static HttpResponseMessage Sse(params string[] data) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(data.Select(d => $"data: {d}\n\n")), Encoding.UTF8, "text/event-stream"),
    };

    private static string Chunk(string text) => JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = text } } } });

    private (OpenAiBackend, RecordingHandler, InMemorySecretStore) New(ConnectionProfile profile, Func<HttpRequestMessage, string, HttpResponseMessage> respond)
    {
        var handler = new RecordingHandler(respond);
        var secrets = new InMemorySecretStore();
        return (new OpenAiBackend(profile, new HttpClient(handler), secrets, _ => "Be brief.", new FileLog(Path.Combine(_dir, "h.log"))), handler, secrets);
    }

    [Fact]
    public async Task Reports_the_usage_chunk_that_has_no_choices()
    {
        var (b, _, secrets) = New(new ConnectionProfile { Id = "oa", Name = "OpenAI", Type = BackendType.OpenAiCompatible, Endpoint = "https://api.openai.com/v1", Model = "gpt-x" },
            (_, _) => Sse(Chunk("Hi"), """{"choices":[{"delta":{},"finish_reason":"stop"}]}""",
                """{"choices":[],"usage":{"prompt_tokens":700,"completion_tokens":20,"total_tokens":720}}""", "[DONE]"));
        secrets.Set(SecretKeys.ApiKey("oa"), "sk-test");
        var deltas = new List<ChatDelta>();
        await foreach (var d in b.StreamAsync([U("1", "hi")], default)) deltas.Add(d);
        Assert.Equal("Hi", string.Concat(deltas.Select(d => d.Text)));
        Assert.Equal(new TokenUsage(720, null), deltas.Single(d => d.Usage is not null).Usage);
    }

    [Fact]
    public async Task Streams_chat_completions_with_system_prompt_history_and_key()
    {
        var (b, handler, secrets) = New(new ConnectionProfile { Id = "oa", Name = "OpenRouter", Type = BackendType.OpenAiCompatible, Endpoint = "https://openrouter.ai/api/v1/", Model = "x/model", Effort = "high" },
            (_, _) => Sse(Chunk("Hel"), Chunk("lo"), """{"choices":[{"delta":{},"finish_reason":"stop"}]}""", "[DONE]"));
        secrets.Set(SecretKeys.ApiKey("oa"), "sk-test");
        var text = await Collect(b.StreamAsync([U("1", "hi"), A("2", "hey"), U("3", "again")], default));
        Assert.Equal("Hello", text);
        var (request, body) = Assert.Single(handler.Seen);
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer sk-test", request.Headers.Authorization!.ToString());
        var json = JsonDocument.Parse(body).RootElement;
        Assert.True(json.GetProperty("stream").GetBoolean());
        Assert.Equal("x/model", json.GetProperty("model").GetString());
        Assert.Equal("high", json.GetProperty("reasoning_effort").GetString());
        var messages = json.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(["system", "user", "assistant", "user"], messages.Select(m => m.GetProperty("role").GetString()));
        Assert.Equal("Be brief.", messages[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Null_fields_from_a_proxy_are_skipped_not_fatal()
    {
        // vLLM / LiteLLM-style proxies send "delta": null on the last chunk, or null ids and functions.
        var (b, _, _) = New(new ConnectionProfile { Id = "l", Type = BackendType.Local, Model = "qwen" }, (_, _) => Sse(Chunk("ok"),
            """{"choices":[{"delta":null,"finish_reason":"stop"}]}""",
            """{"choices":[{"delta":{"content":null,"tool_calls":[{"index":0,"id":null,"function":null}]}}]}""",
            """{"choices":[null]}""", "[DONE]"));
        Assert.Equal("ok", await Collect(b.StreamAsync([U("1", "hi")], default)));
    }

    [Fact]
    public async Task Images_go_as_data_urls_in_content_parts()
    {
        var (b, handler, _) = New(new ConnectionProfile { Id = "l", Type = BackendType.Local, Model = "qwen" }, (_, _) => Sse(Chunk("ok"), "[DONE]"));
        await Collect(b.StreamAsync([U("1", "what is this", new Attachment("a", "x.png", AttachmentKind.Image, "image/png", [1, 2]))], default));
        var content = JsonDocument.Parse(handler.Seen[0].Body).RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(new byte[] { 1, 2 }), content[1].GetProperty("image_url").GetProperty("url").GetString());
    }

    [Fact]
    public async Task Pdfs_go_as_file_parts_with_a_data_url_on_openai_compatible_connections()
    {
        var (b, handler, secrets) = New(new ConnectionProfile { Id = "oa", Name = "OpenAI", Type = BackendType.OpenAiCompatible, Model = "gpt-x" },
            (_, _) => Sse(Chunk("ok"), "[DONE]"));
        secrets.Set(SecretKeys.ApiKey("oa"), "sk-test");
        Assert.True(b.Capabilities.Documents);
        var pdf = new Attachment("d", "plan.pdf", AttachmentKind.Document, "application/pdf", [37, 80, 68, 70]);
        await Collect(b.StreamAsync([U("1", "summarize", pdf)], default));
        var content = JsonDocument.Parse(handler.Seen[0].Body).RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal("summarize", content[0].GetProperty("text").GetString());
        Assert.Equal("file", content[1].GetProperty("type").GetString());
        var file = content[1].GetProperty("file");
        Assert.Equal("plan.pdf", file.GetProperty("filename").GetString());
        Assert.Equal("data:application/pdf;base64," + Convert.ToBase64String(new byte[] { 37, 80, 68, 70 }), file.GetProperty("file_data").GetString());
    }

    [Fact]
    public void Local_servers_dont_take_pdfs()
    {
        var (b, _, _) = New(new ConnectionProfile { Id = "l", Type = BackendType.Local }, (_, _) => Sse("[DONE]"));
        Assert.False(b.Capabilities.Documents);
    }

    [Fact]
    public void Preparing_a_message_defers_image_encoding_until_the_provider_uses_it()
    {
        var bytes = new byte[256 * 1024];
        ChatMessage[] conversation = [U("1", "what is this", new Attachment("a", "x.png", AttachmentKind.Image, "image/png", bytes))];

        var before = GC.GetAllocatedBytesForCurrentThread();
        var message = ApiRequestPolicy.PrepareConversation(conversation).Single();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Single(message.Images);
        // The message metadata fits comfortably below the size of the image's Base64 string.
        Assert.InRange(allocated, 0, bytes.Length);
    }

    [Fact]
    public async Task Local_server_needs_no_key_or_model()
    {
        var (b, handler, _) = New(new ConnectionProfile { Id = "l", Type = BackendType.Local }, (_, _) => Sse(Chunk("ok"), "[DONE]"));
        Assert.Equal("ok", await Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Equal("http://127.0.0.1:8080/v1/chat/completions", handler.Seen[0].Request.RequestUri!.ToString());
        Assert.Null(handler.Seen[0].Request.Headers.Authorization);
    }

    [Fact]
    public async Task Hosted_api_without_key_or_model_is_not_configured()
    {
        var (b, handler, _) = New(new ConnectionProfile { Id = "oa", Name = "OpenAI", Type = BackendType.OpenAiCompatible, Model = "gpt-x" }, (_, _) => Sse("[DONE]"));
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Equal(BackendErrorKind.NotConfigured, ex.Kind);
        Assert.Contains("API key", ex.Message);
        var (b2, _, s2) = New(new ConnectionProfile { Id = "oa", Name = "OpenAI", Type = BackendType.OpenAiCompatible }, (_, _) => Sse("[DONE]"));
        s2.Set(SecretKeys.ApiKey("oa"), "k");
        Assert.Contains("model", (await Assert.ThrowsAsync<BackendException>(() => Collect(b2.StreamAsync([U("1", "hi")], default)))).Message);
        Assert.Empty(handler.Seen);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, BackendErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests, BackendErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, BackendErrorKind.ServerDown)]
    [InlineData(HttpStatusCode.BadRequest, BackendErrorKind.Failed)]
    public async Task Http_errors_map_to_kinds_with_the_servers_message(HttpStatusCode code, BackendErrorKind kind)
    {
        var (b, _, s) = New(new ConnectionProfile { Id = "oa", Name = "X", Type = BackendType.OpenAiCompatible, Model = "m" },
            (_, _) => new HttpResponseMessage(code)
            {
                Content = new StringContent("""{"error":{"message":"model not found: m"}}"""),
                // Retried statuses are retried at once: the 2 s and 4 s back-off has its own test (ApiStreamingTests).
                Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero) },
            });
        s.Set(SecretKeys.ApiKey("oa"), "k");
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Equal(kind, ex.Kind);
        if (kind == BackendErrorKind.Failed) Assert.Contains("model not found", ex.Message);
    }

    [Fact]
    public async Task Refused_local_server_is_server_down_with_startup_help()
    {
        var (b, _, _) = New(new ConnectionProfile { Id = "l", Name = "llama", Type = BackendType.Local },
            (_, _) => throw new HttpRequestException("transport failed", new SocketException((int)SocketError.ConnectionRefused)));
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Equal(BackendErrorKind.ServerDown, ex.Kind);
        Assert.Contains("127.0.0.1:8080", ex.Message);
        Assert.Contains("llama-server -m model.gguf -c 16384", ex.Message);
    }

    [Fact]
    public async Task Error_in_the_stream_is_reported()
    {
        var (b, _, _) = New(new ConnectionProfile { Id = "l", Type = BackendType.Local }, (_, _) => Sse(Chunk("par"), """{"error":{"message":"context length exceeded"}}"""));
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Contains("context length", ex.Message);
    }

    [Fact]
    public async Task Key_is_never_sent_over_plain_http_to_another_host()
    {
        var (b, handler, s) = New(new ConnectionProfile { Id = "oa", Name = "X", Type = BackendType.OpenAiCompatible, Model = "m", Endpoint = "http://example.com/v1" }, (_, _) => Sse("[DONE]"));
        s.Set(SecretKeys.ApiKey("oa"), "k");
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Contains("https", ex.Message);
        Assert.Empty(handler.Seen);
    }
}
