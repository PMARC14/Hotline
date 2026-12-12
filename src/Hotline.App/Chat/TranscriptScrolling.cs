using Hotline.Core.Chat;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Hotline.App.Chat;

/// <summary>Follows the latest text until the reader scrolls away.</summary>
internal sealed class TranscriptScrolling(PopupWindow popup)
{
    private readonly ScrollFollow _follow = new();
    private bool _widthsQueued;

    public void Initialize(Action refitEmbeddedWidths)
    {
        popup.MessagesPanel.SizeChanged += (_, _) => { if (_follow.Following) ScrollToBottomNow(); };
        // The viewport changes size (width re-fits embedded boxes; height keeps the newest text in view).
        // After the size event, never inside it.
        popup.MessagesScroll.SizeChanged += (_, _) => QueueEmbeddedWidths(refitEmbeddedWidths);
        popup.MessagesScroll.ViewChanged += OnViewChanged;
        WatchReaderScrolling(popup.MessagesScroll);
        popup.JumpToLatestButton.Click += (_, _) => { _follow.Follow(); UpdateJumpButton(); ScrollToBottomNow(); };
    }

    /// <summary>
    /// Follow the conversation while the user is at the bottom; stop following once they scroll up to read (resumes
    /// when they scroll back down or send a message). Scrolling happens after layout, so the target is the new bottom.
    /// </summary>
    public void ScrollToEnd(bool force)
    {
        if (force) _follow.Follow();
        if (_follow.Following) ScrollToBottomNow();
    }

    private void UpdateJumpButton() =>
        popup.JumpToLatestButton.Visibility = !_follow.Following && popup.MessagesScroll.ScrollableHeight > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void QueueEmbeddedWidths(Action refitEmbeddedWidths)
    {
        if (_widthsQueued) return;
        _widthsQueued = popup.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _widthsQueued = false;
            refitEmbeddedWidths();
            if (_follow.Following) ScrollToBottomNow(animate: false);
        });
    }

    private void ScrollToBottomNow() => ScrollToBottomNow(animate: true);

    private void ScrollToBottomNow(bool animate)
    {
        var sv = popup.MessagesScroll;
        sv.ChangeView(null, sv.ScrollableHeight, null, disableAnimation: !animate); // animated while streaming: no jolts
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (e.IsIntermediate) return;
        var sv = popup.MessagesScroll;
        if (_follow.Settled(AtBottom(sv))) ScrollToBottomNow(); // the answer grew while scrolling: catch up
        UpdateJumpButton();
    }

    /// <summary>
    /// True when the press landed on <paramref name="owner"/>'s own scrollbar (track, thumb or arrows) — not on its
    /// content, and not on a code block's sideways scrollbar inside it.
    /// </summary>
    private static bool OnScrollBar(DependencyObject? element, ScrollViewer owner)
    {
        var onBar = false;
        for (var e = element; e is not null; e = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(e))
        {
            if (e is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar) onBar = true;
            if (e is ScrollViewer viewer) return onBar && viewer == owner; // the first scroll viewer up owns that bar
        }
        return false;
    }

    private static bool AtBottom(ScrollViewer sv) => sv.ScrollableHeight - sv.VerticalOffset < 24;

    /// <summary>
    /// The reader's own scrolling (wheel up, the scrollbar, touch, Up/Page Up/Home) is the only thing that stops
    /// following. Handled events too: the ScrollViewer marks wheel and key input handled itself.
    /// </summary>
    private void WatchReaderScrolling(ScrollViewer sv)
    {
        sv.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            var wheel = e.GetCurrentPoint(sv).Properties;
            if (!wheel.IsHorizontalMouseWheel && wheel.MouseWheelDelta > 0 && sv.VerticalOffset > 0) _follow.UserInput();
        }), handledEventsToo: true);
        sv.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (OnScrollBar(e.OriginalSource as DependencyObject, sv)) _follow.UserInput(); // not a click on a Copy button near the edge
        }), handledEventsToo: true);
        sv.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
        {
            if (_follow.Settled(AtBottom(sv))) ScrollToBottomNow(); // let go without moving: follow again at the bottom
            UpdateJumpButton();
        }), handledEventsToo: true);
        sv.DirectManipulationStarted += (_, _) => _follow.UserInput(); // touch / touchpad panning
        sv.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.PageUp or Windows.System.VirtualKey.Home && sv.VerticalOffset > 0)
                _follow.UserInput();
        }), handledEventsToo: true);
    }
}
