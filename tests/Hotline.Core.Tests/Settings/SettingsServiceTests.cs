using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Settings;

public sealed class SettingsServiceTests : TempDirTest
{
    private readonly SettingsFileSystem _files = new();

    [Fact]
    public void A_failed_plugin_save_does_not_enable_a_plugin_but_disabling_takes_effect()
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => s.Plugins.Enabled.Add("saved")));
        Assert.Equal(["saved"], service.EnabledPlugins);
        File.AppendAllText(store.FilePath, " ");
        _files.BeforeCopy = path =>
        {
            if (path != store.FilePath) return;
            Assert.Empty(service.EnabledPlugins);
            throw new IOException("blocked");
        };

        Assert.NotEmpty(service.Update(s => { s.Plugins.Enabled.Clear(); s.Plugins.Enabled.Add("unsaved"); }));
        Assert.Empty(service.Current.Plugins.Enabled);
        Assert.Empty(service.EnabledPlugins);
        Assert.Equal(["saved"], store.Load().Plugins.Enabled);
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));
        Assert.Empty(store.Load().Plugins.Enabled);
        Assert.Empty(service.Update(s => s.Plugins.Enabled.Add("confirmed")));
        Assert.Equal(["confirmed"], service.EnabledPlugins);
        Assert.Equal(["confirmed"], store.Load().Plugins.Enabled);
    }

    [Fact]
    public void Reload_applies_and_removes_plugin_enablement_in_place()
    {
        var service = New(out var store);
        var enabled = service.Current.Plugins.Enabled;
        var disk = store.Load();
        disk.Plugins.Enabled = ["hello"];

        Assert.True(service.Reload(disk));
        Assert.Same(enabled, service.Current.Plugins.Enabled);
        Assert.Equal(["hello"], enabled);
        Assert.True(service.Reload(store.Load(), force: true));
        Assert.Empty(enabled);
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"window\":{\"theme\":\"dark\"}}")]
    [InlineData("{\"version\":null}")]
    [InlineData("{\"version\":\"1\"}")]
    [InlineData("{\"version\":0}")]
    [InlineData("{\"version\":0.5}")]
    [InlineData("{\"version\":-1}")]
    [InlineData("{\"version\":true}")]
    [InlineData("{\"version\":{}}")]
    public void Unusable_version_defers_live_reload_and_automatic_updates(string incomplete)
    {
        var service = New(out var store);
        service.Update(s => s.Window.FontSize = 24);
        var valid = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, incomplete);
        Assert.Null(store.TryRead());
        Assert.NotNull(store.SettingsError);
        Assert.Single(store.SettingsProblems);
        Assert.Equal(24, service.Current.Window.FontSize);
        Assert.NotEmpty(service.Update(s => s.Window.HideOnBlur = false, UpdateSource.Automatic));
        Assert.Equal(24, service.Current.Window.FontSize);
        Assert.Equal(incomplete, File.ReadAllText(store.FilePath));
        Assert.Equal(new WindowSettings().FontSize, store.Load().Window.FontSize);
        Assert.Single(store.SettingsProblems);
        Assert.Equal(incomplete, File.ReadAllText(store.FilePath));
        File.WriteAllText(store.FilePath, valid);
        service.Reload(store.TryRead()!);
        Assert.False(store.Load().Window.HideOnBlur);
        Assert.Equal(24, service.Current.Window.FontSize);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Automatic_update_defers_when_file_is_missing_or_locked(bool locked)
    {
        var service = New(out var store);
        using var held = locked ? new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        if (!locked) File.Delete(store.FilePath);
        Assert.NotEmpty(service.Update(s => s.Window.FontSize = 23, UpdateSource.Automatic));
        Assert.NotNull(store.SettingsError);
        Assert.Equal(23, service.Current.Window.FontSize);
        if (!locked) Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Automatic_replay_applies_once_on_retry_and_explicit_edit_keeps_queued_changes()
    {
        var service = New(out var store);
        service.Update(s => s.Window.FontSize = 20);
        var valid = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, "{");
        service.Update(s => s.Window.FontSize++, UpdateSource.Automatic);
        File.WriteAllText(store.FilePath, valid + " ");
        _files.BeforeCopy = _ => throw new IOException("blocked");
        service.Reload(store.TryRead()!);
        Assert.Equal(21, service.Current.Window.FontSize);
        service.Reload(store.TryRead()!);
        Assert.Equal(21, service.Current.Window.FontSize);
        _files.BeforeCopy = null;
        service.Update(s => s.General.Language = "ja");
        Assert.Equal(21, store.TryRead()!.Window.FontSize);
        Assert.Equal("ja", store.TryRead()!.General.Language);
        Assert.False(service.Reload(store.TryRead()!));
        Assert.Equal(21, service.Current.Window.FontSize);
    }
    [Fact]
    public void Automatic_update_waits_for_valid_file_and_preserves_hand_edit()
    {
        var service = New(out var store);
        var valid = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, "{incomplete");
        var notices = 0;
        service.Changed += () => notices++;
        Assert.NotEmpty(service.Update(s => s.Window.FontSize = 23, UpdateSource.Automatic));
        Assert.Equal("{incomplete", File.ReadAllText(store.FilePath));
        Assert.Equal(23, service.Current.Window.FontSize);
        Assert.NotEmpty(service.Update(s => s.Window.HideOnBlur = false, UpdateSource.Automatic));
        var tree = System.Text.Json.Nodes.JsonNode.Parse(valid)!;
        tree["general"]!["language"] = "ja";
        File.WriteAllText(store.FilePath, tree.ToJsonString());
        service.Reload(store.TryRead()!);
        var result = store.TryRead()!;
        Assert.Equal(23, result.Window.FontSize);
        Assert.False(result.Window.HideOnBlur);
        Assert.Equal("ja", result.General.Language);
        Assert.Equal(3, notices);
        Assert.False(service.Reload(store.TryRead()!));
        Assert.Equal(3, notices);
    }

    [Fact]
    public void Automatic_replay_retries_failed_save_without_losing_the_queue()
    {
        var service = New(out var store);
        var valid = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, "{");
        service.Update(s => s.Window.FontSize = 23, UpdateSource.Automatic);
        File.WriteAllText(store.FilePath, valid + " ");
        _files.BeforeCopy = _ => throw new IOException("blocked");
        service.Reload(store.TryRead()!);
        Assert.NotEqual(23, store.TryRead()!.Window.FontSize);
        Assert.Equal(23, service.Current.Window.FontSize);
        _files.BeforeCopy = null;
        service.Reload(store.TryRead()!);
        Assert.Equal(23, store.TryRead()!.Window.FontSize);
    }
    [Fact]
    public void Reload_preserves_memory_after_partial_save_failure_and_reset_forces_reload()
    {
        var service = New(out var store);
        File.AppendAllText(store.FilePath, " "); // hand edit requires a backup
        _files.BeforeCopy = path => { if (path == store.FilePath) throw new IOException("blocked"); };
        Assert.NotEmpty(service.Update(s => { s.Window.FontSize = 24; s.Chat.Connections[0].Model = "new"; }));
        var notifications = 0;
        service.Changed += () => notifications++;
        Assert.False(service.Reload(store.TryRead()!));
        Assert.Equal(24, service.Current.Window.FontSize);
        Assert.Equal("new", store.TryRead()!.Chat.Connections[0].Model);
        Assert.Equal(0, notifications);
        _files.BeforeCopy = null;
        Assert.Empty(service.Reset(false).Failed);
        Assert.Equal(new HotlineSettings().Window.FontSize, service.Current.Window.FontSize);
    }
    [Fact]
    public void Reload_case_only_id_edit_preserves_profile_instance()
    {
        var service = New(out var store);
        var profile = service.Current.Chat.Connections[0];
        var edited = store.Load();
        edited.Chat.Connections[0].Id = profile.Id.ToUpperInvariant();
        edited.Chat.Connections[0].Model = "changed";
        service.Reload(edited);
        Assert.Same(profile, service.Current.Chat.Connections[0]);
        Assert.Equal("changed", profile.Model);
    }

    [Fact]
    public void A_failed_connection_removal_is_retried_by_the_next_save()
    {
        var service = New(out var store);
        var path = Path.Combine(_dir, "connections", "agy.json");
        _files.BeforeCopy = source => { if (source == path) throw new IOException("blocked"); };
        Assert.NotEmpty(service.Update(s => s.Chat.Connections.Clear()));
        Assert.True(File.Exists(path));
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.FontSize = 19));
        Assert.False(File.Exists(path));
        service.Reload(store.TryRead()!);
        Assert.Empty(service.Current.Chat.Connections);
    }

    private SettingsService New(out SettingsStore store)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "connections"));
        File.WriteAllText(Path.Combine(_dir, "connections", "agy.json"), """{ "version": 1, "type": "antigravity", "name": "Gemini (Antigravity)", "agent": "hotline" }""");
        store = new SettingsStore(_dir, _files);
        store.Save(store.Load());
        return new SettingsService(store, store.Load(), new FileLog(Path.Combine(_dir, "h.log")));
    }

    [Fact]
    public void Update_saves_normalizes_and_raises_changed_once()
    {
        var service = New(out var store);
        var raised = 0;
        service.Changed += () => raised++;
        var window = service.Current.Window;
        service.Update(s => s.Window.FontSize = 99);
        Assert.Equal(1, raised);
        Assert.Same(window, service.Current.Window); // other components keep the same live object
        Assert.Equal(32, service.Current.Window.FontSize);
        Assert.Equal(32, store.Load().Window.FontSize);
    }

    [Fact]
    public void Reload_copies_hand_edits_into_the_live_objects_once()
    {
        var service = New(out var store);
        var window = service.Current.Window;
        var general = service.Current.General;
        var backends = service.Current.Chat.Connections;
        Assert.True(general.SupportReminder); // on for new installs: the donation note shows once
        var raised = 0;
        service.Changed += () => raised++;

        void Edit(HotlineSettings s)
        {
            s.Window.FontSize = 18;
            s.General.SupportReminder = false;
            s.General.Language = "ja";
            s.Chat.Connections[0].Model = "gemini-3.1-pro-high";
        }
        Assert.True(service.Reload(store.Load().Also(Edit)));
        Assert.Equal(18, window.FontSize);                       // same object other components hold
        Assert.False(general.SupportReminder);
        Assert.Equal("ja", general.Language);
        Assert.Equal("gemini-3.1-pro-high", backends[0].Model);  // same list instance
        Assert.Equal(1, raised);

        Assert.False(service.Reload(store.Load().Also(Edit)));
        Assert.Equal(1, raised);
        service.Update(s => s.General.SupportReminder = true);
        Assert.True(store.Load().General.SupportReminder);
    }

    [Fact]
    public void Reload_updates_connections_in_place_and_reports_changed_ones()
    {
        var service = New(out var store);
        service.Update(s => Hotline.Core.Backends.ConnectionEditor.Add(s.Chat, BackendType.Local));
        var agy = service.Current.Chat.Connections[0];
        var local = service.Current.Chat.Connections[1];
        IReadOnlyList<string>? changed = null;
        service.ConnectionsChanged += ids => changed = ids;

        var edited = store.Load();
        edited.Chat.Connections[0].ApproveAllTools = true;  // agy changed
        edited.Chat.Connections.RemoveAt(1);                 // local removed
        Assert.True(service.Reload(edited));

        Assert.Same(agy, service.Current.Chat.Connections[0]); // live instance kept
        Assert.True(agy.ApproveAllTools);
        Assert.Single(service.Current.Chat.Connections);
        Assert.Equal(["agy", local.Id], changed!.Order());
    }

    [Fact]
    public void Update_keeps_a_backup_of_a_broken_hand_edit()
    {
        var service = New(out var store);
        File.WriteAllText(store.FilePath, "{ \"window\": ");
        service.Update(s => s.Window.HideOnBlur = false);
        Assert.Contains(SettingsTestFiles.Backups(_dir, "settings.json"), f => File.ReadAllText(f) == "{ \"window\": ");
        Assert.NotNull(store.TryRead());
    }

    [Fact]
    public void Ui_change_right_after_a_hand_edit_keeps_the_hand_edit()
    {
        var service = New(out var store);
        service.Update(s => s.Window.HideOnBlur = true);
        var edited = store.Load();
        edited.Window.FontSize = 20;            // hand edit, not yet reloaded by the watcher
        store.Save(edited);
        service.Update(s => s.Window.AlwaysOnTop = false); // e.g. a picker change
        var onDisk = store.Load();
        Assert.Equal((20, false), (onDisk.Window.FontSize, onDisk.Window.AlwaysOnTop));
    }

    [Fact]
    public void Reading_during_an_update_keeps_the_hand_edit_on_disk()
    {
        var service = New(out var store);

        Assert.Empty(service.Update(s =>
        {
            File.WriteAllText(store.FilePath, """{"version":1,"general":{"language":"ja"}}""");
            Assert.Equal("ja", store.TryRead()!.General.Language);
            s.Window.FontSize = 22;
        }));

        var saved = store.Load();
        Assert.Equal("ja", saved.General.Language);
        Assert.Equal(22, saved.Window.FontSize);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Update_persists_an_edit_that_restores_the_value_before_a_nested_save(bool saveDirectly)
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => s.Window.FontSize = 18));

        Assert.Empty(service.Update(s =>
        {
            if (saveDirectly)
            {
                s.Window.FontSize = 22;
                store.Save(s);
                Assert.Empty(store.WriteProblems);
            }
            else Assert.Empty(service.Update(x => x.Window.FontSize = 22));
            Assert.Equal(22, store.Load().Window.FontSize);
            s.Window.FontSize = 18;
        }));

        Assert.Equal(18, service.Current.Window.FontSize);
        Assert.Equal(18, store.Load().Window.FontSize);
    }

    [Fact]
    public void Save_of_live_settings_uses_the_baseline_accepted_on_reload()
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => s.Window.FontSize = 18));
        File.WriteAllText(store.FilePath, """{"version":1,"window":{"fontSize":22}}""");
        Assert.True(service.Reload(store.TryRead()!));
        Assert.Equal(22, service.Current.Window.FontSize);

        service.Current.Window.FontSize = 18;
        store.Save(service.Current);

        Assert.Empty(store.WriteProblems);
        Assert.Equal(18, store.Load().Window.FontSize);
    }

    [Fact]
    public void Reload_replaces_the_live_file_snapshot_when_only_unmodeled_values_change()
    {
        var service = New(out var store);
        var path = store.ConnectionPath("agy");
        var original = store.BaselineFor(service.Current).Snapshot.Files[path];
        File.WriteAllText(path, """{"version":1,"type":"antigravity","name":"Gemini (Antigravity)","agent":"hotline","extra":"hand edit"}""");
        var fromDisk = store.TryRead()!;
        var replacement = store.BaselineFor(fromDisk).Snapshot.Files[path];
        Assert.NotEqual(original.Hash, replacement.Hash);

        Assert.False(service.Reload(fromDisk));

        Assert.Same(replacement, store.BaselineFor(service.Current).Snapshot.Files[path]);
    }

    [Theory]
    [InlineData("\"https://private.example/v1\"")]
    [InlineData(null)]
    public void Reload_carries_a_wrong_type_endpoint_into_the_live_profile_and_clears_it_on_repair(string? endpoint)
    {
        var service = New(out var store);
        var path = store.ConnectionPath("private");
        string File_(string? value) => "{\"version\":1,\"type\":\"openAiCompatible\",\"name\":\"Private\""
                                       + (value is null ? "" : ",\"endpoint\":" + value) + "}";
        File.WriteAllText(path, File_(endpoint));
        service.Reload(store.TryRead()!);
        var live = service.Current.Chat.Connections.Single(p => p.Id == "private");
        Assert.False(live.EndpointHasWrongType);

        File.WriteAllText(path, File_("42"));
        service.Reload(store.TryRead()!);
        Assert.Same(live, service.Current.Chat.Connections.Single(p => p.Id == "private"));
        Assert.True(live.EndpointHasWrongType);

        File.WriteAllText(path, File_(endpoint));
        service.Reload(store.TryRead()!);
        Assert.False(live.EndpointHasWrongType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hand_revoked_approveAllTools_survives_the_save_after_a_failed_one(bool reloadFirst)
    {
        var service = New(out var store);
        var path = store.ConnectionPath("codex");
        File.WriteAllText(path, """{"version":1,"type":"codex","name":"Codex","tools":"inherit","approveAllTools":true}""");
        service.Reload(store.TryRead()!);
        Assert.True(service.Current.Chat.Connections.Single(p => p.Id == "codex").ApproveAllTools);

        File.AppendAllText(store.FilePath, " "); // hand edit requires a backup
        _files.BeforeCopy = source => { if (source == store.FilePath) throw new IOException("blocked"); };
        Assert.NotEmpty(service.Update(s => s.Window.FontSize = 24));
        File.WriteAllText(path, """{"version":1,"type":"codex","name":"Codex","tools":"inherit","approveAllTools":false}""");
        if (reloadFirst) Assert.True(service.Reload(store.TryRead()!));
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.HideOnBlur = false));

        Assert.False(service.Current.Chat.Connections.Single(p => p.Id == "codex").ApproveAllTools);
        Assert.False(store.Load().Chat.Connections.Single(p => p.Id == "codex").ApproveAllTools);
        Assert.Equal(24, store.Load().Window.FontSize);
    }

    private void EditSettingsFile(SettingsStore store, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        var tree = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(store.FilePath))!.AsObject();
        edit(tree);
        File.WriteAllText(store.FilePath, tree.ToJsonString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hand_revocations_after_a_failed_save_apply_at_once_restart_the_connection_and_keep_other_hand_edits(bool reloadFirst)
    {
        var service = New(out var store);
        var path = store.ConnectionPath("codex");
        File.WriteAllText(path, """{"version":1,"type":"codex","name":"Codex","tools":"inherit","approveAllTools":true}""");
        service.Reload(store.TryRead()!);
        Assert.Empty(service.Update(s => s.Tools.Approvals["files/write"] = "allow"));
        var changed = new List<string>();
        service.ConnectionsChanged += ids => changed.AddRange(ids);

        File.AppendAllText(store.FilePath, " "); // hand edit requires a backup
        _files.BeforeCopy = source => { if (source == store.FilePath) throw new IOException("blocked"); };
        Assert.NotEmpty(service.Update(s => s.Window.FontSize = 24));
        File.WriteAllText(path, """{"version":1,"type":"codex","name":"Codex","tools":"chatOnly","approveAllTools":false}""");
        EditSettingsFile(store, tree =>
        {
            tree["tools"]!["approvals"]!["files/write"] = "deny";
            tree["general"]!["language"] = "ja";
        });
        var codex = service.Current.Chat.Connections.Single(p => p.Id == "codex");
        if (reloadFirst)
        {
            Assert.True(service.Reload(store.TryRead()!));
            Assert.False(codex.ApproveAllTools);
            Assert.Equal(ToolMode.ChatOnly, codex.Tools);
            Assert.Equal("deny", service.Current.Tools.Approvals["files/write"]);
            Assert.Equal(24, service.Current.Window.FontSize);
            Assert.Contains("codex", changed);
        }
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.HideOnBlur = false));

        Assert.Contains("codex", changed);
        Assert.Same(codex, service.Current.Chat.Connections.Single(p => p.Id == "codex"));
        Assert.False(codex.ApproveAllTools);
        Assert.Equal(ToolMode.ChatOnly, codex.Tools);
        Assert.Equal("deny", service.Current.Tools.Approvals["files/write"]);
        Assert.Equal("ja", service.Current.General.Language);
        var disk = store.Load();
        var saved = disk.Chat.Connections.Single(p => p.Id == "codex");
        Assert.False(saved.ApproveAllTools);
        Assert.Equal(ToolMode.ChatOnly, saved.Tools);
        Assert.Equal("deny", disk.Tools.Approvals["files/write"]);
        Assert.Equal("ja", disk.General.Language);
        Assert.Equal(24, disk.Window.FontSize);
        Assert.False(disk.Window.HideOnBlur);
    }

    [Fact]
    public void A_hand_restriction_beats_a_pending_grant_of_the_same_permission_and_other_pending_grants_stay()
    {
        var service = New(out var store);
        var path = store.ConnectionPath("codex");
        File.WriteAllText(path, """{"version":1,"type":"codex","name":"Codex","tools":"inherit"}""");
        service.Reload(store.TryRead()!);
        Assert.Empty(service.Update(s => s.Tools.Approvals["shell/run"] = "ask"));

        File.AppendAllText(store.FilePath, " ");
        _files.BeforeCopy = source => { if (source == store.FilePath || source == path) throw new IOException("blocked"); };
        File.AppendAllText(path, " ");
        Assert.NotEmpty(service.Update(s =>
        {
            s.Tools.Approvals["files/write"] = "allow";
            s.Tools.Approvals["web/fetch"] = "allow";
            s.Tools.Approvals["shell/run"] = "deny"; // was ask
            s.Chat.Connections.Single(p => p.Id == "codex").ApproveAllTools = true;
        }));
        EditSettingsFile(store, tree =>
        {
            var rules = tree["tools"]!["approvals"]!.AsObject();
            rules["files/write"] = "ask";
            rules.Remove("shell/run"); // no rule means ask: weaker than the pending deny
        });
        service.Reload(store.TryRead()!);

        Assert.Equal("ask", service.Current.Tools.Approvals["files/write"]);
        Assert.Equal("allow", service.Current.Tools.Approvals["web/fetch"]); // the disk didn't touch it: the pending edit stays
        Assert.Equal("deny", service.Current.Tools.Approvals["shell/run"]);
        Assert.True(service.Current.Chat.Connections.Single(p => p.Id == "codex").ApproveAllTools);
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));
        var disk = store.Load();
        Assert.Equal("ask", disk.Tools.Approvals["files/write"]);
        Assert.Equal("allow", disk.Tools.Approvals["web/fetch"]);
        Assert.Equal("deny", disk.Tools.Approvals["shell/run"]);
        Assert.True(disk.Chat.Connections.Single(p => p.Id == "codex").ApproveAllTools);
    }

    [Fact]
    public void A_connection_added_by_a_partly_failed_save_is_not_added_twice()
    {
        var service = New(out var store);
        File.AppendAllText(store.FilePath, " ");
        _files.BeforeCopy = source => { if (source == store.FilePath) throw new IOException("blocked"); };
        Assert.NotEmpty(service.Update(s => Hotline.Core.Backends.ConnectionEditor.Add(s.Chat, BackendType.Local)));
        Assert.Equal(2, service.Current.Chat.Connections.Count);
        service.Reload(store.TryRead()!);
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));

        Assert.Equal(2, service.Current.Chat.Connections.Count);
        Assert.Equal(2, store.Load().Chat.Connections.Count);
    }

    private void BlockSettingsFile(SettingsStore store)
    {
        File.AppendAllText(store.FilePath, " "); // hand edit requires a backup
        _files.BeforeCopy = source => { if (source == store.FilePath) throw new IOException("blocked"); };
    }

    private static void EditFile(string path, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        var tree = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edit(tree);
        File.WriteAllText(path, tree.ToJsonString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hand_restriction_of_a_connection_only_a_failed_save_wrote_beats_its_pending_copy(bool reloadFirst)
    {
        var service = New(out var store);
        BlockSettingsFile(store);
        ConnectionProfile? added = null;
        Assert.NotEmpty(service.Update(s =>
        {
            added = Hotline.Core.Backends.ConnectionEditor.Add(s.Chat, BackendType.Codex);
            added.Tools = ToolMode.Inherit;
            added.ApproveAllTools = true;
        }));
        var path = store.ConnectionPath(added!.Id);
        Assert.True(File.Exists(path)); // the connection file was written; settings.json was not
        EditFile(path, tree => { tree["tools"] = "chatOnly"; tree["approveAllTools"] = false; tree["model"] = "hand"; });
        var changed = new List<string>();
        service.ConnectionsChanged += ids => changed.AddRange(ids);
        if (reloadFirst)
        {
            service.Reload(store.TryRead()!);
            Assert.Equal(ToolMode.ChatOnly, added.Tools);
            Assert.False(added.ApproveAllTools);
            Assert.Contains(added.Id, changed);
        }
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));

        Assert.Equal(ToolMode.ChatOnly, added.Tools);
        Assert.False(added.ApproveAllTools);
        var saved = store.Load().Chat.Connections.Single(p => p.Id == added.Id);
        Assert.Equal(ToolMode.ChatOnly, saved.Tools);
        Assert.False(saved.ApproveAllTools);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hand_edit_of_a_connection_only_a_failed_save_wrote_survives(bool reloadFirst)
    {
        var service = New(out var store);
        BlockSettingsFile(store);
        ConnectionProfile? added = null;
        Assert.NotEmpty(service.Update(s => { added = Hotline.Core.Backends.ConnectionEditor.Add(s.Chat, BackendType.Codex); added.Model = "pending"; }));
        var path = store.ConnectionPath(added!.Id);
        Assert.True(File.Exists(path)); // the connection file was written; settings.json was not
        EditFile(path, tree => tree["model"] = "hand");
        if (reloadFirst)
        {
            service.Reload(store.TryRead()!);
            Assert.Equal("hand", added.Model);
        }
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));

        Assert.Equal("hand", added.Model);
        Assert.Equal("hand", store.Load().Chat.Connections.Single(p => p.Id == added.Id).Model);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_hand_edit_of_a_connection_a_failed_save_rewrote_survives(bool reloadFirst)
    {
        var service = New(out var store);
        ConnectionProfile? added = null;
        Assert.Empty(service.Update(s => { added = Hotline.Core.Backends.ConnectionEditor.Add(s.Chat, BackendType.Codex); added.Model = "saved"; }));
        BlockSettingsFile(store);
        Assert.NotEmpty(service.Update(s => { added!.Model = "pending"; s.Window.FontSize = 24; }));
        var path = store.ConnectionPath(added!.Id);
        Assert.Equal("pending", store.TryRead()!.Chat.Connections.Single(p => p.Id == added.Id).Model); // written before settings.json failed
        EditFile(path, tree => tree["model"] = "hand");
        if (reloadFirst)
        {
            service.Reload(store.TryRead()!);
            Assert.Equal("hand", added.Model);
        }
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.General.Language = "ja"));

        Assert.Equal("hand", added.Model);
        var saved = store.Load();
        Assert.Equal("hand", saved.Chat.Connections.Single(p => p.Id == added.Id).Model);
        Assert.Equal(24, saved.Window.FontSize); // the edit that really was pending still lands
    }

    [Fact]
    public void A_wrong_type_endpoint_on_a_connection_only_a_failed_save_wrote_is_kept()
    {
        var service = New(out var store);
        BlockSettingsFile(store);
        ConnectionProfile? added = null;
        Assert.NotEmpty(service.Update(s => added = Hotline.Core.Backends.ConnectionEditor.Add(s.Chat, BackendType.Local)));
        Assert.NotNull(added!.Endpoint);
        EditFile(store.ConnectionPath(added.Id), tree => tree["endpoint"] = 42);
        service.Reload(store.TryRead()!);

        Assert.True(added.EndpointHasWrongType);
        Assert.Null(added.Endpoint);
    }

    [Fact]
    public void A_plugin_disabled_by_hand_after_a_failed_save_stays_disabled()
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => { s.Plugins.Enabled.Add("alpha"); s.Plugins.Enabled.Add("beta"); }));
        BlockSettingsFile(store);
        Assert.NotEmpty(service.Update(s => s.Plugins.Enabled.Remove("beta")));
        EditSettingsFile(store, tree => tree["plugins"]!["enabled"] = new System.Text.Json.Nodes.JsonArray());
        service.Reload(store.TryRead()!);

        Assert.Empty(service.Current.Plugins.Enabled);
        Assert.Empty(service.EnabledPlugins);
        _files.BeforeCopy = null;
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));
        Assert.Empty(store.Load().Plugins.Enabled);
        Assert.Empty(service.EnabledPlugins);
    }

    [Fact]
    public void A_queued_automatic_grant_does_not_override_a_memory_tool_revoked_by_hand()
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => s.Chat.MemoryTool = MemoryToolMode.Ask));
        var valid = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, "{");
        Assert.NotEmpty(service.Update(s => s.Chat.MemoryTool = MemoryToolMode.Allow, UpdateSource.Automatic));
        Assert.Equal(MemoryToolMode.Allow, service.Current.Chat.MemoryTool);
        File.WriteAllText(store.FilePath, valid);
        EditSettingsFile(store, tree => tree["chat"]!["memoryTool"] = "off");
        service.Reload(store.TryRead()!);

        Assert.Equal(MemoryToolMode.Off, service.Current.Chat.MemoryTool);
        Assert.Equal(MemoryToolMode.Off, store.Load().Chat.MemoryTool);
    }

    [Fact]
    public void A_queued_automatic_grant_still_applies_when_the_hand_repair_left_the_value_alone()
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => s.Chat.MemoryTool = MemoryToolMode.Ask));
        var valid = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, "{");
        Assert.NotEmpty(service.Update(s => s.Chat.MemoryTool = MemoryToolMode.Allow, UpdateSource.Automatic));
        File.WriteAllText(store.FilePath, valid);
        service.Reload(store.TryRead()!);

        Assert.Equal(MemoryToolMode.Allow, service.Current.Chat.MemoryTool);
        Assert.Equal(MemoryToolMode.Allow, store.Load().Chat.MemoryTool);
    }

    [Fact]
    public void Setting_an_endpoint_repairs_a_wrong_type_one_at_once()
    {
        var service = New(out var store);
        File.WriteAllText(store.ConnectionPath("private"), """{"version":1,"type":"openAiCompatible","name":"Private","endpoint":42}""");
        service.Reload(store.TryRead()!);
        var profile = service.Current.Chat.Connections.Single(p => p.Id == "private");
        Assert.True(profile.EndpointHasWrongType);

        Assert.Empty(service.Update(_ => profile.Endpoint = "https://example.com/v1"));
        Assert.False(profile.EndpointHasWrongType);
        Assert.Equal("https://example.com/v1", store.Load().Chat.Connections.Single(p => p.Id == "private").Endpoint);

        Assert.Empty(service.Update(s => s.Window.FontSize = 20)); // an unrelated edit leaves a still-broken one alone
        File.WriteAllText(store.ConnectionPath("private"), """{"version":1,"type":"openAiCompatible","name":"Private","endpoint":42}""");
        service.Reload(store.TryRead()!);
        Assert.Empty(service.Update(_ => profile.Name = "Renamed"));
        Assert.True(profile.EndpointHasWrongType);
    }

    [Fact]
    public void Taking_in_imported_files_discards_edits_a_failed_save_left_pending()
    {
        var service = New(out var store);
        BlockSettingsFile(store);
        Assert.NotEmpty(service.Update(s => s.Window.FontSize = 24));
        _files.BeforeCopy = null;
        EditSettingsFile(store, tree => tree["window"]!["fontSize"] = 30); // what an import writes

        service.TakeImported();
        Assert.Equal(30, service.Current.Window.FontSize);
        Assert.Empty(service.Update(s => s.General.Language = "ja"));
        Assert.Equal(30, store.Load().Window.FontSize);
    }

    [Fact]
    public void A_reload_during_an_import_does_not_replay_queued_automatic_edits_over_it()
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));
        var valid = File.ReadAllText(store.FilePath);
        File.WriteAllText(store.FilePath, "{");
        Assert.NotEmpty(service.Update(s => s.Window.FontSize = 23, UpdateSource.Automatic));

        service.BeginImport();
        File.WriteAllText(store.FilePath, valid);
        EditSettingsFile(store, tree => tree["window"]!["fontSize"] = 30); // what the import writes
        Assert.False(service.Reload(store.TryRead()!)); // the file watcher fires while the import still runs
        Assert.Equal(30, store.Load().Window.FontSize);

        service.TakeImported();
        Assert.Equal(30, service.Current.Window.FontSize);
        Assert.Empty(service.Update(s => s.General.Language = "ja"));
        Assert.Equal(30, store.Load().Window.FontSize);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_automatic_edit_during_an_import_waits_for_it(bool taken)
    {
        var service = New(out var store);
        Assert.Empty(service.Update(s => s.Window.FontSize = 20));

        service.BeginImport();
        EditSettingsFile(store, tree => tree["window"]!["fontSize"] = 30); // what the import writes
        Assert.NotEmpty(service.Update(s => s.Window.MaxWidth += 1, UpdateSource.Automatic));
        Assert.Equal(30, store.Load().Window.FontSize);

        var width = store.Load().Window.MaxWidth;
        if (taken) service.TakeImported(); else service.EndImport();
        Assert.Equal(30, service.Current.Window.FontSize);
        Assert.Equal(30, store.Load().Window.FontSize);
        Assert.Equal(taken ? width : width + 1, store.Load().Window.MaxWidth); // an import discards it; otherwise it replays
    }

    [Fact]
    public void An_import_that_takes_no_settings_files_resumes_reloads_and_keeps_pending_edits()
    {
        var service = New(out var store);
        BlockSettingsFile(store);
        Assert.NotEmpty(service.Update(s => s.Window.FontSize = 24));
        _files.BeforeCopy = null;

        service.BeginImport();
        EditSettingsFile(store, tree => tree["general"]!["language"] = "ja"); // a hand edit meanwhile
        Assert.False(service.Reload(store.TryRead()!));
        Assert.NotEqual("ja", service.Current.General.Language);

        Assert.True(service.EndImport()); // refused, or wrote only other files: the deferred reload runs
        Assert.Equal("ja", service.Current.General.Language);
        Assert.Equal(24, service.Current.Window.FontSize);
        Assert.Empty(service.Update(s => s.Window.MaxWidth += 1));
        Assert.Equal(24, store.Load().Window.FontSize);
        Assert.False(service.EndImport()); // once only
    }
}

internal static class TestExtensions
{
    public static T Also<T>(this T value, Action<T> change) { change(value); return value; }
}
