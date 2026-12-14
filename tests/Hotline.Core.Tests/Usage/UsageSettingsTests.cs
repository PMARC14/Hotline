using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Usage;

public sealed class UsageSettingsTests : TempDirTest
{
    [Fact]
    public void Usage_item_and_shortcut_are_built_in()
    {
        Assert.Contains("usage", ToolbarModel.BuiltIn);
        Assert.Equal("Ctrl+Shift+L", PanelShortcuts.Defaults["usage"]);
        Assert.Contains("usage", PanelShortcuts.AddedAfterFreeze); // a custom button may already use Ctrl+Shift+L
        Assert.Equal("Usage limits", Strings.ResourceManager.GetString("Bar_usage", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Usage_item_is_not_on_the_default_bar()
    {
        var model = ToolbarModel.Resolve("{\"version\":3}");
        Assert.DoesNotContain("usage", model.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void UsageMeter_setting_defaults_to_true_and_round_trips()
    {
        Assert.True(new HotlineSettings().Chat.UsageMeter);
        Directory.CreateDirectory(_dir);
        var store = new SettingsStore(_dir);
        var settings = new HotlineSettings();
        settings.Chat.UsageMeter = false;
        store.Save(settings);
        Assert.Contains("\"usageMeter\": false", File.ReadAllText(Path.Combine(_dir, "settings.json")), StringComparison.Ordinal);
        Assert.False(Assert.IsType<HotlineSettings>(store.TryRead()).Chat.UsageMeter);
    }

    [Fact]
    public void UsageMeter_has_a_settings_page_toggle()
    {
        var item = SettingsSchema.Items.OfType<ToggleItem>().Single(i => i.Header == nameof(Strings.Set_UsageMeter));
        var s = new HotlineSettings();
        item.Set(s, false);
        Assert.False(s.Chat.UsageMeter);
    }

    [Fact]
    public void The_guide_explains_the_usage_meter()
    {
        Assert.Contains("Usage", Guide.Sections);
        Assert.Contains("Ctrl+Shift+L", Strings.ResourceManager.GetString(Guide.BodyKey("Usage"), System.Globalization.CultureInfo.InvariantCulture));
    }
}
