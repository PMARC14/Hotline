using System.Collections;
using System.Globalization;
using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Diagnostics;

public class ConfigWarningTests
{
    [Theory]
    [InlineData(nameof(Strings.BarW_NoItems), "toolbar.noItems")]
    [InlineData(nameof(Strings.Bar_DuplicateButton), "toolbar.duplicateButton")]
    [InlineData(nameof(Strings.Shortcuts_Duplicate), "shortcuts.duplicate")]
    [InlineData(nameof(Strings.Mcp_BadEnvValue), "mcp.badEnvValue")]
    [InlineData(nameof(Strings.Plugin_BadButtonId), "plugin.badButtonId")]
    public void The_code_is_derived_from_the_resource_key(string key, string code)
        => Assert.Equal(code, ConfigWarning.Of(key).Code);

    [Fact]
    public void Every_resource_key_gets_its_own_code()
    {
        var keys = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, true)!
            .Cast<DictionaryEntry>().Select(e => (string)e.Key).ToList();
        var clashes = keys.GroupBy(ConfigWarning.CodeFor).Where(g => g.Count() > 1).Select(g => string.Join("/", g)).ToList();
        Assert.True(clashes.Count == 0, string.Join(", ", clashes));
    }

    [Fact]
    public void Equal_keys_and_values_are_one_warning_whatever_the_list_instance()
    {
        var a = ConfigWarning.Of(nameof(Strings.BarW_TooMany), "menu", 40);
        var b = new ConfigWarning(nameof(Strings.BarW_TooMany), new List<object?> { "menu", 40 });
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Single(new[] { a, b }.Distinct());
        Assert.NotEqual(a, ConfigWarning.Of(nameof(Strings.BarW_TooMany), "menu", 41));
        Assert.NotEqual(a, ConfigWarning.Of(nameof(Strings.BarW_List), "menu", 40));
        Assert.Empty(new[] { a }.Except([b]));
    }

    [Fact]
    public void English_and_log_text_hold_the_code_and_the_filled_in_sentence()
    {
        var w = ConfigWarning.Of(nameof(Strings.BarW_TooMany), "menu", 40);
        Assert.Equal(string.Format(CultureInfo.InvariantCulture, Strings.BarW_TooMany, "menu", 40), w.English);
        Assert.Contains("menu", w.English);
        Assert.Contains("40", w.English);
        Assert.Equal("toolbar.tooMany: " + w.English, w.LogText);
        Assert.Equal(Strings.Bar_OldVersionUnsupported, ConfigWarning.Of(nameof(Strings.Bar_OldVersionUnsupported)).English);
    }

    [Fact]
    public void Text_follows_the_interface_language_when_shown_and_logs_stay_English()
    {
        var w = ConfigWarning.Of(nameof(Strings.BarW_Version), "7", ToolbarModel.CurrentVersion);
        var de = CultureInfo.GetCultureInfo("de");
        var german = string.Format(de, Strings.ResourceManager.GetString(nameof(Strings.BarW_Version), de)!, "7", ToolbarModel.CurrentVersion);
        Assert.NotEqual(w.English, german);
        Assert.Equal(german, w.Text(de));
        Assert.Equal(w.English, w.Text()); // tests run in English
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = de; // made before the change, shown after it
            Assert.Equal(german, w.Text());
            Assert.StartsWith("toolbar.version: ", w.LogText);
            Assert.EndsWith(string.Format(CultureInfo.InvariantCulture, Strings.ResourceManager.GetString(nameof(Strings.BarW_Version), CultureInfo.InvariantCulture)!, "7", ToolbarModel.CurrentVersion), w.LogText);
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void Key_is_code_and_values_and_never_the_translated_text()
    {
        var w = ConfigWarning.Of(nameof(Strings.BarW_TooMany), "menu", 40);
        Assert.Equal("15:toolbar.tooMany;4:menu;2:40;", w.Key);
        Assert.Equal("15:toolbar.noItems;", ConfigWarning.Of(nameof(Strings.BarW_NoItems)).Key);
    }
}
