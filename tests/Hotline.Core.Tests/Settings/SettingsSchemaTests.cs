using Hotline.Core.Settings;
using Hotline.Core.Text;

namespace Hotline.Core.Tests.Settings;

public class SettingsSchemaTests
{
    [Fact]
    public void Every_page_has_items_and_headers_are_unique_per_page()
    {
        foreach (var page in Enum.GetValues<SettingsPage>())
        {
            var items = SettingsSchema.Items.Where(i => i.Page == page).ToList();
            Assert.NotEmpty(items);
            Assert.Equal(items.Count, items.Select(i => i.Header).Distinct().Count());
        }
    }

    [Fact]
    public void The_fallback_hotkey_applies_live()
    {
        var item = Assert.IsType<HotkeyItem>(SettingsSchema.Items.Single(i => i.Header == nameof(Hotline.Core.Text.Localization.Strings.Set_Hotkey)));
        Assert.False(item.RequiresRestart);
    }

    [Fact]
    public void Toggles_round_trip()
    {
        foreach (var t in SettingsSchema.Items.OfType<ToggleItem>())
        {
            var s = new HotlineSettings();
            var flipped = !t.Get(s);
            t.Set(s, flipped);
            Assert.Equal(flipped, t.Get(SettingsStore.Normalize(s)));
        }
    }

    [Fact]
    public void Number_ranges_survive_normalize()
    {
        foreach (var n in SettingsSchema.Items.OfType<NumberItem>())
        {
            var s = new HotlineSettings();
            n.Set(s, n.Max);
            Assert.Equal(n.Max, n.Get(SettingsStore.Normalize(s)), 3);
            var low = new HotlineSettings();
            n.Set(low, n.Min);
            Assert.InRange(n.Get(SettingsStore.Normalize(low)), n.Min, n.Max);
        }
    }

    [Fact]
    public void Choices_round_trip_and_defaults_are_listed()
    {
        foreach (var c in SettingsSchema.Items.OfType<ChoiceItem>())
        {
            Assert.Contains(c.Options, o => o.Value == c.Get(new HotlineSettings()));
            foreach (var option in c.Options)
            {
                var s = new HotlineSettings();
                c.Set(s, option.Value);
                Assert.Equal(option.Value, c.Get(SettingsStore.Normalize(s)));
            }
        }
    }

    [Fact]
    public void Text_items_round_trip_and_blank_resets_to_the_default()
    {
        foreach (var t in SettingsSchema.Items.OfType<TextItem>())
        {
            var s = new HotlineSettings();
            // A value the item accepts: its placeholder when it checks the format (e.g. a colour).
            var sample = t.Validate is { } valid && !valid("Ctrl+Alt+H") ? t.Placeholder! : "Ctrl+Alt+H";
            t.Set(s, sample);
            Assert.Equal(string.IsNullOrEmpty(sample) ? null : sample, t.Get(s));
            t.Set(s, "  ");
            // Unset, or (for settings that always need a value) the default shown as the placeholder.
            Assert.True(t.Get(s) is null || t.Get(s) == t.Placeholder, $"{t.Header}: {t.Get(s)}");
        }
    }

    // Chat and history: "Reset all shortcuts" follows the last shortcut card.
    [Fact]
    public void Reset_all_shortcuts_follows_the_shortcut_cards()
    {
        var chat = SettingsSchema.Items.Where(i => i.Page == SettingsPage.Chat).ToList();
        var last = chat.FindLastIndex(i => i is ShortcutItem);
        Assert.IsType<ResetShortcutsItem>(chat[last + 1]);
        Assert.Single(SettingsSchema.Items.OfType<ResetShortcutsItem>());
    }

    [Theory]
    [InlineData("en-us", "en-US")]
    [InlineData(" DE ", "de")]
    [InlineData("zh-hans", "zh-Hans")]
    [InlineData("klingon", "system")]
    public void Language_picker_shows_the_canonical_tag(string stored, string shown)
    {
        var item = SettingsSchema.Items.OfType<ChoiceItem>().First(i => i.Header == nameof(Hotline.Core.Text.Localization.Strings.Set_Language));
        var s = new HotlineSettings();
        s.General.Language = stored;
        Assert.Equal(shown, item.Get(s));
    }
}
