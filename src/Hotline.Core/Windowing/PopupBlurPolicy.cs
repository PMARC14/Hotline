namespace Hotline.Core.Windowing;

/// <summary>What a focus loss does to the open panel (see <see cref="PopupBlurPolicy.Consider"/>).</summary>
public enum BlurAction
{
    Keep,
    /// <summary>Close before the Copilot key's toggle arrives.</summary>
    HideForKeyPress,
    /// <summary>Check whether a pinned panel should forget its moved spot.</summary>
    WatchClickAway,
    /// <summary>Take back the focus Windows handed away right after showing.</summary>
    ReclaimAfterShow,
    /// <summary>No window has focus yet (mid-switch): look again after <see cref="PopupBlurPolicy.RetryMs"/>.</summary>
    Retry,
    /// <summary>A console of a program Hotline started took it: take focus back and keep the panel.</summary>
    Reclaim,
    Hide,
}

public enum BlurSource { Deactivated, ForegroundHook, Retry }

public readonly record struct PopupBlurState(bool Open, bool Visible, bool HideOnBlur, int Modal, bool Pinned,
    bool HasSessionSpot, long SinceShownMs, int Reclaimed, int Shows);

/// <summary>
/// The panel's focus-loss decisions. The App runs the timers and carries out the selected action.
/// </summary>
public static class PopupBlurPolicy
{
    /// <summary>The second look when no window had focus.</summary>
    public const int RetryMs = 150;
    /// <summary>A pinned panel decides this long after losing focus whether the user clicked into another app (the Copilot
    /// key itself takes focus briefly, and then closes the panel, which isn't clicking away).</summary>
    public const int ClickAwayCheckMs = 600;
    /// <summary>Focus lost this soon after opening is Windows handing it back (a cold start), not the user.</summary>
    public const int ReclaimWindowMs = 1500;

    /// <summary>Decide once for the window taking focus, handling the Copilot key before ordinary blur.</summary>
    public static BlurAction Consider(BlurSource source, PopupBlurState state, nint foreground, nint panel,
        string foregroundClass, Func<bool> keepOnKeyPress, Func<bool> ourConsole)
    {
        if (!state.Open || !state.Visible || state.Modal != 0 || foreground == panel) return BlurAction.Keep;

        // 26H2 sends the toggle after the focus frame. Closing early avoids Explorer's warning sound.
        if (ShellSurfaces.IsKeyFocusFrame(foregroundClass))
            return keepOnKeyPress() ? BlurAction.Keep : BlurAction.HideForKeyPress;

        if (source == BlurSource.Deactivated && state.Pinned && state.HasSessionSpot) return BlurAction.WatchClickAway;
        if (!state.HideOnBlur || state.Pinned) return BlurAction.Keep;

        // Early focus losses are handled by Deactivated, with up to three take-backs on the first show.
        if (state.SinceShownMs < ReclaimWindowMs)
        {
            if (source == BlurSource.ForegroundHook) return BlurAction.Keep;
            if (source == BlurSource.Deactivated && state.Reclaimed < (state.Shows <= 1 ? 3 : 1))
                return BlurAction.ReclaimAfterShow;
        }

        if (foreground == 0 && source != BlurSource.Retry) return BlurAction.Retry;
        if (foreground != 0 && ourConsole()) return BlurAction.Reclaim;
        return BlurAction.Hide;
    }

    /// <summary>After <see cref="ClickAwayCheckMs"/>: the window with focus is another app's (not the panel, the shell, or a
    /// process that is Hotline's or one it started, which <paramref name="ours"/> says).</summary>
    public static bool IsClickAway(bool visible, bool pinned, nint foreground, nint panel, string foregroundClass, Func<bool> ours) =>
        visible && pinned && foreground != 0 && foreground != panel && !ShellSurfaces.IsShell(foregroundClass) && !ours();

    /// <summary>
    /// Only console/terminal windows count (never a browser a CLI opens to sign in), at most once per program launch: a plain
    /// console must belong to a process Hotline started (<paramref name="processIsOurs"/>) or appear right after a launch; a
    /// Windows Terminal window (owned by WindowsTerminal.exe, so the job can't tell) must appear right after a launch.
    /// </summary>
    public static bool IsOurConsole(string windowClass, Func<bool> processIsOurs, bool launchedRecently, bool reclaimedThisLaunch)
    {
        if (reclaimedThisLaunch) return false;
        if (windowClass is "ConsoleWindowClass" or "PseudoConsoleWindow") return processIsOurs() || launchedRecently;
        return windowClass == "CASCADIA_HOSTING_WINDOW_CLASS" && launchedRecently;
    }
}
