using System.Net;
using System.Text;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends.Api;

/// <summary>Odd JSON shapes from proxies are skipped chunks, not exceptions.</summary>
public sealed class UnexpectedChunkShapesTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static async Task<string> Run(ConnectionProfile p, params string[] data)
    {
        var handler = new FixedHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(string.Concat(data.Select(d => $"data: {d}\n\n")), Encoding.UTF8, "text/event-stream"),
        });
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey(p.Id), "k");
        var log = new FileLog(Path.Combine(Path.GetTempPath(), "hotline-tests-x2.log"));
        IChatBackend b = p.Type == BackendType.Gemini
            ? new GeminiBackend(p, new HttpClient(handler), secrets, _ => "", log)
            : new OpenAiBackend(p, new HttpClient(handler), secrets, _ => "", log);
        var text = "";
        await foreach (var d in b.StreamAsync([new("1", ChatRole.User, "hi", [], Now)], default)) text += d.Text;
        return text;
    }

    private static Task<string> RunGemini(params string[] data)
        => Run(new ConnectionProfile { Id = "g", Name = "G", Type = BackendType.Gemini, Model = "gemini-3.8-flash" }, data);

    private static Task<string> RunOpenAi(params string[] data)
        => Run(new ConnectionProfile { Id = "o", Name = "O", Type = BackendType.OpenAiCompatible, Model = "m", Endpoint = "https://api.example.com/v1" }, data);

    private sealed class FixedHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond());
    }

    [Fact]
    public async Task Gemini_skips_chunks_that_are_not_the_expected_shape()
    {
        var text = await RunGemini("[1,2]", "\"str\"", "{\"candidates\":5}", "{\"candidates\":[{\"content\":{\"parts\":{}}}]}",
            "{\"promptFeedback\":7}", "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":5},{\"text\":\"ok\"}]}}]}");
        Assert.Equal("ok", text);
    }

    [Fact]
    public async Task OpenAi_skips_chunks_whose_root_is_not_an_object()
    {
        var text = await RunOpenAi("[1]", "42", "\"x\"", "{\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}", "[DONE]");
        Assert.Equal("hi", text);
    }
}
