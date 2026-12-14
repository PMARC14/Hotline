using Hotline.Core.Activation;

namespace Hotline.Core.Tests.Activation;

/// <summary>A plain hotline://key link (any web page can send one) may show or toggle the panel, nothing more (E1).</summary>
public sealed class KeyLinkTests
{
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
