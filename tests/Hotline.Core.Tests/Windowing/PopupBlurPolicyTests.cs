using Hotline.Core.Activation;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Windowing;

/// <summary>What the panel does when it loses focus.</summary>
public sealed class PopupBlurPolicyTests
{
    private const nint Panel = 0x10, Other = 0x20;
    private const nint KeyFrame = 0x30;
    private const string KeyFrameClass = "CopilotKeyPressFocusFrame";
    private static readonly PopupBlurState OpenPanel = new(Open: true, Visible: true, HideOnBlur: true, Modal: 0,
        Pinned: false, HasSessionSpot: false, SinceShownMs: 2000, Reclaimed: 0, Shows: 2);

    private static BlurAction FocusGoesTo(BlurSource source, PopupBlurState state, nint window = Other,
        string windowClass = "Notepad", Func<bool>? keepOnKeyPress = null, Func<bool>? console = null) =>
        PopupBlurPolicy.Consider(source, state, window, Panel, windowClass, keepOnKeyPress ?? (() => false), console ?? (() => false));

    [Theory]
    [InlineData(BlurSource.Deactivated, BlurSource.ForegroundHook)]
    [InlineData(BlurSource.ForegroundHook, BlurSource.Deactivated)]
    public void Dictation_keeps_the_panel_on_the_key_frame_but_a_later_click_away_hides_it(BlurSource first, BlurSource second)
    {
        static bool Dictating() => true;
        Assert.Equal(BlurAction.Keep, FocusGoesTo(first, OpenPanel, KeyFrame, KeyFrameClass, Dictating));
        Assert.Equal(BlurAction.Keep, FocusGoesTo(second, OpenPanel, KeyFrame, KeyFrameClass, Dictating));
        Assert.Equal(BlurAction.Hide, FocusGoesTo(first, OpenPanel, keepOnKeyPress: Dictating));
    }

    [Theory]
    [InlineData(BlurSource.Deactivated, 100)]
    [InlineData(BlurSource.ForegroundHook, 100)]
    [InlineData(BlurSource.Deactivated, 2000)]
    [InlineData(BlurSource.ForegroundHook, 2000)]
    public void The_toggle_that_follows_the_key_frame_close_keeps_the_panel_closed(BlurSource source, long sinceShownMs)
    {
        var clock = new ManualTimeProvider();
        var guard = new PopupToggleGuard(clock, TimeSpan.FromMilliseconds(300));
        var panel = OpenPanel with { SinceShownMs = sinceShownMs };

        Assert.Equal(BlurAction.HideForKeyPress, FocusGoesTo(source, panel, KeyFrame, KeyFrameClass));
        guard.NoteHidden();
        panel = panel with { Open = false }; // visibility can lag while the panel is closing
        Assert.Equal(BlurAction.Keep, FocusGoesTo(BlurSource.Deactivated, panel));
        Assert.Equal(BlurAction.Keep, FocusGoesTo(BlurSource.ForegroundHook, panel, KeyFrame, KeyFrameClass));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.False(guard.ShouldShowOnToggle(isVisible: false));
        clock.Advance(TimeSpan.FromMilliseconds(201));
        Assert.True(guard.ShouldShowOnToggle(isVisible: false));
    }

    [Theory]
    [InlineData(true, 0, KeyFrameClass, false, BlurAction.HideForKeyPress)]
    [InlineData(true, 0, KeyFrameClass, true, BlurAction.Keep)] // dictation, or the tap does something else
    [InlineData(true, 1, KeyFrameClass, false, BlurAction.Keep)] // a dialog or capture holds the panel
    [InlineData(false, 0, KeyFrameClass, false, BlurAction.Keep)]
    [InlineData(true, 0, "Chrome_WidgetWin_1", false, BlurAction.WatchClickAway)]
    public void The_Copilot_key_has_priority_over_ordinary_blur(bool visible, int modal, string taker, bool keep, BlurAction expected)
    {
        var checks = 0;
        bool KeepOnKeyPress() { checks++; return keep; }
        var state = OpenPanel with { Visible = visible, Modal = modal, Pinned = true, HasSessionSpot = true, HideOnBlur = false };
        Assert.Equal(expected, FocusGoesTo(BlurSource.Deactivated, state, Other, taker, KeepOnKeyPress));
        Assert.Equal(visible && modal == 0 && taker == KeyFrameClass ? 1 : 0, checks);
    }

    [Theory]
    [InlineData(true, 0, true, true)]
    [InlineData(false, 0, true, false)]
    [InlineData(true, 1, true, false)]
    [InlineData(true, 0, false, false)] // no moved spot: nothing to forget
    public void A_pinned_moved_panel_watches_for_a_click_into_another_app(bool pinned, int modal, bool moved, bool watches)
    {
        var state = OpenPanel with { Pinned = pinned, Modal = modal, HasSessionSpot = moved, HideOnBlur = false };
        Assert.Equal(watches ? BlurAction.WatchClickAway : BlurAction.Keep, FocusGoesTo(BlurSource.Deactivated, state));
    }

