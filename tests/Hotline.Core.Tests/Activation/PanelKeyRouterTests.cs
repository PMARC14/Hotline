using Hotline.Core.Activation;

namespace Hotline.Core.Tests.Activation;

/// <summary>Panel shortcuts before text editing (moved out of ChatPresenter unchanged).</summary>
public sealed class PanelKeyRouterTests
{
    private const uint Esc = 0x1B, N = 0x4E, P = 0x50;
    private static readonly KeyValuePair<string, string>[] Shortcuts =
        [new("stop", "Esc"), new("newChat", "Ctrl+N"), new("pin", "Ctrl+P"), new("mine", "Ctrl+N")];

    private static PanelKeyAction Route(uint key, HotkeyModifiers held = HotkeyModifiers.None, bool repeat = false, bool rightAlt = false,
        bool composing = false, bool answering = false, uint? original = null) =>
        PanelKeyRouter.Route(key, original ?? key, held, repeat, rightAlt, composing, answering, Shortcuts);

    [Fact]
    public void A_matching_shortcut_runs_the_first_command_that_holds_it() =>
        Assert.Equal(new PanelKeyAction.Invoke("newChat"), Route(N, HotkeyModifiers.Control));

    [Fact]
    public void Stop_runs_only_while_an_answer_is_written_and_also_for_a_repeat()
    {
        Assert.Equal(new PanelKeyAction.Stop(), Route(Esc, answering: true));
        Assert.Equal(new PanelKeyAction.Stop(), Route(Esc, answering: true, repeat: true));
        Assert.Equal(PanelKeyAction.Nothing, Route(Esc)); // not answering: Esc is the panel's (hide), not a toolbar command
    }

    [Fact]
    public void Repeats_AltGr_IME_composition_and_unmatched_keys_do_nothing()
    {
        Assert.Equal(PanelKeyAction.Nothing, Route(N, HotkeyModifiers.Control, repeat: true));
        Assert.Equal(PanelKeyAction.Nothing, Route(P, HotkeyModifiers.Control, rightAlt: true));
        Assert.Equal(PanelKeyAction.Nothing, Route(N, HotkeyModifiers.Control, composing: true));
        Assert.Equal(PanelKeyAction.Nothing, Route(PanelKeyRouter.ProcessKey, HotkeyModifiers.Control));
        Assert.Equal(PanelKeyAction.Nothing, Route(N, HotkeyModifiers.Control, original: PanelKeyRouter.ProcessKey));
        Assert.Equal(PanelKeyAction.Nothing, Route(N)); // N without Ctrl is typing
        Assert.Equal(PanelKeyAction.Nothing, Route(Esc, answering: true, composing: true));
    }

    [Fact]
    public void Right_Alt_without_Ctrl_is_not_AltGr() =>
        Assert.Equal(new PanelKeyAction.Invoke("pin"), PanelKeyRouter.Route(P, P, HotkeyModifiers.Alt, false, true, false, false, [new("pin", "Alt+P")]));
}
