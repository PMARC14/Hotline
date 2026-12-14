using System.Net.Sockets;
using System.Net;
using System.Text;
using Hotline.Core.Backends.Api;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public class ModelCatalogTests
{
    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body) };

    private static (ModelCatalog, RecordingHandler, InMemorySecretStore, ManualTimeProvider) New(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var http = new RecordingHandler(respond);
        var secrets = new InMemorySecretStore();
        var clock = new ManualTimeProvider();
        var client = new HttpClient(http);
        return (new ModelCatalog(client, secrets, (_, _) => Task.FromResult("m1\tModel One\n"), clock) { LoopbackHttp = client }, http, secrets, clock);
    }

    [Fact]
    public async Task OpenAi_compatible_sends_bearer_key_to_endpoint_models()
    {
        var (catalog, http, secrets, _) = New(_ => Json("""{"data":[{"id":"gpt-x"}]}"""));
        var p = new ConnectionProfile { Id = "oa", Type = BackendType.OpenAiCompatible, Endpoint = "https://api.example.com/v1/" };
        secrets.Set(SecretKeys.ApiKey("oa"), "sk-test");
        var models = await catalog.GetAsync(p, refresh: false, default);
        Assert.Equal("gpt-x", Assert.Single(models).Id);
        Assert.Equal("https://api.example.com/v1/models", http.Requests[0].RequestUri!.ToString());
        Assert.Equal("Bearer sk-test", http.Requests[0].Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Gemini_uses_goog_header_and_default_endpoint()
    {
        var (catalog, http, secrets, _) = New(_ => Json("""{"models":[]}"""));
        secrets.Set(SecretKeys.ApiKey("g"), "AIza");
        await catalog.GetAsync(new ConnectionProfile { Id = "g", Type = BackendType.Gemini }, false, default);
        Assert.StartsWith("https://generativelanguage.googleapis.com/v1beta/models", http.Requests[0].RequestUri!.ToString());
        Assert.Equal("AIza", http.Requests[0].Headers.GetValues("x-goog-api-key").Single());
    }

    [Fact]
    public async Task Anthropic_sends_key_and_version()
    {
        var (catalog, http, secrets, _) = New(_ => Json("""{"data":[]}"""));
        secrets.Set(SecretKeys.ApiKey("a"), "sk-ant");
        await catalog.GetAsync(new ConnectionProfile { Id = "a", Type = BackendType.Anthropic }, false, default);
        Assert.Equal("sk-ant", http.Requests[0].Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", http.Requests[0].Headers.GetValues("anthropic-version").Single());
    }

    [Fact]
    public async Task Missing_required_key_is_reported_without_calling()
    {
        var (catalog, http, _, _) = New(_ => Json("{}"));
        var ex = await Assert.ThrowsAsync<ModelListException>(() => catalog.GetAsync(new ConnectionProfile { Id = "g", Type = BackendType.Gemini }, false, default));
        Assert.Contains("API key", ex.Message);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Local_endpoint_works_without_key()
    {
        var (catalog, http, _, _) = New(_ => Json("""{"data":[{"id":"qwen"}]}"""));
        var models = await catalog.GetAsync(new ConnectionProfile { Id = "l", Type = BackendType.Local }, false, default);
        Assert.Equal("qwen", Assert.Single(models).Id);
        Assert.Null(http.Requests[0].Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "rejected")]
    [InlineData(null, "reach")] // the server can't be reached at all
    public async Task Unauthorized_and_unreachable_servers_are_reported(HttpStatusCode? status, string expected)
    {
        var (catalog, _, secrets, _) = New(_ => status is { } code ? Json("""{"error":"bad key"}""", code) : throw new HttpRequestException("connection refused"));
        secrets.Set(SecretKeys.ApiKey("oa"), "bad");
        var ex = await Assert.ThrowsAsync<ModelListException>(() =>
            catalog.GetAsync(new ConnectionProfile { Id = "oa", Type = status is null ? BackendType.Local : BackendType.OpenAiCompatible }, false, default));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task Cache_ignores_connection_id_case_but_preserves_endpoint_path_case()
    {
        var ct = TestContext.Current.CancellationToken;
        var (catalog, http, _, _) = New(_ => Json("""{"data":[{"id":"x"}]}"""));
        var p = new ConnectionProfile { Id = "Claude", Type = BackendType.Local, Endpoint = "http://localhost/v1" };
        var first = await catalog.GetAsync(p, false, ct);
        p.Id = "CLAUDE";
        Assert.Same(first, await catalog.GetAsync(p, false, ct));
        Assert.Single(http.Requests);
        p.Endpoint = "http://localhost/V1";
        await catalog.GetAsync(p, false, ct);
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task Results_are_cached_until_refresh_or_ttl()
    {
        var (catalog, http, _, clock) = New(_ => Json("""{"data":[{"id":"x"}]}"""));
        var p = new ConnectionProfile { Id = "l", Type = BackendType.Local };
        await catalog.GetAsync(p, false, default);
        await catalog.GetAsync(p, false, default);
        Assert.Single(http.Requests);
        await catalog.GetAsync(p, refresh: true, default);
        Assert.Equal(2, http.Requests.Count);
        clock.Advance(TimeSpan.FromMinutes(11));
        await catalog.GetAsync(p, false, default);
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task Agy_uses_cli_runner_and_claude_code_uses_aliases()
    {
        var (catalog, _, _, _) = New(_ => Json("{}"));
        Assert.Equal("m1", Assert.Single(await catalog.GetAsync(new ConnectionProfile { Id = "agy", Type = BackendType.Antigravity }, false, default)).Id);
        Assert.Contains(await catalog.GetAsync(new ConnectionProfile { Id = "cc", Type = BackendType.ClaudeCode }, false, default), m => m.Id == "sonnet");
    }

    [Fact]
    public async Task The_plain_http_refusal_is_localized()
    {
        var (catalog, _, secrets, _) = New(_ => Json("""{"data":[]}"""));
        secrets.Set(SecretKeys.ApiKey("oa"), "sk");
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("de");
            var ex = await Assert.ThrowsAsync<ModelListException>(() => catalog.GetAsync(
                new ConnectionProfile { Id = "oa", Name = "X", Type = BackendType.OpenAiCompatible, Endpoint = "http://example.com/v1" }, false, default));
            Assert.Contains("unverschlüsseltes", ex.Message);
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public async Task Key_is_never_sent_over_plain_http_to_another_host()
    {
        var (catalog, http, secrets, _) = New(_ => Json("""{"data":[]}"""));
        secrets.Set(SecretKeys.ApiKey("oa"), "sk");
        var ex = await Assert.ThrowsAsync<ModelListException>(() => catalog.GetAsync(
            new ConnectionProfile { Id = "oa", Name = "X", Type = BackendType.OpenAiCompatible, Endpoint = "http://example.com/v1" }, false, default));
        Assert.Contains("https", ex.Message);
        Assert.Empty(http.Requests);
        secrets.Set(SecretKeys.ApiKey("l"), "sk");
        await catalog.GetAsync(new ConnectionProfile { Id = "l", Type = BackendType.Local, Endpoint = "http://127.0.0.1:8080/v1" }, false, default); // loopback ok
    }

    // ---- Test connection (Settings › AI connections) ------------------------------------------

    [Fact]
    public async Task Test_connection_includes_local_startup_help_on_refusal()
    {
        var (catalog, _, _, _) = New(_ => throw new HttpRequestException("transport failed", new SocketException((int)SocketError.ConnectionRefused)));
        var profile = new ConnectionProfile { Id = "studio", Type = BackendType.Local, Endpoint = "http://localhost:1234/v1" };
        var ex = await Assert.ThrowsAsync<ModelListException>(() => catalog.TestAsync(profile, TestContext.Current.CancellationToken));
        Assert.Contains("Developer › Start server", ex.Message);
    }

    [Fact]
    public async Task Test_connection_reports_the_model_count_and_the_chosen_model()
    {
        var (catalog, _, secrets, _) = New(_ => Json("""{"data":[{"id":"gpt-x"},{"id":"gpt-y"}]}"""));
        secrets.Set(SecretKeys.ApiKey("oa"), "sk-test");
        ConnectionProfile P(string? model) => new() { Id = "oa", Name = "OpenAI", Type = BackendType.OpenAiCompatible, Model = model };
        Assert.Equal("Connected: 2 models, including gpt-y.", await catalog.TestAsync(P("gpt-y"), default));
        Assert.Equal("Connected: 2 models, but gpt-z isn't one of them.", await catalog.TestAsync(P("gpt-z"), default));
        Assert.Equal("Connected: 2 models.", await catalog.TestAsync(P(null), default));
    }

    [Fact]
    public async Task Test_connection_never_uses_a_cached_list()
    {
        var calls = 0;
        var (catalog, _, secrets, _) = New(_ => { calls++; return Json("""{"data":[]}"""); });
        secrets.Set(SecretKeys.ApiKey("oa"), "sk-test");
        var p = new ConnectionProfile { Id = "oa", Name = "OpenAI", Type = BackendType.OpenAiCompatible };
        await catalog.GetAsync(p, refresh: false, default);
        await catalog.TestAsync(p, default);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Errors_carry_the_servers_message_but_never_the_key()
    {
        var (catalog, _, secrets, _) = New(_ => Json("""{"error":{"code":400,"message":"API key not valid. Please pass a valid API key."}}""", HttpStatusCode.BadRequest));
        secrets.Set(SecretKeys.ApiKey("g"), "AIza-secret");
        var ex = await Assert.ThrowsAsync<ModelListException>(() => catalog.TestAsync(new ConnectionProfile { Id = "g", Name = "Gemini API", Type = BackendType.Gemini }, default));
        Assert.Contains("API key not valid", ex.Message);
        Assert.DoesNotContain("AIza-secret", ex.Message);
    }

    [Fact]
    public void Model_check_message_for_a_connection_without_a_model_list()
    {
        Assert.Equal("Connected: 0 models.", ModelCatalog.Describe([], null));
        Assert.StartsWith("This connection doesn't list models", ModelCatalog.Describe([], null, listsModels: false));
        Assert.StartsWith("Using gpt-5.5", ModelCatalog.Describe([], "gpt-5.5", listsModels: false));
    }

    [Fact]
    public async Task Concurrent_lookups_share_the_cache_without_errors()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"a"}]}""") });
        using var client = new HttpClient(handler);
        var catalog = new ModelCatalog(client, new InMemorySecretStore(), (_, _) => Task.FromResult(""), TimeProvider.System) { LoopbackHttp = client };
        var tasks = Enumerable.Range(0, 200).Select(i => Task.Run(() => catalog.GetAsync(
            new ConnectionProfile { Id = $"c{i % 20}", Name = "L", Type = BackendType.Local, Endpoint = "http://localhost:1/v1" }, i % 3 == 0, default)));
        foreach (var models in await Task.WhenAll(tasks)) Assert.Equal("a", Assert.Single(models).Id);
    }
}
