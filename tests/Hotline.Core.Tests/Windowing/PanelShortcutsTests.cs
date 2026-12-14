using System.Text.Json;
using Hotline.Core.Activation;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Windowing;

public sealed class PanelShortcutsTests
{
    private static ToolbarModel Read(string map) => ToolbarModel.Resolve("{\"version\":3,\"shortcuts\":" + map + "}");

    [Theory]
    [InlineData("F5", "F5")]
    [InlineData("control+shift+c", "Ctrl+Shift+C")]
    [InlineData("Ctrl+Period", "Ctrl+.")]
    public void Uses_shared_parser_and_canonical_spelling(string text, string expected)
    {
        var model = Read(JsonSerializer.Serialize(new { copyLastAnswer = text }));
        Assert.Equal(expected, model.EffectiveShortcuts()["copyLastAnswer"]);
        Assert.Empty(model.Warnings);
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("42", true)]
    [InlineData("[]", true)]
    [InlineData("true", true)]
    [InlineData("\"Ctrl+Bogus\"", true)]
    [InlineData("\"Enter\"", true)]
    public void Bad_entry_defaults_alone_and_null_defaults_silently(string value, bool warns)
    {
        var model = Read("{\"pin\":" + value + ",\"recent\":\"Ctrl+Q\"}");
        Assert.Equal("Ctrl+P", model.EffectiveShortcuts()["pin"]);
        Assert.Equal("Ctrl+Q", model.EffectiveShortcuts()["recent"]);
        Assert.Equal(warns, model.Warnings.Count > 0);
        Assert.Equal(model, ToolbarModel.Resolve(model.ToJson()));
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("[]", true)]
    [InlineData("42", true)]
    public void Bad_map_defaults_and_null_defaults_silently(string value, bool warns)
    {
        var model = Read(value);
        Assert.Equal(PanelShortcuts.Defaults, model.EffectiveShortcuts());
        Assert.Equal(warns, model.Warnings.Count > 0);
    }

    [Fact]
    public void Defaults_cover_stop_and_all_panel_commands_without_conflicts()
    {
        Assert.Equal(ToolbarModel.BuiltIn.Append("stop").Order(), PanelShortcuts.Defaults.Keys.Order());
        Assert.Equal(PanelShortcuts.Defaults, Read("{}").EffectiveShortcuts());
        Assert.Equal("Esc", PanelShortcuts.Defaults["stop"]);
        var copy = PanelShortcuts.CreateDefaults();
        copy["pin"] = "Ctrl+Q";
        Assert.Equal("Ctrl+P", PanelShortcuts.Defaults["pin"]);
    }

    [Fact]
    public void Settings_rows_edit_reset_and_validate_every_command_in_toolbar()
    {
        foreach (var (id, combo) in PanelShortcuts.Defaults)
        {
            var row = Assert.IsType<ShortcutItem>(SettingsSchema.Items.Single(i => i is ShortcutItem t && t.Id == id));
            Assert.Equal(combo, row.Default);
            Assert.Equal(id == "stop", row.Validate("Esc"));
            Assert.True(row.Validate("Ctrl+Q"));
            Assert.False(row.Validate("Enter"));
            Assert.True(row.Validate(""));
            Assert.True(row.ValidateFor(ToolbarModel.Defaults, ""));
        }
    }

    [Theory]
    [InlineData("Space")]
    [InlineData("Tab")]
    [InlineData("A")]
    [InlineData("Shift+A")]
    [InlineData("Shift+Space")]
    public void Toolbar_bindings_require_a_non_shift_modifier(string text)
    {
        var warnings = new List<ConfigWarning>();
        Assert.Equal("Ctrl+P", PanelShortcuts.Normalize(new Dictionary<string, string> { ["pin"] = text }, "Esc", warnings.Add)["pin"]);
        Assert.Single(warnings);
        var buttons = PanelShortcuts.NormalizeCustom([new("mine", "Mine", "E734", null, "text", false, Shortcut: text)], warn: warnings.Add);
        Assert.Null(buttons[0].Shortcut);
        Assert.Equal(2, warnings.Count);
        Assert.Equal([("shortcuts.invalid", "pin"), ("toolbar.shortcutInvalid", "mine")], warnings.Select(w => (w.Code, (string)w.Args.Single()!)));
        Assert.True(Hotkey.TryParseShortcut(text, out _)); // Stop retains its rule.
    }

    // The message box's editing and focus keys stay the message box's: a toolbar binding would steal them.
    [Theory]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+X")]
    [InlineData("Ctrl+A")]
    [InlineData("Ctrl+Z")]
    [InlineData("Ctrl+Y")]
    [InlineData("Ctrl+Shift+Z")]
    [InlineData("Ctrl+Tab")]
    [InlineData("Ctrl+Shift+Tab")]
    [InlineData("Ctrl+Backspace")]
    public void Toolbar_bindings_refuse_the_message_boxs_editing_keys(string text)
    {
        Assert.False(Hotkey.TryParseToolbarShortcut(text, out _));
        var warnings = new List<ConfigWarning>();
        Assert.Equal("Ctrl+P", PanelShortcuts.Normalize(new Dictionary<string, string> { ["pin"] = text }, "Esc", warnings.Add)["pin"]);
        Assert.Single(warnings);
        var buttons = PanelShortcuts.NormalizeCustom([new("mine", "Mine", "E734", null, "text", false, Shortcut: text)], warn: warnings.Add);
        Assert.Null(buttons[0].Shortcut);
        Assert.Equal(2, warnings.Count);
        Assert.Equal([("shortcuts.invalid", "pin"), ("toolbar.shortcutInvalid", "mine")], warnings.Select(w => (w.Code, (string)w.Args.Single()!)));
        Assert.True(Hotkey.TryParseShortcut(text, out var key));
        Assert.NotEqual(HotkeyCapture.Outcome.Bound, HotkeyCapture.Press(key.Modifiers, key.VirtualKey, panel: true).Outcome);
    }

    [Fact]
    public void Every_default_toolbar_binding_is_allowed()
    {
        foreach (var (id, text) in PanelShortcuts.Defaults) Assert.True(PanelShortcuts.TryParse(id, text, out _), id + ": " + text);
        Assert.True(Hotkey.TryParseToolbarShortcut("Ctrl+Shift+V", out _)); // only the exact editing combos are taken
    }

    [Fact]
    public void Case_insensitive_duplicate_ids_use_last_value_with_warning()
    {
        var warnings = new List<ConfigWarning>();
        var result = PanelShortcuts.Normalize([new("PIN", "Ctrl+K"), new("pin", "Ctrl+Q")], "Esc", warnings.Add);
        Assert.Equal("Ctrl+Q", result["pin"]);
        var duplicate = Assert.Single(warnings);
        Assert.Equal("shortcuts.duplicate", duplicate.Code);
        Assert.Equal(["pin"], duplicate.Args);
    }
}
