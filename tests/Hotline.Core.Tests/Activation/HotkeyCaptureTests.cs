using System.Text.Json;
using Hotline.Core.Activation;
using Hotline.Core.Backends;
using Hotline.Core.Settings;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Activation;

/// <summary>Setting the fallback hotkey by pressing it (Settings › General).</summary>
public class HotkeyCaptureTests
{
    [Theory]
    [InlineData("Esc")]
    [InlineData("Backspace")]
    [InlineData("F1")]
    [InlineData("F12")]
    [InlineData("F24")]
    [InlineData("A")]
    [InlineData("1")]
    [InlineData("Tab")]
    [InlineData("Shift+A")]
    [InlineData("Ctrl+.")]
    [InlineData("Enter")]
    [InlineData("Ctrl+Enter")]
    [InlineData("Ctrl+A")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+X")]
    [InlineData("Ctrl+Y")]
    [InlineData("Ctrl+Z")]
    [InlineData("Ctrl+Tab")]
    [InlineData("Ctrl+Backspace")]
    [InlineData("Ctrl+Shift+Z")]
    [InlineData("Ctrl+Shift+Tab")]
    public void Stop_capture_accepts_exactly_the_file_parser_keys(string text)
    {
        Hotkey key;
        if (text.EndsWith("Enter")) key = new(text.StartsWith("Ctrl") ? HotkeyModifiers.Control : HotkeyModifiers.None, 0x0D);
        else Assert.True(Hotkey.TryParseShortcut(text, out key));
        var capture = HotkeyCapture.Press(key.Modifiers, key.VirtualKey, panel: true, stop: true);
        var accepted = Hotline.Core.Windowing.PanelShortcuts.TryParse("stop", text, out var expected);
        Assert.Equal(accepted ? HotkeyCapture.Outcome.Bound : HotkeyCapture.Outcome.Unsupported, capture.Outcome);
        if (accepted) Assert.Equal(expected.ToString(), capture.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Right_alt_refuses_capture_for_global_and_panel_shortcuts(bool panel)
    {
        var result = HotkeyCapture.Press(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'Q', panel, rightAltDown: true);
        Assert.Equal(HotkeyCapture.Outcome.Waiting, result.Outcome);
        Assert.Null(result.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Left_ctrl_alt_still_binds_after_right_alt_is_released(bool panel)
    {
        Assert.Equal("Ctrl+Alt+Q", HotkeyCapture.Press(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'Q', panel, rightAltDown: false).Text);
    }

    private const uint Esc = 0x1B, Backspace = 0x08, Delete = 0x2E, Ctrl = 0x11, Shift = 0x10, LWin = 0x5B, H = 'H', F13 = 0x7C, F5 = 0x74;

    [Fact]
    public void A_key_with_a_modifier_is_bound()
    {
        var r = HotkeyCapture.Press(HotkeyModifiers.Control | HotkeyModifiers.Alt, H);
        Assert.Equal(HotkeyCapture.Outcome.Bound, r.Outcome);
        Assert.Equal("Ctrl+Alt+H", r.Text);
    }

    [Fact]
    public void F13_to_F24_work_alone()
        => Assert.Equal("F13", HotkeyCapture.Press(HotkeyModifiers.None, F13).Text);

    [Theory]
    [InlineData(Ctrl)]
    [InlineData(Shift)]
    [InlineData(LWin)]
    public void Modifiers_alone_keep_waiting(uint vk)
        => Assert.Equal(HotkeyCapture.Outcome.Waiting, HotkeyCapture.Press(HotkeyModifiers.Control, vk).Outcome);

    [Theory]
    [InlineData(HotkeyModifiers.None, Esc, HotkeyCapture.Outcome.Cancel)]
    [InlineData(HotkeyModifiers.None, Backspace, HotkeyCapture.Outcome.Clear)]
    [InlineData(HotkeyModifiers.None, Delete, HotkeyCapture.Outcome.Clear)]
    [InlineData(HotkeyModifiers.None, F5, HotkeyCapture.Outcome.NeedsModifier)] // a plain key would swallow normal typing in every app
    [InlineData(HotkeyModifiers.Shift, Delete, HotkeyCapture.Outcome.Unsupported)] // an unusable key is unsupported, not "needs a modifier"; settings.json must be able to hold the key
    [InlineData(HotkeyModifiers.Control, Delete, HotkeyCapture.Outcome.Unsupported)]
    public void Special_and_plain_keys_have_their_own_outcome(HotkeyModifiers modifiers, uint vk, HotkeyCapture.Outcome expected)
        => Assert.Equal(expected, HotkeyCapture.Press(modifiers, vk).Outcome);

    [Fact]
    public void A_bound_shortcut_round_trips_through_the_setting()
    {
        var r = HotkeyCapture.Press(HotkeyModifiers.Win | HotkeyModifiers.Shift, 'K');
        Assert.True(Hotkey.TryParse(r.Text, out var parsed));
        Assert.Equal(new Hotkey(HotkeyModifiers.Win | HotkeyModifiers.Shift, 'K'), parsed);
    }

    [Theory]
    [InlineData(HotkeyModifiers.None, 0x20u)]
    [InlineData(HotkeyModifiers.None, 0x09u)]
    [InlineData(HotkeyModifiers.None, 0x41u)]
    [InlineData(HotkeyModifiers.Shift, 0x41u)]
    public void Panel_capture_refuses_typing_keys(HotkeyModifiers held, uint key)
        => Assert.Equal(HotkeyCapture.Outcome.NeedsModifier, HotkeyCapture.Press(held, key, panel: true).Outcome);

    [Theory]
    [InlineData(0x70u)]
    [InlineData(0x87u)]
    public void Panel_capture_allows_function_keys(uint key)
        => Assert.Equal(HotkeyCapture.Outcome.Bound, HotkeyCapture.Press(HotkeyModifiers.None, key, panel: true).Outcome);
}
