using System.Net;
using System.Text;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using static Hotline.Core.Tests.TestStreams;

namespace Hotline.Core.Tests.Backends.Api;

public sealed class ApiErrorPrivacyTests : TempDirTest
{
    private const string Key = "grain.Join.4f8a2c91"; // opaque, and as long as real keys (short placeholders aren't redacted)
    private const string Message = $"API key {Key} rejected. Check gateway settings for {Key}.";
    private const string Body = $$$"""{"type":"error","error":{"type":"authentication_error","message":"{{{Message}}}"}}""";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(BackendType.OpenAiCompatible)]
    [InlineData(BackendType.Gemini)]
    public async Task Chat_HTTP_errors_redact_the_exact_request_key_and_keep_the_error_kind(BackendType type)
    {
        using var http = new HttpClient(new RecordingHandler(request =>
        {
            Assert.Equal(Key, type == BackendType.Gemini ? request.Headers.GetValues("x-goog-api-key").Single() : request.Headers.Authorization?.Parameter);
            return Error(HttpStatusCode.BadRequest, Body);
        }));
        await using var backend = Backend(type, http);

        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(backend.StreamAsync([TestMsg.U("1", "hi")], Cancellation)));

        Assert.Equal(BackendErrorKind.Unauthorized, ex.Kind);
        AssertRedacted(ex);
    }

    [Theory]
    [InlineData(BackendType.OpenAiCompatible)]
    [InlineData(BackendType.Gemini)]
    public async Task Chat_stream_errors_redact_the_exact_request_key(BackendType type)
    {
        using var http = new HttpClient(new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"data: {Body}\n\n", Encoding.UTF8, "text/event-stream"),
        }));
        await using var backend = Backend(type, http);

        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(backend.StreamAsync([TestMsg.U("1", "hi")], Cancellation)));

        AssertRedacted(ex);
    }

    [Fact]
    public async Task Chat_HTTP_fallback_errors_redact_the_reason_phrase()
    {
        using var http = new HttpClient(new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            ReasonPhrase = Message,
            Content = new StringContent("{}"),
        }));
        await using var backend = Backend(BackendType.OpenAiCompatible, http);

        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(backend.StreamAsync([TestMsg.U("1", "hi")], Cancellation)));

        AssertRedacted(ex);
    }

    [Fact]
    public async Task Model_list_errors_redact_the_body_and_reason_phrase()
    {
        using var http = new HttpClient(new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            ReasonPhrase = $"Gateway refused {Key}",
            Content = new StringContent(Body, Encoding.UTF8, "application/json"),
        }));
        var catalog = new ModelCatalog(http, Secrets(), (_, _) => Task.FromResult(""), TimeProvider.System);

        var ex = await Assert.ThrowsAsync<ModelListException>(() => catalog.TestAsync(Profile(BackendType.OpenAiCompatible), Cancellation));

        AssertRedacted(ex);
    }

    [Fact]
    public async Task Anthropic_SDK_errors_redact_the_exact_request_key_from_the_exception()
    {
        using var http = new HttpClient(new RecordingHandler(request =>
        {
            Assert.Equal(Key, Assert.Single(request.Headers.GetValues("x-api-key")));
            return Error(HttpStatusCode.Unauthorized, Body);
        }));
        await using var backend = Backend(BackendType.Anthropic, http);

        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(backend.StreamAsync([TestMsg.U("1", "hi")], Cancellation)));

        Assert.Equal(BackendErrorKind.Unauthorized, ex.Kind);
        AssertRedacted(ex);
    }

    private static void AssertRedacted(Exception ex)
    {
        Assert.DoesNotContain(Key, ex.ToString(), StringComparison.Ordinal);
        Assert.Contains("Check gateway settings", ex.Message);
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static ConnectionProfile Profile(BackendType type) => new() { Id = "api", Name = "Test API", Type = type, Model = "model" };

    private IChatBackend Backend(BackendType type, HttpClient http)
    {
        var profile = Profile(type);
        var log = new FileLog(Path.Combine(_dir, "hotline.log"));
        return type switch
        {
            BackendType.Anthropic => new AnthropicBackend(profile, http, Secrets(), _ => "", log),
            BackendType.Gemini => new GeminiBackend(profile, http, Secrets(), _ => "", log),
            _ => new OpenAiBackend(profile, http, Secrets(), _ => "", log),
        };
    }

    private static InMemorySecretStore Secrets()
    {
        var store = new InMemorySecretStore();
        store.Set(SecretKeys.ApiKey("api"), Key);
        return store;
    }
}
