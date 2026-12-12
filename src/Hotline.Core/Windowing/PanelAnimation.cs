namespace Hotline.Core.Windowing;

/// <summary>Moves the window to its target rect, sliding the height on composition frames when requested.</summary>
internal sealed class PanelAnimation(IPanelWindow window)
{
    private bool _animating;
    private double _animatedHeight;

    public RectI TargetRect { get; set; }
    public RectI? CurrentRect { get; set; }

    /// <summary>A height slide is running (the content may be taller than the window for a moment).</summary>
    public bool IsAnimating => _animating;

    public void ResizeTo(RectI target, bool force, bool animate, bool growUp)
    {
        TargetRect = target;
        // During a chat the panel slides to its new height; anything else (no message yet, a new chat, placing) moves at once.
        // The bar's edge stays put: the bottom when growing up, the top when growing down.
        if (animate && window.IsVisible && CurrentRect is { } current
            && current.Width == TargetRect.Width
            && (growUp ? current.Y + current.Height == TargetRect.Y + TargetRect.Height : current.Y == TargetRect.Y))
        {
            if (current == TargetRect || _animating) return; // already there, or the running slide retargets next frame
            _animating = true;
            _animatedHeight = current.Height;
            window.StartFrames();
            return;
        }
        Stop();
        if (force || CurrentRect != TargetRect) MoveTo(TargetRect); // force: placing it anew (the window may have been moved)
    }

    public void Stop()
    {
        if (!_animating) return;
        _animating = false;
        window.StopFrames();
    }

    /// <summary>
    /// One display frame of a slide: exponential ease toward the target height (time constant ~70 ms, frame-rate
    /// independent), bottom edge fixed. Runs on the compositor's frame clock so steps line up with screen refreshes.
    /// </summary>
    /// <param name="seconds">Since the slide started or the last frame.</param>
    public void OnFrame(double seconds, bool growUp)
    {
        if (!_animating) return;
        var dt = Math.Clamp(seconds, 0.001, 0.1);
        if (!window.IsVisible) { Stop(); return; }
        var target = TargetRect.Height;
        _animatedHeight += (target - _animatedHeight) * (1 - Math.Exp(-dt / 0.07));
        if (Math.Abs(target - _animatedHeight) < 0.75)
        {
            Stop();
            MoveTo(TargetRect);
            return;
        }
        var height = (int)Math.Round(_animatedHeight);
        if (CurrentRect is { } current && current.Height == height) return; // sub-pixel step: nothing to move yet
        MoveTo(growUp ? TargetRect with { Y = TargetRect.Y + TargetRect.Height - height, Height = height } : TargetRect with { Height = height });
    }

    public void MoveTo(RectI r)
    {
        CurrentRect = r;
        window.MoveAndResize(r);
    }
}
