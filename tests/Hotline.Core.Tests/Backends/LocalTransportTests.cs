using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public sealed class LocalTransportTests : TempDirTest
{
    [Theory]
    [InlineData(BackendType.Local, false)]
    [InlineData(BackendType.Local, true)]
    [InlineData(BackendType.OpenAiCompatible, false)]
    [InlineData(BackendType.OpenAiCompatible, true)]
    [InlineData(BackendType.Anthropic, false)]
    [InlineData(BackendType.Anthropic, true)]
    [InlineData(BackendType.Gemini, false)]
    [InlineData(BackendType.Gemini, true)]
    public async Task Keyed_loopback_api_requests_bypass_the_configured_proxy(BackendType type, bool chat)
    {
        var (modelList, answer, keyHeader) = type switch
        {
            BackendType.Anthropic => ("""{"data":[{"id":"direct","display_name":"Direct"}]}""",
                "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"direct\"}}\n\n",
                "x-api-key: fake-test-key"),
            BackendType.Gemini => ("""{"models":[{"name":"models/direct","supportedGenerationMethods":["generateContent"]}]}""",
                "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"direct\"}]},\"finishReason\":\"STOP\"}]}\n\n",
                "x-goog-api-key: fake-test-key"),
            _ => ("""{"data":[{"id":"direct"}]}""",
                "data: {\"choices\":[{\"delta\":{\"content\":\"direct\"}}]}\n\ndata: [DONE]\n\n",
                "Authorization: Bearer fake-test-key"),
        };
        var contentType = chat ? "text/event-stream" : "application/json";
        var reply = chat ? answer : modelList;
        await using var server = new LoopbackServer(reply, contentType);
        await using var proxy = new LoopbackServer(reply, contentType);
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy(proxy.Origin), AllowAutoRedirect = false });
        var profile = new ConnectionProfile
        {
            Id = "test", Name = "Test", Type = type, Model = "model",
            Endpoint = new UriBuilder(server.Origin) { Host = "localhost", Path = "/v1" }.Uri.AbsoluteUri,
        };
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey(profile.Id), "fake-test-key");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        if (chat)
        {
            await using var backend = BackendFactory.Create(profile, http, secrets, _ => "", new FileLog(null))!;
            var text = new StringBuilder();
            await foreach (var delta in backend.StreamAsync([new ChatMessage("1", ChatRole.User, "hello", [], DateTimeOffset.UnixEpoch)], limit.Token))
                text.Append(delta.Text);
            Assert.Equal("direct", text.ToString());
        }
        else
        {
            var catalog = new ModelCatalog(http, secrets, (_, _) => throw new NotSupportedException(), TimeProvider.System);
            Assert.Equal("direct", Assert.Single(await catalog.GetAsync(profile, refresh: true, limit.Token)).Id);
        }

        Assert.Empty(proxy.Requests);
        Assert.Single(server.Requests);
        Assert.Contains(server.Headers, header => header.Equals(keyHeader, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selected_loopback_server_lists_models_and_chats_without_the_configured_proxy(bool chat)
    {
        const string modelList = """{"data":[{"id":"direct"}]}""";
        const string proxyList = """{"data":[{"id":"proxy"}]}""";
        const string answer = "data: {\"choices\":[{\"delta\":{\"content\":\"direct\"}}]}\n\ndata: [DONE]\n\n";
        const string proxyAnswer = "data: {\"choices\":[{\"delta\":{\"content\":\"proxy\"}}]}\n\ndata: [DONE]\n\n";
        var contentType = chat ? "text/event-stream" : "application/json";
        await using var server = new LoopbackServer(chat ? answer : modelList, contentType);
        await using var proxy = new LoopbackServer(chat ? proxyAnswer : proxyList, contentType);
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy(proxy.Origin), AllowAutoRedirect = false });
        var profile = ConnectionEditor.Add(new ChatSettings(), new LocalServer("Discovered",
            new UriBuilder(server.Origin) { Host = "localhost", Path = "/v1" }.Uri));
        var secrets = new InMemorySecretStore();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        if (chat)
        {
            var deps = new BackendDeps(new FakeLineProcessFactory(), new AgyWorkspace(_dir, new ManualTimeProvider()),
                new FileLog(Path.Combine(_dir, "h.log")), _ => false, null, null, _ => "", _dir, secrets, http);
            var backend = BackendFactory.Create(profile, deps)!;
            var text = new StringBuilder();
            await foreach (var delta in backend.StreamAsync([new ChatMessage("1", ChatRole.User, "hello", [], DateTimeOffset.UnixEpoch)], limit.Token))
                text.Append(delta.Text);
            Assert.Equal("direct", text.ToString());
        }
        else
        {
            var catalog = new ModelCatalog(http, secrets, (_, _) => throw new NotSupportedException(), TimeProvider.System);
            var models = await catalog.GetAsync(profile, refresh: true, limit.Token);
            Assert.Equal("direct", Assert.Single(models).Id);
        }
        Assert.Single(server.Requests);
        Assert.Empty(proxy.Requests);
    }

    [Theory]
    [InlineData("localhost", 11434)]
    [InlineData("loopback", 0)]
    [InlineData("loopback", 11434)]
    [InlineData("127.0.0.1", 11434)]
    public async Task A_configured_loopback_connection_works_on_any_loopback_host_and_port_without_the_proxy(string host, int port)
    {
        LoopbackServer server;
        try { server = new LoopbackServer("""{"data":[{"id":"direct"}]}""", "application/json", port: port); }
        catch (SocketException) { Assert.Skip($"Port {port} is in use on this PC."); return; }
        await using var _ = server;
        await using var proxy = new LoopbackServer("""{"data":[{"id":"proxy"}]}""", "application/json");
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy(proxy.Origin), AllowAutoRedirect = false });
        var profile = new ConnectionProfile
        {
            Id = "test", Name = "Test", Type = BackendType.OpenAiCompatible, Model = "model",
            Endpoint = new UriBuilder(server.Origin) { Host = host, Path = "/v1" }.Uri.AbsoluteUri,
        };
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey(profile.Id), "fake-test-key");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));

        var catalog = new ModelCatalog(http, secrets, (_, _) => throw new NotSupportedException(), TimeProvider.System);
        Assert.Equal("direct", Assert.Single(await catalog.GetAsync(profile, refresh: true, limit.Token)).Id);
        Assert.Single(server.Requests);
        Assert.Empty(proxy.Requests);
    }

    [Fact]
    public async Task Discovery_transport_still_refuses_the_ollama_port_and_non_loopback_names()
    {
        using var http = LocalServers.CreateHttpClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://127.0.0.1:11434/v1/models", TestContext.Current.CancellationToken));
        // A name that isn't loopback must be refused before any connection (System.Uri itself maps "loopback" to the loopback
        // address, so that name proves nothing; this one must not depend on what listens on this PC).
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://model-server.invalid:8080/v1/models", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Production_discovery_transport_does_not_follow_loopback_redirects()
    {
        await using var target = new LoopbackServer("""{"data":[]}""", "application/json");
        await using var source = new LoopbackServer("", "text/plain", new Uri(target.Origin, "/v1/models"));
        using var http = LocalServers.CreateHttpClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));

        using var response = await http.GetAsync(new Uri(source.Origin, "/v1/models"), limit.Token);

        Assert.Single(source.Requests);
        Assert.Empty(target.Requests);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    private sealed class LoopbackServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serve;

        public Uri Origin { get; }
        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<string> Headers { get; } = new();

        public LoopbackServer(string body, string contentType, Uri? redirect = null, int port = 0)
        {
            _listener = new(IPAddress.Loopback, port);
            _listener.Start();
            Origin = new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            var status = redirect is null ? "200 OK" : "302 Found";
            var location = redirect is null ? "" : $"Location: {redirect}\r\n";
            var response = Encoding.UTF8.GetBytes($"HTTP/1.1 {status}\r\n{location}Content-Type: {contentType}\r\n" +
                $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}");
            _serve = ServeOnceAsync(response, _stop.Token);
        }

        private async Task ServeOnceAsync(byte[] response, CancellationToken ct)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(ct);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                if (await reader.ReadLineAsync(ct) is not { } request) return;
                Requests.Enqueue(request);
                var contentLength = 0;
                while (await reader.ReadLineAsync(ct) is { Length: > 0 } header)
                {
                    Headers.Enqueue(header);
                    if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        contentLength = int.Parse(header["Content-Length:".Length..]);
                }
                if (contentLength > 0) await reader.ReadBlockAsync(new char[contentLength], ct);
                await stream.WriteAsync(response, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try { await _serve; }
            finally
            {
                _listener.Stop();
                _stop.Dispose();
            }
        }
    }
}
