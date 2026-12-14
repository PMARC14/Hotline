using Hotline.Core.Backends.Api;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

/// <summary>Credential changes when connections are duplicated or removed.</summary>
public sealed class ConnectionLifecycleTests : TempDirTest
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
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work", _dir);
        Assert.NotEqual("work", copy);
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey(copy)));
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey("work")));
        Assert.Equal(2, _settings.Chat.Connections.Count);
    }

    [Fact]
    public void A_copy_gets_no_key_when_the_save_reported_problems()
    {
        _secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        _problems = ["backup failed"];
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work", _dir);
        Assert.Null(_secrets.Get(SecretKeys.ApiKey(copy)));
    }

    [Fact]
    public void A_copy_never_replaces_an_existing_key()
    {
        _secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        _secrets.Set(SecretKeys.ApiKey("work-2"), "sk-2");
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work", _dir);
        Assert.Equal("work-3", copy); // work-2's Locker entry belongs to someone else
        Assert.Equal("sk-2", _secrets.Get(SecretKeys.ApiKey("work-2")));
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey(copy)));
    }

    [Fact]
    public void A_copy_of_a_keyless_connection_never_inherits_a_stale_key()
    {
        _secrets.Set(SecretKeys.ApiKey("work-2"), "stale"); // work-2.json was deleted by hand; its key stayed
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work", _dir);
        Assert.NotEqual("work-2", copy);
        Assert.Null(_secrets.Get(SecretKeys.ApiKey(copy)));
        Assert.Equal("stale", _secrets.Get(SecretKeys.ApiKey("work-2")));
    }

    [Fact]
    public void A_connection_with_a_wrong_type_endpoint_is_not_duplicated()
    {
        var store = new SettingsStore(_dir);
        Directory.CreateDirectory(store.ConnectionsDirectory);
        File.WriteAllText(store.FilePath, """{"version":1}""");
        File.WriteAllText(store.ConnectionPath("private"), """{"version":1,"type":"openAiCompatible","name":"Private","endpoint":42}""");
        var settings = store.Load();
        Assert.True(Assert.Single(settings.Chat.Connections).EndpointHasWrongType);
        _secrets.Set(SecretKeys.ApiKey("private"), "sk-private");

        Assert.Throws<InvalidOperationException>(() => ConnectionLifecycle.Duplicate(change => { change(settings); return []; }, _secrets, "private", _dir));

        Assert.Single(settings.Chat.Connections);
        Assert.Null(_secrets.Get(SecretKeys.ApiKey("private-2")));
    }

    [Fact]
    public void A_copy_reserves_the_id_of_an_unreadable_connection_file()
    {
        var store = new SettingsStore(_dir);
        store.Save(_settings);
        var broken = store.ConnectionPath("WORK-2");
        File.WriteAllText(broken, "{ broken");
        var service = new SettingsService(store, store.Load(), new FileLog(Path.Combine(_dir, "log.txt")));
        _secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        _secrets.Set(SecretKeys.ApiKey("work-2"), "sk-2");

        var copy = ConnectionLifecycle.Duplicate(change => service.Update(change), _secrets, "work", _dir);

        Assert.Equal("work-3", copy);
        Assert.Empty(store.WriteProblems);
        Assert.True(File.Exists(store.ConnectionPath(copy)));
        Assert.Equal("{ broken", File.ReadAllText(broken));
        Assert.Equal("sk-2", _secrets.Get(SecretKeys.ApiKey("work-2")));
        Assert.Equal("sk-1", _secrets.Get(SecretKeys.ApiKey(copy)));
    }

    [Fact]
    public void A_copy_of_a_connection_without_a_key_has_none()
    {
        var copy = ConnectionLifecycle.Duplicate(Update, _secrets, "work", _dir);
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

    [Fact]
    public void A_duplicate_that_could_not_take_the_key_says_so()
    {
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        var settings = new HotlineSettings();
        settings.Chat.Connections.Add(new ConnectionProfile { Id = "work", Name = "Work", Type = BackendType.Anthropic });
        IReadOnlyList<string> Problem(Action<HotlineSettings> change) { change(settings); return ["backup failed"]; }
        IReadOnlyList<string> Fine(Action<HotlineSettings> change) { change(settings); return []; }
        Assert.True(ConnectionLifecycle.DuplicateWithKey(Problem, secrets, "work", _dir).KeyNotCopied);
        Assert.False(ConnectionLifecycle.DuplicateWithKey(Fine, secrets, "work", _dir).KeyNotCopied);
    }
}
