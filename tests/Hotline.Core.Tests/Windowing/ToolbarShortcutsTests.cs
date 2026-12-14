using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Settings;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Windowing;

/// <summary>The toolbar shortcut map in toolbar.json: duplicates, conflicts, invalid and legacy values, and the Settings rows.</summary>
public sealed class ToolbarShortcutsTests : TempDirTest
{
    [Fact]
    public void Last_duplicate_position_decides_file_order_for_conflicts()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"bottom":{"left":["pin"]},"shortcuts":{"pin":"Ctrl+K","recent":"Ctrl+Q","pin":"Ctrl+Q"}}""");
        Assert.Equal("Ctrl+Q", model.ShortcutText("pin"));
        Assert.Equal("Ctrl+Q", model.EffectiveShortcuts()["recent"]);
        Assert.Equal("", model.EffectiveShortcuts()["pin"]);
    }

    [Fact]
    public void Resolving_again_removes_stale_conflict_warnings_when_a_binding_is_freed()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"bottom":{"left":["pin"]},"shortcuts":{"newChat":"","stop":"Ctrl+N"},"buttons":{"mine":{"text":"hi","shortcut":"Ctrl+N"}}}""");
        Assert.Single(model.Warnings);
        var freed = ToolbarEditor.SetShortcut(model, "stop", "Esc").ResolveShortcuts();
        Assert.Equal("Ctrl+N", freed.Buttons[0].Shortcut);
        Assert.Empty(freed.Warnings);
    }

    [Theory]
    [InlineData("""{"CHAT":{"SHORTCUTS":{"PIN":"Ctrl+Q"}}}""", "Ctrl+P")]
    [InlineData("{broken", "Ctrl+P")]
    public void Legacy_settings_are_ignored_even_when_toolbar_has_no_map(string settings, string expected)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), settings);
        var path = Path.Combine(_dir, "toolbar.json");
        File.WriteAllText(path, """{"version":3,"bottom":{"left":["pin"]}}""");
        var load = ToolbarFile.Load(path);
        Assert.Null(load.Error);
        Assert.Equal(expected, load.Model.ShortcutText("pin"));
        Assert.Equal(new[] { "pin" }, load.Model.Items(Quadrant.BottomLeft));
    }

    [Fact]
    public void Case_variant_toolbar_ids_show_and_save_the_last_requested_value()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"shortcuts":{"PIN":"Ctrl+K","pin":"Ctrl+Q"}}""");
        Assert.Equal("Ctrl+Q", model.ShortcutText("pin"));
        Assert.Equal("Ctrl+Q", model.EffectiveShortcuts()["pin"]);
        Assert.Contains(model.Warnings, w => w.Code == "shortcuts.duplicate" && w.Args.Any(a => string.Equals($"{a}", "pin", StringComparison.OrdinalIgnoreCase)));
        Assert.Single(model.Shortcuts!);
    }

    [Fact]
    public void Settings_conflicts_include_defaults_restored_for_invalid_values()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"shortcuts":{"model":"Space"}}""");
        Assert.False(PanelShortcuts.CanBind(model, "pin", "Ctrl+M"));
    }

    [Fact]
    public void Absent_toolbar_map_reserves_shipped_defaults_and_editor_keeps_requested_custom_combo()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"buttons":{"mine":{"text":"hi","shortcut":"Ctrl+N"}}}""");
        Assert.Null(model.Buttons[0].Shortcut);
        Assert.Equal("Ctrl+N", model.Buttons[0].RequestedShortcut);
        var moved = ToolbarEditor.Show(model, "mine", Quadrant.TopLeft);
        Assert.Contains("mine", moved.Items(Quadrant.TopLeft));
        Assert.Equal("Ctrl+N", moved.Buttons[0].RequestedShortcut);
    }

    [Fact]
    public void Shortcut_save_keeps_stamped_backup_and_legacy_raw_values()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "toolbar.json");
        const string original = """{"version":3,"shortcuts":{"pin":"Shift+A","future":"Ctrl+K","recent":""}}""";
        File.WriteAllText(path, original);
        ToolbarFile.Save(path, ToolbarEditor.SetShortcut(ToolbarFile.Load(path).Model, "model", "Ctrl+Q"));
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(_dir, "backups"), "toolbar.json", SearchOption.AllDirectories))));
        var again = ToolbarFile.Load(path).Model;
        Assert.Equal("Shift+A", again.ShortcutText("pin"));
        Assert.Equal("Ctrl+Q", again.ShortcutText("model"));
    }

    [Fact]
    public void Shortcut_reference_profile_has_builtins_pickers_disabled_and_custom_bindings()
    {
        var profile = Assert.Single(ToolbarProfiles.All, p => p.Name == "shortcuts");
        var model = ToolbarModel.Resolve(profile.Json);
        Assert.Equal("Ctrl+Q", model.EffectiveShortcuts()["pin"]);
        Assert.Equal("F6", model.EffectiveShortcuts()["model"]);
        Assert.Equal("", model.EffectiveShortcuts()["recent"]);
        Assert.Equal("Ctrl+Shift+1", Assert.Single(model.Buttons).Shortcut);
        Assert.Empty(model.Warnings);
    }

    [Fact]
    public void Toolbar_map_preserves_disabled_invalid_unknown_and_last_duplicate_through_editor()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"shortcuts":{"pin":"Ctrl+Q","pin":"Shift+A","recent":"","future":"Ctrl+K","model":42}}""");
        Assert.NotEmpty(model.Warnings);
        var moved = ToolbarEditor.MoveTo(model, "pin", Quadrant.TopLeft, 0);
        using var document = JsonDocument.Parse(moved.ToJson(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var map = document.RootElement.GetProperty("shortcuts");
        Assert.Equal("Shift+A", map.GetProperty("pin").GetString());
        Assert.Equal("", map.GetProperty("recent").GetString());
        Assert.Equal("Ctrl+K", map.GetProperty("future").GetString());
        Assert.Equal(42, map.GetProperty("model").GetInt32());
    }

    [Fact]
    public void Runtime_custom_conflict_does_not_overwrite_requested_value_on_save()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"shortcuts":{},"buttons":{"one":{"text":"one","shortcut":"Ctrl+K"},"two":{"text":"two","shortcut":"Ctrl+K"}}}""");
        Assert.Null(model.Buttons[1].Shortcut);
        using var document = JsonDocument.Parse(model.ToJson(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        Assert.Equal("Ctrl+K", document.RootElement.GetProperty("buttons").GetProperty("two").GetProperty("shortcut").GetString());
    }

    [Fact]
    public void Blank_settings_row_disables_instead_of_resetting()
    {
        var row = Assert.IsType<ShortcutItem>(SettingsSchema.Items.Single(i => i.Header == "Bar_pin"));
        Assert.True(row.Validate(""));
        Assert.False(row.Validate("Shift+A"));
        Assert.True(row.ValidateFor(ToolbarModel.Defaults, ""));
    }

    [Fact]
    public void Conflicts_resolve_only_effective_builtins_and_raw_values_survive_save()
    {
        var model = ToolbarModel.Resolve("""{"version":3,"bottom":{"left":["pin"]},"shortcuts":{"recent":"Ctrl+P","pin":"Ctrl+P","model":"Space","future":"Ctrl+K"}}""");
        Assert.Equal("", model.EffectiveShortcuts()["pin"]);
        Assert.Equal("Ctrl+P", model.ShortcutText("pin"));
        Assert.Equal("Ctrl+M", model.EffectiveShortcuts()["model"]);
        Assert.DoesNotContain("future", model.EffectiveShortcuts().Keys);
        Assert.Equal(3, model.Warnings.Count);
        Assert.Equal("Ctrl+P", ToolbarModel.Resolve(model.ToJson()).ShortcutText("pin"));
    }

    [Fact]
    public void Settings_row_rejects_stop_builtin_custom_conflicts_and_reset_removes_override()
    {
        var toolbar = ToolbarModel.Resolve("""{"version":3,"shortcuts":{"stop":"Ctrl+J"},"buttons":{"mine":{"text":"hi","shortcut":"Ctrl+K"}}}""");
        var row = Assert.IsType<ShortcutItem>(SettingsSchema.Items.Single(i => i.Header == "Bar_pin"));
        Assert.False(row.ValidateFor(toolbar, "Ctrl+J"));
        Assert.False(row.ValidateFor(toolbar, "Ctrl+N"));
        Assert.False(row.ValidateFor(toolbar, "Ctrl+K"));
        Assert.True(row.ValidateFor(toolbar, "Ctrl+Q"));
        var set = ToolbarEditor.SetShortcut(toolbar, "pin", "Ctrl+Q");
        Assert.Equal("Ctrl+Q", set.ShortcutText("pin"));
        Assert.False(ToolbarEditor.SetShortcut(set, "pin", null).Shortcuts!.ContainsKey("pin"));
    }
}
