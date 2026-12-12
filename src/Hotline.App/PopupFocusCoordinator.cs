using Hotline.App.Interop;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml;
using WindowActivatedEventArgs = Microsoft.UI.Xaml.WindowActivatedEventArgs;

namespace Hotline.App;

/// <summary>Handles activation, focus loss and foreground recovery for the panel.</summary>
internal sealed class PopupFocusCoordinator(
    PopupWindow window, WindowSettings settings, ForegroundWindowTracker foreground, FileLog log)
{
    private int _modal;
    private long _shownAtMs;
    private int _reclaimed;
    private int _shows;
    private long _consoleReclaimLaunch = long.MinValue;

    /// <summary>Between a show and a hide (AppWindow.IsVisible can lag behind a hide that is under way).</summary>
    public bool IsOpen { get; private set; }

    public nint PreviousForeground { get; set; }

    public void NoteShown()
    {
        _shownAtMs = Environment.TickCount64;
        _reclaimed = 0;
        _shows++;
        IsOpen = true;
    }

    public void NoteHidden() => IsOpen = false;

    /// <summary>While held, focus loss (dialogs, captures) does not hide the popup.</summary>
    public IDisposable Modal()
    {
        _modal++;
        var suppress = foreground.Suppress();
        return new ModalHold(this, suppress);
    }

    public void HideAndRestoreFocus(nint location)
    {
        // Closed while the panel (or the Copilot key's focus frame, 26H2) has focus: no window would have focus afterwards,
        // the rest of the key press would go nowhere (Windows' warning sound), and Windows would pick some window, maybe on
        // another monitor, which isn't the user moving. Hide without tracking that, then give focus back to where the panel
        // was opened from: the desktop or taskbar the user clicked, else the app it opened over. A close because the user
        // clicked elsewhere leaves focus there.
        var fg = Native.GetForegroundWindow();
        var fgClass = fg == 0 ? "" : Native.ClassNameOf(fg);
        var giveBack = ForegroundWindowPolicy.GivesFocusBackOnClose(fg == window.Hwnd, fgClass);
        using (foreground.Suppress()) window.AppWindow.Hide();
        if (giveBack)
        {
            var prev = foreground.RevalidateShowTarget(PreviousForeground);
            PreviousForeground = prev;
            var back = location != 0 && Native.IsWindow(location) ? location : prev;
            if (back != 0)
            {
                if (Native.ForceForeground(back)) log.Info($"focus back to {Native.ClassNameOf(back)}");
                else log.Info("could not give focus back to the previous window");
            }
        }
    }

    public void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated)
            ConsiderBlur(BlurSource.Deactivated);
        else
            foreground.NotePanelFocused();
    }

    private void WatchClickAway()
    {
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(PopupBlurPolicy.ClickAwayCheckMs);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            var fg = Native.GetForegroundWindow();
            bool Ours()
            {
                Native.GetWindowThreadProcessId(fg, out var pid);
                return pid == Environment.ProcessId || IsOurProcess?.Invoke(pid) == true || IsHotline(pid);
            }
            if (!PopupBlurPolicy.IsClickAway(window.AppWindow.IsVisible, window.Pinned, fg, window.Hwnd, fg == 0 ? "" : Native.ClassNameOf(fg), Ours)) return;
            log.Info($"clicked into {Describe(fg)} while pinned");
            window.ForgetSessionSpot();
        };
        timer.Start();
    }

    /// <summary>
    /// Takes the foreground back after Windows handed it away right after opening. SetForegroundWindow can report success
    /// while another window keeps the foreground; then a click into that window changes nothing Windows reports and the
    /// panel can't close. So check, and try once more a moment later.
    /// </summary>
    private void TakeFocusBack(bool retry)
    {
        if (!IsOpen || !window.ShownOnScreen) return; // closed meanwhile (the key pressed again): never give focus to a hidden panel
        Native.ForceForeground(window.Hwnd);
        var fg = Native.GetForegroundWindow();
        if (fg == window.Hwnd) return;
        if (!retry) { log.Error($"could not take focus back ({Describe(fg)} keeps it)"); return; }
        log.Info($"focus not back yet ({Describe(fg)} keeps it); trying again");
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => TakeFocusBack(retry: false);
        timer.Start();
    }

    /// <summary>
    /// True when a Copilot key press must not close the open panel early (set by the presenter): dictation is running
    /// (the key stops it), or the key's tap does something other than toggling the panel.
    /// </summary>
    public Func<bool>? KeepOnKeyPress { get; set; }

    /// <summary>Another Hotline process (the key's launcher instance) never counts as another app.</summary>
    private static bool IsHotline(uint pid) => ForegroundWindowTracker.IsHotlineExecutable(pid);

    /// <summary>A window for the log: class and process name.</summary>
    private static string Describe(nint hwnd, string? windowClass = null)
    {
        if (hwnd == 0) return "none";
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        string name;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); name = p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { name = "?"; }
        return $"{windowClass ?? Native.ClassNameOf(hwnd)} ({name})";
    }

    private Func<uint, bool>? _isOurProcess;
    /// <summary>Whether a process is one Hotline started (a CLI, or something it started); set by App.</summary>
    public Func<uint, bool>? IsOurProcess
    {
        get => _isOurProcess;
        set { _isOurProcess = value; foreground.IsOurProcess = value; }
    }

    /// <summary>
    /// Another program's window took the foreground. After a take-back right after opening, WinUI can stop sending
    /// Deactivated, so the panel would stay open over the app the user clicked; the hook sees every change.
    /// </summary>
    public void OnForegroundChanged(nint _) => ConsiderBlur(BlurSource.ForegroundHook);

    private void ConsiderBlur(BlurSource source)
    {
        if (!IsOpen) return;
        // The hook can arrive after focus moved again. Decide using the live foreground.
        var fg = Native.GetForegroundWindow();
        var windowClass = fg == 0 ? "" : Native.ClassNameOf(fg);
        var state = new PopupBlurState(IsOpen, window.AppWindow.IsVisible, settings.HideOnBlur, _modal, window.Pinned, window.HasSessionSpot,
            Environment.TickCount64 - _shownAtMs, _reclaimed, _shows);
        var action = PopupBlurPolicy.Consider(source, state, fg, window.Hwnd, windowClass,
            () => KeepOnKeyPress?.Invoke() == true, () => IsOurConsole(fg, windowClass));
        if (source == BlurSource.Deactivated)
            log.Info($"deactivated: focus went to {Describe(fg, windowClass)} (pinned={window.Pinned})");
        else if (source == BlurSource.ForegroundHook && action != BlurAction.Keep)
            log.Info($"focus went to {Describe(fg, windowClass)} (seen by the foreground hook)");

        switch (action)
        {
            case BlurAction.HideForKeyPress:
                log.Info("Copilot key pressed while the panel is open: closing now");
                window.HidePopup();
                break;
            case BlurAction.WatchClickAway:
                WatchClickAway();
                break;
            case BlurAction.ReclaimAfterShow:
                _reclaimed++;
                log.Info("lost focus right after opening; taking it back");
                window.DispatcherQueue.TryEnqueue(() => TakeFocusBack(retry: true));
                break;
            case BlurAction.Retry:
                // Mid-switch there may be no foreground window yet: look again in a moment.
                var timer = window.DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(PopupBlurPolicy.RetryMs);
                timer.IsRepeating = false;
                timer.Tick += (_, _) => ConsiderBlur(BlurSource.Retry);
                timer.Start();
                break;
            case BlurAction.Reclaim:
                _consoleReclaimLaunch = Hotline.Core.Processes.ProcessLaunches.Last; // once per launch: never a tug of war
                log.Info($"a window from a program Hotline started ({windowClass}) took focus; keeping the panel");
                if (!Native.ForceForeground(window.Hwnd)) log.Error("could not take focus back");
                break;
            case BlurAction.Hide:
                window.HidePopup();
                break;
        }
    }

    /// <summary>A console of a program Hotline started (see <see cref="PopupBlurPolicy.IsOurConsole"/>).</summary>
    private bool IsOurConsole(nint hwnd, string windowClass) =>
        PopupBlurPolicy.IsOurConsole(windowClass, () =>
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            return IsOurProcess?.Invoke(pid) == true;
        }, Hotline.Core.Processes.ProcessLaunches.Recent(TimeSpan.FromSeconds(2)), Hotline.Core.Processes.ProcessLaunches.Last == _consoleReclaimLaunch);

    private sealed class ModalHold(PopupFocusCoordinator coordinator, IDisposable suppress) : IDisposable
    {
        private IDisposable? _suppress = suppress;

        public void Dispose()
        {
            var hold = Interlocked.Exchange(ref _suppress, null);
            if (hold is null) return;
            hold.Dispose();
            coordinator._modal--;
        }
    }
}
