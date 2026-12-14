using System.Net;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

/// <summary>A saved "endpoint" that is not text must never fall back to the type's default (public) endpoint.</summary>
public sealed class EndpointWrongTypeTests : TempDirTest
{
    private sealed class CountingSecrets : ISecretStore
    {
        public int Reads { get; private set; }
        public string? Get(string key) { Reads++; return "fake-test-key"; }
        public void Set(string key, string? value) { }
    }

    private ConnectionProfile LoadProfile(string type)
    {
        var store = new SettingsStore(_dir);
        Directory.CreateDirectory(store.ConnectionsDirectory);
        File.WriteAllText(store.FilePath, """{"version":1}""");
        File.WriteAllText(store.ConnectionPath("private"),
            $$"""{"version":1,"type":"{{type}}","name":"Private","model":"saved","endpoint":42}""");
        var profile = Assert.Single(store.Load().Chat.Connections);
        Assert.True(profile.EndpointHasWrongType);
        return profile;
    }

    [Theory]
    [InlineData("openAiCompatible")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Backend_sends_fail_before_any_request_or_credential_read(string type)
    {
        var profile = LoadProfile(type);
        var secrets = new CountingSecrets();
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(handler);
        await using var backend = BackendFactory.Create(profile, http, secrets, _ => "", new FileLog(null))!;

        await Assert.ThrowsAsync<BackendException>(async () =>
        {
            await foreach (var _ in backend.StreamAsync(
                [new ChatMessage("1", ChatRole.User, "hello", [], DateTimeOffset.UnixEpoch)], TestContext.Current.CancellationToken)) { }
        });
        Assert.Empty(handler.Requests);
        Assert.Equal(0, secrets.Reads);
    }

    [Theory]
    [InlineData("openAiCompatible")]
    [InlineData("anthropic")]
    [InlineData("gemini")]
    public async Task Model_catalog_fails_before_any_request_or_credential_read(string type)
    {
        var profile = LoadProfile(type);
        var secrets = new CountingSecrets();
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(handler);
        var catalog = new ModelCatalog(http, secrets, (_, _) => throw new NotSupportedException(), TimeProvider.System);

        await Assert.ThrowsAsync<ModelListException>(() => catalog.GetAsync(profile, refresh: true, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
        Assert.Equal(0, secrets.Reads);
    }
    [Fact]
    public async Task Local_context_window_probe_neither_requests_nor_reads_the_key()
    {
        var profile = LoadProfile("local");
        var secrets = new CountingSecrets();
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(handler);

        Assert.Null(await new LocalServers(http, secrets).ContextWindowAsync(profile));
        Assert.Empty(handler.Requests);
        Assert.Equal(0, secrets.Reads);
    }

    [Fact]
    public void A_discovered_server_at_the_default_endpoint_is_not_matched_to_a_wrong_type_connection()
    {
        var profile = LoadProfile("local");
        var fallback = LocalServers.LoopbackEndpoint(Hotline.Core.Backends.Api.ApiCommon.Endpoint(new ConnectionProfile { Type = BackendType.Local }))!;
        Assert.Null(ConnectionEditor.FindLocal(new ChatSettings { Connections = [profile] }, new LocalServer("Default", fallback)));
    }
}
