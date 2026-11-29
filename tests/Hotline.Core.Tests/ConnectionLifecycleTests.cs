using Hotline.Core.Backends;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests;

/// <summary>A connection's API key follows it when it is duplicated or removed (moved out of Settings unchanged).</summary>
public sealed class ConnectionLifecycleTests
{
    private readonly HotlineSettings _settings = new();
    private readonly InMemorySecretStore _secrets = new();
    private List<string> _problems = [];

    private IReadOnlyList<string> Update(Action<HotlineSettings> change)
    {
        change(_settings);
        return _problems;
    }

    public ConnectionLifecycleTests()
    {
        _settings.Chat.Connections.Add(new ConnectionProfile { Id = "work", Name = "Work", Type = BackendType.Anthropic });
        _settings.Chat.DefaultBackend = "work";
    }

    [Fact]
    public void A_copy_gets_the_sources_key_under_its_own_id()
    {
        _secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work");
        Assert.NotEqual("work", copy);
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey(copy)));
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey("work")));
        Assert.Equal(2, _settings.Chat.Connections.Count);
    }

    [Fact]
    public void A_copy_gets_the_key_even_when_the_save_reported_problems()
    {
        _secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        _problems = ["backup failed"]; // as before the move: the copy is in the live settings either way
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work");
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey(copy)));
    }

    [Fact]
    public void A_copy_of_a_connection_without_a_key_has_none()
    {
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work");
        Assert.Null(_secrets.Get(SecretKeys.ApiKey(copy)));
    }

    [Fact]
    public void Removing_deletes_the_key_only_after_a_clean_save()
    {
        _secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        _problems = ["backup failed"];
        Assert.Equal(["backup failed"], ConnectionLifecycle.Remove(Update, _secrets, "work"));
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey("work"))); // still on disk: keep its credential

        _settings.Chat.Connections.Add(new ConnectionProfile { Id = "work", Name = "Work", Type = BackendType.Anthropic });
        _problems = [];
        Assert.Empty(ConnectionLifecycle.Remove(Update, _secrets, "work"));
        Assert.Null(_secrets.Get(SecretKeys.ApiKey("work")));
        Assert.Empty(_settings.Chat.Connections);
        Assert.Equal("", _settings.Chat.DefaultBackend);
    }
}
