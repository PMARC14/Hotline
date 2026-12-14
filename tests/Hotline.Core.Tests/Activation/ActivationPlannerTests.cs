using System.Diagnostics;
using Hotline.Core.Activation;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Platform;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Theming;

namespace Hotline.Core.Tests.Activation;

public class ActivationPlannerTests
{
    // uri null = no URI at all. A cold-start key press arrives as ProtocolForResults and is parsed the same way.
    [Theory]
    // any web page can launch hotline://key too: the key's action runs, but never reads the selection (only the key itself
    // does: the fast path, or a cold start's ProtocolForResults, which a web page can't send)
    [InlineData(ActivationKind.Protocol, "hotline://key?state=Tap", false, KeyEvent.Tap, false, false, false)]
    [InlineData(ActivationKind.ProtocolForResults, "hotline://key?state=Down", true, KeyEvent.HoldStart, false, false, true)]
    // any web page can launch hotline://open: show the popup, never read the selection
    [InlineData(ActivationKind.Protocol, "hotline://open", false, null, true, false, false)]
    [InlineData(ActivationKind.Protocol, null, false, null, true, false, false)]
    [InlineData(ActivationKind.Protocol, "hotline://answer", false, null, true, false, false)] // answer notification click
    [InlineData(ActivationKind.Protocol, "hotline://settings", false, null, false, true, true)]
    [InlineData(ActivationKind.Protocol, "hotline://tray", false, null, false, false, true)]
    [InlineData(ActivationKind.ProtocolForResults, "hotline://tray", true, null, false, false, true)]
    [InlineData(ActivationKind.StartupTask, null, true, null, false, false, true)] // sign-in startup stays in the tray
    [InlineData(ActivationKind.Launch, null, true, null, true, false, true)]
    [InlineData(ActivationKind.Launch, null, false, null, true, false, true)]
    [InlineData(ActivationKind.Other, null, false, null, true, false, true)]
    [InlineData(ActivationKind.StartupTask, null, false, null, true, false, true)]
    public void Activation_requests_map_to_plans(ActivationKind kind, string? uri, bool first, KeyEvent? key, bool showPopup, bool openSettings, bool readSelection)
        => Assert.Equal(new ActivationPlan(key, showPopup, openSettings, ReadSelection: readSelection),
            ActivationPlanner.Plan(new ActivationRequest(kind, uri is null ? null : new Uri(uri), first)));

    [Fact]
    public void A_settings_link_with_a_state_opens_settings_and_is_not_a_key()
    {
        var plan = ActivationPlanner.Plan(new ActivationRequest(ActivationKind.Protocol, new Uri("hotline://settings?state=tap"), false));
        Assert.Null(plan.Key);
        Assert.True(plan.OpenSettings);
    }

    [Theory]
    [InlineData("hotline://settings?page=Connections", "Connections")]
    [InlineData("hotline://settings?state=tap&page=Backup", "Backup")]
    [InlineData("hotline://settings?page=", null)]
    [InlineData("hotline://settings", null)]
    public void A_settings_link_can_name_the_page_to_open(string uri, string? page)
    {
        var plan = ActivationPlanner.Plan(new ActivationRequest(ActivationKind.Protocol, new Uri(uri), false));
        Assert.True(plan.OpenSettings);
        Assert.Equal(page, plan.SettingsPage);
    }
}
