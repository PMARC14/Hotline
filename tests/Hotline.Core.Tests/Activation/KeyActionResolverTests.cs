using Hotline.Core.Activation;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Activation;

public class KeyActionResolverTests
{
    [Theory]
    [InlineData(KeyEvent.Tap, KeyAction.TogglePopup)]
    [InlineData(KeyEvent.HoldStart, KeyAction.NewChat)]
    [InlineData(KeyEvent.HoldStop, KeyAction.None)] // releasing a hold does nothing in v1
    public void Defaults_tap_toggles_and_hold_starts_new_chat(KeyEvent e, KeyAction expected)
        => Assert.Equal(expected, KeyActionResolver.Resolve(e, new ActivationSettings()));

    [Fact]
    public void Custom_mapping_is_respected()
    {
        var s = new ActivationSettings { Tap = KeyAction.NewChat, Hold = KeyAction.CaptureWindow };
        Assert.Equal(KeyAction.NewChat, KeyActionResolver.Resolve(KeyEvent.Tap, s));
        Assert.Equal(KeyAction.CaptureWindow, KeyActionResolver.Resolve(KeyEvent.HoldStart, s));
    }

    // A plain hotline://key link (any web page can send one) may show or toggle the panel, nothing more.
    [Theory]
    [InlineData(KeyAction.TogglePopup, KeyAction.TogglePopup)]
    [InlineData(KeyAction.ShowPopup, KeyAction.ShowPopup)]
    [InlineData(KeyAction.None, KeyAction.None)]
    [InlineData(KeyAction.NewChat, KeyAction.ShowPopup)] // would drop the open chat and its attachments
    [InlineData(KeyAction.CaptureWindow, KeyAction.ShowPopup)] // would screenshot the app in front
    [InlineData(KeyAction.RegionSelect, KeyAction.ShowPopup)]
    public void A_link_runs_only_actions_that_take_or_lose_nothing(KeyAction configured, KeyAction runs) =>
        Assert.Equal(runs, KeyActionResolver.ForLink(configured));
}
