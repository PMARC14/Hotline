using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Hotline.Core.Backends;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public sealed class LocalServersTests
{
    [Fact]
    public void Presets_create_named_local_connections()
    {
        var chat = new ChatSettings();
        var studio = ConnectionEditor.Add(chat, LocalServers.Presets[0]);
        var llama = ConnectionEditor.Add(chat, LocalServers.Presets[1]);
        Assert.Equal((BackendType.Local, "LM Studio", "http://127.0.0.1:1234/v1"), (studio.Type, studio.Name, studio.Endpoint));
        Assert.Equal((BackendType.Local, "llama.cpp", "http://127.0.0.1:8080/v1"), (llama.Type, llama.Name, llama.Endpoint));
        Assert.Same(studio, ConnectionEditor.FindLocal(chat, LocalServers.Presets[0]));
        Assert.Equal("LM Studio 2", ConnectionEditor.Add(chat, LocalServers.Presets[0]).Name);
    }

    [Fact]
    public async Task Localhost_reaches_an_IPv4_only_server_within_the_discovery_deadline()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = ServeModelsAsync(listener);
        using var http = OnlyPort(port);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var found = await new LocalServers(http).DiscoverAsync([$"http://localhost:{port}/v1"],
            ct: TestContext.Current.CancellationToken);
        watch.Stop();
        listener.Stop();
        await server;
        Assert.Contains(found, s => s.Endpoint.Port == port);
        Assert.True(watch.Elapsed < LocalServers.RequestTimeout + TimeSpan.FromMilliseconds(300), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Localhost_reaches_an_IPv6_only_server()
    {
        if (!Socket.OSSupportsIPv6) return;
        TcpListener listener;
        try { listener = new TcpListener(IPAddress.IPv6Loopback, 0); listener.Start(); }
        catch (SocketException) { return; }
        using (listener)
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = ServeModelsAsync(listener);
            using var http = OnlyPort(port);
            var found = await new LocalServers(http).DiscoverAsync([$"http://localhost:{port}/v1"], ct: TestContext.Current.CancellationToken);
            listener.Stop();
            await server;
            Assert.Contains(found, s => s.Endpoint.Port == port);
        }
    }

    /// <summary>
    /// The production discovery transport, for the test server's port only. Discovery also probes the presets
    /// (127.0.0.1:1234 and :8080); those are refused here, so the tests never reach a model server running on this PC.
    /// </summary>
    private static HttpClient OnlyPort(int port) => new(new PortFilter(port, LocalServers.CreateHttpClient()));

    private sealed class PortFilter(int port, HttpClient transport) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Port != port) throw new HttpRequestException("Not the test server.");
            var copy = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers) copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            return transport.SendAsync(copy, HttpCompletionOption.ResponseHeadersRead, ct);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) transport.Dispose();
            base.Dispose(disposing);
        }
    }

    // Answers every request with an empty OpenAI model list until the listener stops.
    private static async Task ServeModelsAsync(TcpListener listener)
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var buffer = new byte[4096];
                _ = await stream.ReadAsync(buffer);
                var body = "{\"data\":[]}"u8.ToArray();
                var head = System.Text.Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head);
                await stream.WriteAsync(body);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException or IOException) { }
    }

    [Fact]
    public void Plan_keeps_loopback_only_deduplicates_and_logs_rejections()
    {
        var problems = new List<string>();
        var plan = LocalServers.Plan([
            "http://127.0.0.1:1234/v1/", "https://localhost:9001", "http://[::1]:9002/custom/v1/",
            "http://example.com:1234/v1", "http://localhost.example.com:8080", "http://127.0.0.2:8080",
            "http://127.1:8080", "http://[::ffff:127.0.0.1]:8080", "http://localhost:11434/v1",
            "file://localhost/v1", "http://user:secret@localhost:9000", "http://localhost:9003/?key=secret",
        ], problems.Add);
        Assert.Equal([
            "http://127.0.0.1:1234/v1", "http://127.0.0.1:8080/v1", "https://localhost:9001/v1", "http://[::1]:9002/custom/v1",
        ], plan.Select(s => s.Endpoint.AbsoluteUri));
        var problem = Assert.Single(problems);
        Assert.Contains("ignored 9 entries", problem);
        Assert.DoesNotContain("secret", problem);
    }

    [Fact]
    public async Task Probes_concurrently_with_a_short_timeout_and_returns_only_model_lists()
    {
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liveReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new FakeHttp(async (uri, ct) =>
        {
            if (uri.Port == 1234)
            {
                using var registration = ct.Register(() => stalled.TrySetResult());
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            if (uri.Port == 8080)
            {
                Assert.False(stalled.Task.IsCompleted);
                liveReached.TrySetResult();
                return Json("""{"data":[]}""");
            }
            if (uri.Port == 9000) return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://example.com/v1/models") } };
            return Json("""{"status":"ok"}""");
        });
        using var http = new HttpClient(handler);
        var probes = new LocalServers(http).DiscoverAsync(["http://localhost:9000", "http://[::1]:9001/v1"],
            ct: TestContext.Current.CancellationToken);
        await liveReached.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        var server = Assert.Single(await probes.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.Equal("llama.cpp", server.Name);
        Assert.True(stalled.Task.IsCompletedSuccessfully);
        Assert.True(LocalServers.RequestTimeout <= TimeSpan.FromMilliseconds(500));
        Assert.Equal(4, handler.Seen.Count);
        Assert.All(handler.Seen, uri => Assert.Equal("/v1/models", uri.AbsolutePath));
    }

    [Fact]
    public async Task Discovery_bounds_concurrency_and_starts_no_new_probes_after_the_deadline()
    {
        using var handler = new FakeHttp(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Json("""{"data":[]}""");
        });
        using var http = new HttpClient(handler);
        var addresses = Enumerable.Range(29000, 12).Select(port => $"http://localhost:{port}/v1");

        Assert.Empty(await new LocalServers(http).DiscoverAsync(addresses, ct: TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.InRange(handler.Seen.Count, 2, 4);
    }

    [Fact]
    public async Task Context_metadata_keeps_the_configured_prefix_when_sending_a_key()
    {
        var paths = new List<string>();
        using var http = new HttpClient(new RecordingHandler(request =>
        {
            Assert.Equal("Bearer test-key", request.Headers.Authorization?.ToString());
            paths.Add(request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var profile = Local("http://localhost:9000/private/v1");
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey(profile.Id), "test-key");

        Assert.Null(await new LocalServers(http, secrets).ContextWindowAsync(profile));
        Assert.Equal(["/private/props", "/private/api/v0/models"], paths);
    }

    [Theory]
    [InlineData("""{"default_generation_settings":{"n_ctx":16384},"n_ctx":1024}""", 16384)]
    [InlineData("""{"default_generation_settings":{"n_ctx":"bad"},"n_ctx":8192}""", 8192)]
    [InlineData("""{"default_generation_settings":null,"n_ctx":0}""", null)]
    [InlineData("[]", null)]
    [InlineData("not JSON", null)]
    public void Reads_llama_context(string json, int? expected) => Assert.Equal(expected, LocalServers.ParseLlamaContext(json));

    [Theory]
    [InlineData("first", 8192)]
    [InlineData("second", 16384)]
    [InlineData("unknown", null)]
    [InlineData(null, 8192)]
    public void Reads_studio_context_for_the_selected_or_loaded_model(string? model, int? expected)
    {
        const string json = """
            {"data":[null,{"id":"second","max_context_length":16384,"loaded_context_length":0},
                {"id":"first","state":"loaded","max_context_length":32768,"loaded_context_length":8192}]}
            """;
        Assert.Equal(expected, LocalServers.ParseStudioContext(json, model));
    }

    [Fact]
    public void Studio_metadata_with_a_malformed_model_id_is_ignored()
    {
        const string json = """{"data":[{"id":"\ud800","max_context_length":32768}]}""";
        Assert.Null(LocalServers.ParseStudioContext(json, "a"));
    }

    [Fact]
    public async Task Context_is_cached_per_connection_and_tracks_endpoint_model_and_override()
    {
        using var handler = new FakeHttp((uri, _) => Task.FromResult(Json(uri.AbsolutePath == "/props"
            ? """{"n_ctx":16384}"""
            : """{"data":[{"id":"a","max_context_length":32768},{"id":"b","loaded_context_length":8192}]}""")));
        using var http = new HttpClient(handler);
        var servers = new LocalServers(http);
        var profile = Local("http://localhost:8080/v1");
        Assert.Equal(16384, await servers.ContextWindowAsync(profile));
        Assert.Equal(16384, await servers.ContextWindowAsync(profile));
        Assert.Equal(16384, await servers.ContextWindowAsync(Local(profile.Endpoint!, "other")));
        profile.Endpoint = "http://[::1]:1234/v1";
        profile.Model = "a";
        Assert.Equal(32768, await servers.ContextWindowAsync(profile));
        profile.Model = "b";
        Assert.Equal(8192, await servers.ContextWindowAsync(profile));
        profile.ContextWindow = 4096;
        Assert.Equal(4096, await servers.ContextWindowAsync(profile));
        Assert.Equal(["/props", "/props", "/api/v0/models", "/api/v0/models"], handler.Seen.Select(uri => uri.AbsolutePath));
    }

    [Fact]
    public async Task Context_failures_can_retry_and_other_hosts_are_never_queried()
    {
        var fails = true;
        using var handler = new FakeHttp((uri, _) => fails
            ? throw new HttpRequestException("offline")
            : Task.FromResult(Json("""{"n_ctx":8192}""")));
        using var http = new HttpClient(handler);
        var servers = new LocalServers(http);
        Assert.Null(await servers.ContextWindowAsync(Local("http://example.com:8080/v1")));
        Assert.Null(await servers.ContextWindowAsync(Local("http://localhost:11434/v1")));
        Assert.Empty(handler.Seen);
        var profile = Local("http://localhost:8080/v1");
        Assert.Null(await servers.ContextWindowAsync(profile));
        fails = false;
        Assert.Equal(8192, await servers.ContextWindowAsync(profile));
    }

    [Theory]
    [InlineData("http://localhost:1234/v1", "Developer", SocketError.ConnectionRefused)]
    [InlineData("http://[::1]:8080/v1", "llama-server -m model.gguf -c 16384", SocketError.ConnectionRefused)]
    [InlineData("http://127.0.0.1:9000/v1", "Start the local model server", SocketError.ConnectionRefused)]
    [InlineData("http://example.com:1234/v1", null, SocketError.ConnectionRefused)]
    [InlineData("http://localhost:1234/v1", null, SocketError.TimedOut)]
    public void Refused_connection_uses_product_help_for_loopback_only(string endpoint, string? expected, SocketError reason)
    {
        var error = new HttpRequestException("transport failed", new SocketException((int)reason));
        var message = LocalServers.RefusedMessage(Local(endpoint), error);
        if (expected is null) Assert.Null(message);
        else Assert.Contains(expected, message);
    }

    private static ConnectionProfile Local(string endpoint, string id = "local") => new() { Id = id, Type = BackendType.Local, Endpoint = endpoint };

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class FakeHttp(Func<Uri, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Seen { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Seen.Enqueue(uri);
            Assert.Equal(HttpMethod.Get, request.Method);
            return answer(uri, cancellationToken);
        }
    }
}
