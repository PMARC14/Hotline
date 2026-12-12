using Hotline.App.Interop;
using Hotline.Core.Diagnostics;
using Hotline.Core.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Hotline.App;

/// <summary>Tracks whether the panel is on screen and verifies that it drew after opening.</summary>
internal sealed class PopupVisibilityMonitor(
    PopupWindow window, PanelGeometry geometry, ForegroundWindowTracker foreground, PopupFocusCoordinator focus, FileLog log)
{
    private int _showCheck;

    public bool IsShown => window.AppWindow.IsVisible;

    /// <summary>Shown where someone can see it (not parked off screen for a self-test).</summary>
    public bool IsOnScreen => window.AppWindow.IsVisible && !geometry.Offscreen;

    public void PrepareToShow()
    {
        if (geometry.Offscreen)
        {
            // A self-test that never finished (it once hung in its OCR step) must not keep the panel parked off-screen:
            // every later open "showed" it at -32000 and nothing appeared.
            log.Error("opening while the off-screen self-test still held the panel; ending it");
            geometry.EndOffscreen();
        }
        // Windows can leave the panel minimized (see OnAppWindowChanged): restore it before it is placed.
        if (Native.IsIconic(window.Hwnd) && window.AppWindow.Presenter is OverlappedPresenter minimized) minimized.Restore();
    }

    /// <summary>
    /// After a Modern Standby wake the panel can toggle "open" without appearing. Half a second after each open: if Windows
    /// says it's hidden or cloaked, or no frame was drawn, log what was seen and show it once more.
    /// </summary>
    public void CheckShown()
    {
        var check = ++_showCheck;
        var drawn = false;
        void OnFrame(object? s, object e) { drawn = true; CompositionTarget.Rendering -= OnFrame; }
        CompositionTarget.Rendering += OnFrame;
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            CompositionTarget.Rendering -= OnFrame;
            if (check != _showCheck || !window.AppWindow.IsVisible || geometry.Offscreen) return; // closed or reopened since
            var visible = Native.IsWindowVisible(window.Hwnd);
            var cloaked = Native.DwmGetWindowAttributeInt(window.Hwnd, Native.DWMWA_CLOAKED, out var c, sizeof(int)) == 0 && c != 0;
            var p = window.AppWindow.Position;
            var state = $"visible={visible} cloaked={cloaked} drawn={drawn} at {p.X},{p.Y} {window.AppWindow.Size.Width}x{window.AppWindow.Size.Height}";
            if (cloaked) log.Info($"panel open but cloaked ({state})"); // e.g. another virtual desktop: leave it
            // The content must fit the client area (the window frame counts, or the bottom and the move grip are cut off).
            var needPx = geometry.NeededClientPx;
            if (!geometry.IsHandSized && !geometry.IsAnimating && window.AppWindow.ClientSize.Height > 0 && window.AppWindow.ClientSize.Height + 1 < needPx)
                log.Error($"panel content cut off: client {window.AppWindow.ClientSize.Height} px < content {needPx} px");
            if (visible && drawn) return;
            log.Error($"panel opened but isn't on screen ({state}); showing it again");
            var modal = focus.Modal(); // the brief hide isn't the user clicking away
            window.AppWindow.Hide();
            window.AppWindow.Show(activateWindow: true);
            Native.ForceForeground(window.Hwnd);
            window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, modal.Dispose);
        };
        timer.Start();
    }

    /// <summary>On screen for the user: visible, not minimized, not parked off-screen by the self-test.</summary>
    public bool ShownOnScreen => window.AppWindow.IsVisible && !Native.IsIconic(window.Hwnd) && !geometry.Offscreen;

    /// <summary>
    /// Explorer minimizes and restores the app that owns the Copilot key around key presses; minimizing a hidden window
    /// shows it minimized, and Hotline then took it for open (the next press "closed" it and nothing appeared). A minimized
    /// panel is a closed one: hide it (an open one closes the normal way).
    /// </summary>
    public void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!Native.IsIconic(window.Hwnd) || !window.AppWindow.IsVisible) return;
        log.Info($"Windows minimized the panel ({(focus.IsOpen ? "open" : "closed")}); hiding it");
        if (focus.IsOpen) window.HidePopup();
        else using (foreground.Suppress()) window.AppWindow.Hide();
    }

    /// <summary>Self-test only: shows the panel far outside every monitor, without activation or focus, so the
    /// conversation is really drawn (composition) without the user seeing anything.</summary>
    public CancellationToken ShowOffscreen()
    {
        var run = geometry.ParkOffscreen(); // no on-screen rect is current until the next placement
        try
        {
            // A realistic panel size for the primary monitor's scale (a fixed pixel size can be narrower than the button row).
            // Windows gives a window at (-32000, -32000) the scale of the monitor nearest it (not always the primary one).
            window.AppWindow.Move(new PointInt32(-32000, -32000));
            var size = (int)Math.Round(720 * OffscreenScale);
            window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, size, size));
            window.AppWindow.Show(activateWindow: false);
            return run;
        }
        catch
        {
            if (!run.IsCancellationRequested) EndOffscreen();
            throw;
        }
    }

    /// <summary>The scale of the monitor the off-screen window belongs to (its own DPI).</summary>
    private double OffscreenScale => Native.GetDpiForWindow(window.Hwnd) is var dpi and > 0 ? dpi / 96.0 : 1.0;

    /// <summary>Self-test only: the off-screen panel at another width (DIPs at the primary monitor's scale).</summary>
    public void ResizeOffscreen(int widthDip)
    {
        if (!geometry.Offscreen) return;
        var scale = OffscreenScale;
        window.AppWindow.Resize(new SizeInt32((int)Math.Round(widthDip * scale), (int)Math.Round(720 * scale)));
    }

    public void EndOffscreen()
    {
        if (!geometry.Offscreen) return; // a real open already ended it: never hide the panel the user is looking at
        try { window.AppWindow.Hide(); }
        finally { geometry.EndOffscreen(); }
    }
}
