using System.Diagnostics;
using Hotline.Core.Activation;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Platform;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Text;
using Hotline.Core.Theming;

namespace Hotline.Core.Tests.Backends;

public class ConnectionEditorTests
{
    [Theory]
    [InlineData("remove")]
    [InlineData("default")]
    [InlineData("duplicate")]
    [InlineData("move")]
    public void Connection_operations_match_ids_without_case(string operation)
    {
        var chat = new ChatSettings { DefaultBackend = "CLAUDE", Connections = [new() { Id = "Claude", Name = "Claude" }, new() { Id = "Other" }] };
        switch (operation)
        {
            case "remove":
                Assert.True(ConnectionEditor.Remove(chat, "claude"));
                Assert.Equal("Other", chat.DefaultBackend);
                break;
            case "default":
                ConnectionEditor.SetDefault(chat, "claude");
                Assert.Equal("Claude", chat.DefaultBackend);
                break;
            case "duplicate":
                Assert.Equal("Claude (copy)", ConnectionEditor.Duplicate(chat, "claude").Name);
                break;
            case "move":
                Assert.True(ConnectionEditor.Move(chat, "claude", 1));
                Assert.Equal(["Other", "Claude"], chat.Order);
                break;
        }
    }

    private static ChatSettings Chat() => new() { Connections = [new ConnectionProfile { Id = "agy", Type = BackendType.Antigravity, Name = "Gemini (Antigravity)", Agent = "hotline" }] };