    [Fact]
    public void Only_another_apps_window_counts_as_clicking_away()
    {
        Assert.True(PopupBlurPolicy.IsClickAway(true, true, Other, Panel, "Notepad", () => false));
        Assert.False(PopupBlurPolicy.IsClickAway(false, true, Other, Panel, "Notepad", () => false)); // closed by the key meanwhile
        Assert.False(PopupBlurPolicy.IsClickAway(true, false, Other, Panel, "Notepad", () => false)); // unpinned (forgets anyway)
        Assert.False(PopupBlurPolicy.IsClickAway(true, true, 0, Panel, "", () => false));
        Assert.False(PopupBlurPolicy.IsClickAway(true, true, Panel, Panel, "WinUIDesktopWin32WindowClass", () => false));
        Assert.False(PopupBlurPolicy.IsClickAway(true, true, Other, Panel, "Shell_TrayWnd", () => false));
        Assert.False(PopupBlurPolicy.IsClickAway(true, true, Other, Panel, "Notepad", () => true)); // Hotline's own or a CLI's
    }

    [Theory]
    [InlineData(100, 0, 1, true)]
    [InlineData(100, 2, 1, true)] // the first show after launch: up to three times
    [InlineData(100, 3, 1, false)]
    [InlineData(100, 0, 2, true)]
    [InlineData(100, 1, 2, false)] // later shows: once
    [InlineData(1500, 0, 1, false)] // too long after opening: the user clicked away
    public void Focus_lost_right_after_opening_is_taken_back(long sinceShownMs, int reclaimed, int shows, bool reclaims)
    {
        var state = OpenPanel with { SinceShownMs = sinceShownMs, Reclaimed = reclaimed, Shows = shows };
        Assert.Equal(reclaims ? BlurAction.ReclaimAfterShow : BlurAction.Hide, FocusGoesTo(BlurSource.Deactivated, state));
    }

    [Fact]
    public void A_panel_closed_right_after_opening_never_takes_focus_back()
    {
        // The key pressed twice quickly: the second press closes it, and the focus that leaves is the close, not Windows
        // handing focus back on a cold start. Taking it back made an invisible panel the foreground window.
        Assert.Equal(BlurAction.Keep, FocusGoesTo(BlurSource.Deactivated, OpenPanel with { Open = false, SinceShownMs = 100 }));
    }

    [Fact]
    public void A_blur_hides_unless_focus_came_back_is_pending_or_went_to_a_program_hotline_started()
    {
        BlurAction Consider(nint fg, bool retried = false, bool console = false, bool visible = true, bool hideOnBlur = true, int modal = 0, bool pinned = false) =>
            FocusGoesTo(retried ? BlurSource.Retry : BlurSource.Deactivated,
                OpenPanel with { Visible = visible, HideOnBlur = hideOnBlur, Modal = modal, Pinned = pinned }, fg, console: () => console);
        Assert.Equal(BlurAction.Hide, Consider(Other));
        Assert.Equal(BlurAction.Keep, Consider(Panel)); // it came back
        Assert.Equal(BlurAction.Retry, Consider(0)); // mid-switch: look again
        Assert.Equal(BlurAction.Hide, Consider(0, retried: true));
        Assert.Equal(BlurAction.Reclaim, Consider(Other, console: true));
        Assert.Equal(BlurAction.Keep, Consider(Other, visible: false));
        Assert.Equal(BlurAction.Keep, Consider(Other, hideOnBlur: false));
        Assert.Equal(BlurAction.Keep, Consider(Other, modal: 1));
        Assert.Equal(BlurAction.Keep, Consider(Other, pinned: true));
    }

    [Theory]
    [InlineData("ConsoleWindowClass", true, false, false, true)]
    [InlineData("PseudoConsoleWindow", false, true, false, true)]
    [InlineData("ConsoleWindowClass", false, false, false, false)]
    [InlineData("CASCADIA_HOSTING_WINDOW_CLASS", true, false, false, false)] // Terminal's window isn't in the job: only time tells
    [InlineData("CASCADIA_HOSTING_WINDOW_CLASS", false, true, false, true)]
    [InlineData("ConsoleWindowClass", true, true, true, false)] // once per launch: never a tug of war
    [InlineData("Chrome_WidgetWin_1", true, true, false, false)] // a browser a CLI opens to sign in
    public void Only_a_console_of_a_program_hotline_started_keeps_the_panel(string cls, bool ours, bool recent, bool reclaimed, bool expected) =>
        Assert.Equal(expected, PopupBlurPolicy.IsOurConsole(cls, () => ours, recent, reclaimed));

    [Theory]
    [InlineData(true, 200, false)]   // right after opening: the take-back handles focus moves (WinUI's events)
    [InlineData(true, 1499, false)]
    [InlineData(true, 1500, true)]   // later: a move to another app's window is a click away even without a Deactivated
    [InlineData(true, 60000, true)]
    [InlineData(false, 60000, false)] // already closed
    public void A_foreground_change_seen_by_the_hook_counts_as_a_click_away_once_the_take_back_window_is_over(bool open, long sinceShownMs, bool hides)
    {
        var state = OpenPanel with { Open = open, SinceShownMs = sinceShownMs };
        Assert.Equal(hides ? BlurAction.Hide : BlurAction.Keep, FocusGoesTo(BlurSource.ForegroundHook, state));
    }
}
