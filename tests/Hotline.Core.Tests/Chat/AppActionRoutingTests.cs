using Hotline.Core.Activation;
using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Chat;

public sealed class AppActionRoutingTests
{
    [Theory]
    [InlineData("summarize")]
    [InlineData(null)]
    public void An_emptied_edit_stages_the_action_with_its_own_draft(string? quickAction)
    {
        var action = new AppActionRequest(quickAction, "selection", null, FromWindows: true)
        { ProtocolForResults = true, HasInputText = true };
        var hasDraft = AppActionRouting.HasDraft("", hasAttachments: false, voiceActive: false, preparing: false, editing: true);

        Assert.Equal(AppActionDelivery.Stage, AppActionRouting.Route(action, hasDraft, editing: true));
        Assert.True(hasDraft);
    }
}