    [Fact]
    public void Add_uses_type_defaults_and_unique_ids_and_names()
    {
        var chat = Chat();
        var a = ConnectionEditor.Add(chat, BackendType.Local);
        var b = ConnectionEditor.Add(chat, BackendType.Local);
        Assert.Equal(("local-model", "Local model", "http://127.0.0.1:8080/v1"), (a.Id, a.Name, a.Endpoint));
        Assert.Equal(("local-model-2", "Local model 2"), (b.Id, b.Name));
        Assert.Equal(3, chat.Connections.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Adding_a_preset_skips_an_orphaned_or_unreadable_credential(bool unreadable)
    {
        var secrets = new PresetSecrets(unreadable);
        var profile = ConnectionEditor.Add(Chat(), LocalServers.Presets[0], secrets);
        Assert.Equal("lm-studio-2", profile.Id);
        Assert.Null(secrets.Get(SecretKeys.ApiKey(profile.Id)));
    }

    [Fact]
    public void Adding_a_preset_fails_closed_when_no_credential_can_be_checked()
    {
        var chat = new ChatSettings();
        Assert.Throws<IOException>(() => ConnectionEditor.Add(chat, LocalServers.Presets[0], new PresetSecrets(true, all: true)));
        Assert.Empty(chat.Connections);
    }

    private sealed class PresetSecrets(bool unreadable, bool all = false) : ISecretStore
    {
        public string? Get(string key) => TryGet(key, out var value) ? value : null;
        public bool TryGet(string key, out string? value)
        {
            var orphaned = all || key == SecretKeys.ApiKey("LM-Studio");
            value = orphaned && !unreadable ? "orphaned-key" : null;
            return !orphaned || !unreadable;
        }
        public void Set(string key, string? value) => throw new NotSupportedException();
    }

    [Fact]
    public void Finding_a_discovered_server_distinguishes_bare_and_versioned_api_bases()
    {
        var server = LocalServers.Presets[0];
        var bare = new ConnectionProfile { Id = "bare", Type = BackendType.Local, Endpoint = server.Endpoint.GetLeftPart(UriPartial.Authority) };
        var chat = new ChatSettings { Connections = [bare] };
        Assert.Null(ConnectionEditor.FindLocal(chat, server));

        var versioned = ConnectionEditor.Add(chat, server);
        versioned.Endpoint += "/";
        Assert.Same(versioned, ConnectionEditor.FindLocal(chat, server));
    }

    [Fact]
    public void Add_agy_sets_agent_and_avoids_existing_name()
    {
        var p = ConnectionEditor.Add(Chat(), BackendType.Antigravity);
        Assert.Equal("hotline", p.Agent);
        Assert.Equal("Gemini (Antigravity) 2", p.Name);
    }

    [Fact]
    public void Duplicate_copies_settings_after_original()
    {
        var chat = Chat();
        chat.Connections[0].Model = "gemini-3.8-flash-low";
        chat.Connections[0].Tools = ToolMode.Inherit;
        chat.Connections[0].ApproveAllTools = true;
        var copy = ConnectionEditor.Duplicate(chat, "agy");
        Assert.Equal(1, chat.Connections.IndexOf(copy));
        Assert.Equal(("Gemini (Antigravity) (copy)", "gemini-3.8-flash-low", ToolMode.Inherit), (copy.Name, copy.Model, copy.Tools));
        Assert.NotEqual("agy", copy.Id);
        Assert.False(copy.ApproveAllTools);
    }

    [Fact]
    public void Duplicate_preserves_an_explicit_empty_continue_in_list()
    {
        var chat = Chat();
        chat.Connections[0].ContinueIn = [];

        Assert.Empty(ConnectionEditor.Duplicate(chat, "agy").ContinueIn!);
    }

    [Fact]
    public void Duplicate_gives_continue_in_targets_independent_extension_data()
    {
        var chat = Chat();
        var source = chat.Connections[0];
        source.ContinueIn = [new(ContinueKind.Web, "Browser") { ExtensionData = [] }];

        var copy = ConnectionEditor.Duplicate(chat, "agy");

        Assert.NotSame(source.ContinueIn, copy.ContinueIn);
        var target = Assert.Single(copy.ContinueIn!);
        Assert.Equal("Browser", target.Name);
        Assert.NotNull(target.ExtensionData);
        Assert.NotSame(source.ContinueIn[0].ExtensionData, target.ExtensionData);
    }

    [Theory]
    [InlineData(false)] // the last connection can be removed; the default becomes empty
    [InlineData(true)]  // removing the default hands it to a remaining connection
    public void Removing_the_default_reassigns_or_empties_it(bool another)
    {
        var chat = Chat();
        var local = another ? ConnectionEditor.Add(chat, BackendType.Local) : null;
        ConnectionEditor.SetDefault(chat, "agy");
        Assert.True(ConnectionEditor.Remove(chat, "agy"));
        Assert.Equal(local?.Id ?? "", chat.DefaultBackend);
        Assert.Equal(another ? 1 : 0, chat.Connections.Count);
    }

    [Fact]
    public void Set_default_requires_existing_id()
    {
        var chat = Chat();
        var local = ConnectionEditor.Add(chat, BackendType.Local);
        ConnectionEditor.SetDefault(chat, local.Id);
        Assert.Equal(local.Id, chat.DefaultBackend);
        Assert.Throws<KeyNotFoundException>(() => ConnectionEditor.SetDefault(chat, "nope"));
    }

    [Fact]
    public void Move_reorders_the_dropdown_and_records_the_order()
    {
        var chat = Chat();
        var b = ConnectionEditor.Add(chat, BackendType.Gemini);
        var c = ConnectionEditor.Add(chat, BackendType.Anthropic);
        Assert.True(ConnectionEditor.Move(chat, c.Id, -1));
        Assert.Equal(["agy", c.Id, b.Id], chat.Connections.Select(x => x.Id));
        Assert.Equal(["agy", c.Id, b.Id], chat.Order);
        Assert.False(ConnectionEditor.Move(chat, "agy", -1)); // already first
        Assert.False(ConnectionEditor.Move(chat, b.Id, +1));   // already last
    }

    [Fact]
    public void Duplicate_copies_the_images_choice()
    {
        var chat = new ChatSettings();
        var source = ConnectionEditor.Add(chat, BackendType.Local);
        source.Images = true;
        Assert.True(ConnectionEditor.Duplicate(chat, source.Id).Images);
    }

    [Fact]
    public void Added_ids_are_unique_ignoring_case()
    {
        var chat = new ChatSettings { Connections = [new ConnectionProfile { Id = "LOCAL-MODEL", Type = BackendType.Local, Name = "L" }] };
        var added = Hotline.Core.Backends.ConnectionEditor.Add(chat, BackendType.Local);
        Assert.NotEqual("local-model", added.Id, StringComparer.OrdinalIgnoreCase);
    }
}
