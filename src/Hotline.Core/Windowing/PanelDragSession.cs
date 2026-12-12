using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Windowing;

/// <summary>Tracks user drags, hand-set sizes and the spot the panel keeps for this session.</summary>
internal sealed class PanelDragSession(IPanelWindow window, IMonitors monitors, WindowSettings settings, FileLog log)
{
    /// <summary>The spot the panel was moved/resized to this session; reused only while pinned (never saved).</summary>
    public sealed record SessionSpot(RectI Bar, RectI Work, double Scale, int? FixedPx, bool FixedWidth);

    private bool _forgetOnHide;

    public SessionSpot? Spot { get; private set; }
    public bool IsDragging { get; private set; }
    /// <summary>A resize fixes the panel's height for this opening (content no longer resizes it).</summary>
    public int? FixedHeight { get; set; }
    /// <summary>A width set by hand takes precedence over the chat width for this opening.</summary>
    public bool FixedWidth { get; private set; }

    public void Begin() => IsDragging = true;

    public (RectI Rect, MonitorInfo Monitor)? End(bool offscreen)
    {
        IsDragging = false;
        if (offscreen) return null;
        var rect = window.Rect;
        return monitors.AtRect(rect, nearest: true) is { } m ? (rect, m) : null;
    }

    public RectI ClampDrop(RectI rect, MonitorInfo monitor, double oldScale, bool resized, bool widthChanged)
    {
        if (FixedHeight is { } kept && !resized && Math.Abs(monitor.Scale - oldScale) > 0.001)
            FixedHeight = (int)Math.Round(kept * monitor.Scale / oldScale);
        rect = PanelPlacement.Clamp(rect, monitor.Work);
        if (resized) FixedHeight = rect.Height;
        if (widthChanged) FixedWidth = true;
        return rect;
    }

    public RectI DropBar(RectI rect, int openingWidth, double scale, bool widthGrown, bool widthChanged)
    {
        var height = (int)Math.Round(settings.MinHeight * scale);
        // A move or height drag of a panel widened for a chat keeps the bar's own width (centred), so it shrinks back to it later.
        var (x, width) = !widthChanged && widthGrown && openingWidth < rect.Width
            ? (rect.X + (rect.Width - openingWidth) / 2, openingWidth) : (rect.X, rect.Width);
        return new RectI(x, rect.Y, width, height);
    }

    public void RecordDrop(RectI bar, RectI work, double scale)
    {
        Remember(bar, work, scale);
        _forgetOnHide = false; // moved again: this is the spot now
    }

    public void RecoverSpot(RectI bar, RectI work, double scale)
    {
        if (Spot is not null) Remember(bar, work, scale);
    }

    private void Remember(RectI bar, RectI work, double scale) => Spot = new SessionSpot(bar, work, scale, FixedHeight, FixedWidth);

    public void RestoreSize(SessionSpot spot, double scale)
    {
        FixedHeight = spot.FixedPx is { } f ? (int)Math.Round(f * scale / spot.Scale) : null;
        FixedWidth = spot.FixedWidth;
    }

    public void ClearFixedSize()
    {
        FixedHeight = null;
        FixedWidth = false;
    }

    public void BackToDefault()
    {
        Spot = null;
        ClearFixedSize();
    }

    public void Hidden(bool pinned)
    {
        if (!pinned || _forgetOnHide) Spot = null;
        _forgetOnHide = false;
    }

    public void ForgetSpot()
    {
        if (Spot is null) return;
        // Open: it stays where it is until it closes (a settings change while open must not move it); then forgotten.
        if (window.IsVisible) _forgetOnHide = true; else Spot = null;
        log.Info("pinned spot forgotten: the next open uses the default");
    }
}
