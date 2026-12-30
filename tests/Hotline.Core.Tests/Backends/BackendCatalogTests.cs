using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public sealed class BackendCatalogTests : TempDirTest
{
    [Theory]
    [InlineData("claude", "CLAUDE")]
    [InlineData("CLAUDE", "claude")]
    public async Task Cache_lookup_and_invalidation_ignore_connection_id_case(string lookup, string invalidate)
    {
        var created = 0;
        var cache = new BackendCache(() => [new ConnectionProfile { Id = "Claude" }], _ => { created++; return new FakeBackend(); });
        var first = cache.Get(lookup);
        Assert.NotNull(first);
        Assert.Same(first, cache.Get("Claude"));
        Assert.Equal(1, created);
        await cache.InvalidateAsync(invalidate);
        Assert.NotSame(first, cache.Get(lookup));
        Assert.Equal(2, created);
        await cache.DisposeAllAsync();
    }

    private BackendDeps Deps() => new(new FakeLineProcessFactory(), new AgyWorkspace(_dir, new ManualTimeProvider()),
        new FileLog(Path.Combine(_dir, "h.log")), _ => false, null, null, _ => "prompt", _dir);

    [Fact]
    public void Agy_profile_creates_agy_backend()
    {
        var b = BackendFactory.Create(new ConnectionProfile { Id = "agy", Type = BackendType.Antigravity, Name = "Gemini (Antigravity)" }, Deps());
        Assert.IsType<AgyBackend>(b);
        Assert.Equal("Gemini (Antigravity)", b!.DisplayName);
    }

    [Theory]
    [InlineData(BackendType.Gemini, typeof(Hotline.Core.Backends.Api.GeminiBackend))]
    [InlineData(BackendType.OpenAiCompatible, typeof(Hotline.Core.Backends.Api.OpenAiBackend))]
    [InlineData(BackendType.Local, typeof(Hotline.Core.Backends.Api.OpenAiBackend))]
    [InlineData(BackendType.Anthropic, typeof(Hotline.Core.Backends.Api.AnthropicBackend))]
    [InlineData(BackendType.ClaudeCode, typeof(Hotline.Core.Backends.ClaudeCode.ClaudeCodeBackend))]
    public void Api_and_cli_backends_are_available(BackendType type, Type expected)
    {
        Assert.IsType(expected, BackendFactory.Create(new ConnectionProfile { Id = "x", Type = type }, Deps()));
        Assert.True(BackendFactory.IsAvailable(type));
    }

    [Theory]
    [InlineData(BackendType.Gemini, typeof(Hotline.Core.Backends.Api.GeminiBackend))]
    [InlineData(BackendType.OpenAiCompatible, typeof(Hotline.Core.Backends.Api.OpenAiBackend))]
    [InlineData(BackendType.Local, typeof(Hotline.Core.Backends.Api.OpenAiBackend))]
    [InlineData(BackendType.Anthropic, typeof(Hotline.Core.Backends.Api.AnthropicBackend))]
    [InlineData(BackendType.ClaudeCode, null)]
    [InlineData(BackendType.Codex, null)]
    [InlineData(BackendType.Antigravity, null)]
    public async Task Api_composition_does_not_require_process_dependencies(BackendType type, Type? expected)
    {
        using var http = BackendFactory.CreateApiHttpClient();
        await using var backend = BackendFactory.Create(new ConnectionProfile { Id = "x", Type = type }, http,
            new InMemorySecretStore(), _ => "prompt", new FileLog(null));
        Assert.Equal(expected, backend?.GetType());
    }

    [Fact]
    public async Task Cache_creates_once_per_id_and_disposes_all()
    {
        var created = 0;
        var profiles = new List<ConnectionProfile> { new() { Id = "a", Type = BackendType.Antigravity } };
        var fake = new FakeBackend();
        var cache = new BackendCache(() => profiles, _ => { created++; return fake; });

        Assert.Same(fake, cache.Get("a"));
        Assert.Same(fake, cache.Get("a"));
        Assert.Null(cache.Get("missing"));
        Assert.Equal(1, created);
        await cache.DisposeAllAsync();
    }

    [Fact]
    public async Task Invalidate_disposes_and_recreates_on_next_get()
    {
        var created = 0;
        var profiles = new List<ConnectionProfile> { new() { Id = "a", Type = BackendType.Antigravity } };
        var cache = new BackendCache(() => profiles, _ => { created++; return new FakeBackend(); });
        cache.Get("a");
        await cache.InvalidateAsync("a");
        cache.Get("a");
        Assert.Equal(2, created);
        await cache.InvalidateAsync("missing"); // no-op
    }

    [Fact]
    public async Task Stopping_idle_clis_spares_unkept_conversations_and_other_backends()
    {
        var profiles = new List<ConnectionProfile>
        {
            new() { Id = "claude", Type = BackendType.ClaudeCode },
            new() { Id = "unkept", Type = BackendType.ClaudeCode, KeepCliSessions = false },
            new() { Id = "api", Type = BackendType.Gemini },
            new() { Id = "unused", Type = BackendType.Antigravity },
        };
        var created = new List<string>();
        var cache = new BackendCache(() => profiles, p =>
        {
            created.Add(p.Id);
            return p.Type == BackendType.Gemini ? new FakeBackend() : BackendFactory.Create(p, Deps());
        });
        var before = new[] { "claude", "unkept", "api" }.ToDictionary(id => id, id => cache.Get(id));

        await cache.StopIdleClisAsync();

        Assert.Equal(["claude", "unkept", "api"], created); // the unused one isn't started to be stopped
        Assert.NotSame(before["claude"], cache.Get("claude"));
        Assert.Same(before["unkept"], cache.Get("unkept"));
        Assert.Same(before["api"], cache.Get("api"));
        await cache.DisposeAllAsync();
    }
}
