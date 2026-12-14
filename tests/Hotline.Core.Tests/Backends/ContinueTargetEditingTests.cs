using Hotline.Core.Backends;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public sealed class ContinueTargetEditingTests
{
    [Fact]
    public void Shared_is_unset_and_none_is_explicitly_empty()
    {
        var settings = new HotlineSettings();
        var profile = new ConnectionProfile();

        profile.ContinueIn = ContinueTargets.CreateOverride(settings, ConnectionContinueMode.Shared);
        Assert.Null(profile.ContinueIn);
        Assert.Equal(ConnectionContinueMode.Shared, ContinueTargets.ModeFor(profile));

        profile.ContinueIn = ContinueTargets.CreateOverride(settings, ConnectionContinueMode.None);
        Assert.Empty(profile.ContinueIn!);
        Assert.Equal(ConnectionContinueMode.None, ContinueTargets.ModeFor(profile));
    }

    [Fact]
    public void An_own_list_copies_the_shared_targets()
    {
        var settings = new HotlineSettings();
        var target = new ContinueTarget(ContinueKind.Web, "Custom", Url: "https://example.com/");
        settings.Chat.ContinueIn = [target];
        var profile = new ConnectionProfile { ContinueIn = ContinueTargets.CreateOverride(settings, ConnectionContinueMode.Own) };

        Assert.Equal(ConnectionContinueMode.Own, ContinueTargets.ModeFor(profile));
        Assert.Equal(target, Assert.Single(profile.ContinueIn!));
        profile.ContinueIn!.Clear();
        Assert.Equal(target, Assert.Single(settings.Chat.ContinueIn));
    }

    [Fact]
    public void An_own_list_uses_the_llama_cpp_preset_when_the_shared_list_is_empty()
    {
        var settings = new HotlineSettings();
        settings.Chat.ContinueIn = [];

        var own = ContinueTargets.CreateOverride(settings, ConnectionContinueMode.Own);

        Assert.Equal(ContinueTargets.ReadyMade[0].Target, Assert.Single(own!));
    }
}
