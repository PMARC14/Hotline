using System.Text.Json;
using Hotline.Core.Diagnostics;
using Hotline.Core.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Chat;

/// <summary>
/// The info bars above the message box: passing notices (at most three, gone after 10 s), bars that stay until removed
/// (by tag, e.g. "Listening…"), and tool-approval questions, which are never pushed out.
/// </summary>
internal sealed class NoticeArea(PopupWindow popup, FileLog log)
{
    private const string ApprovalTag = "approval";

    private StackPanel Panel => popup.NoticesPanel;

    public void Show(string message, InfoBarSeverity severity)
    {
        var bar = new InfoBar { IsOpen = true, IsClosable = true, Severity = severity, Message = message };
        bar.Closed += (_, _) => Panel.Children.Remove(bar);
        Panel.Children.Add(bar);
        Announce(bar);
        // Keep at most 3 passing notices; tagged bars (approvals, listening) are never pushed out.
        while (Panel.Children.OfType<InfoBar>().Count(b => b.Tag is null) > 3
               && Panel.Children.OfType<InfoBar>().FirstOrDefault(b => b.Tag is null) is { } oldest)
            Panel.Children.Remove(oldest);
        var timer = popup.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(10);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Panel.Children.Remove(bar);
        timer.Start();
    }

    /// <summary>A bar that stays until <see cref="Remove"/> with the same tag (replaces an earlier one with that tag).</summary>
    public void ShowTagged(string tag, string? title, string message, InfoBarSeverity severity, bool closable = false,
        (string Text, Action Click)? action = null, (string Text, Action Click)? second = null, UIElement? content = null,
        Action? dismissed = null)
    {
        Remove(tag);
        var bar = new InfoBar { Tag = tag, IsOpen = true, IsClosable = closable, Severity = severity, Title = title ?? "", Message = message, Content = content };
        Button Make((string Text, Action Click) a)
        {
            var button = new Button { Content = a.Text };
            button.Click += (_, _) => { a.Click(); if (second is not null) Panel.Children.Remove(bar); }; // a choice between links: done once one is picked
            return button;
        }
        if (action is { } first && second is { } other) // two buttons: a row under the message (ActionButton holds one)
            bar.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 12), Children = { Make(first), Make(other) } };
        else if (action is { } only) bar.ActionButton = Make(only);
        bar.Closed += (_, _) =>
        {
            if (Panel.Children.Remove(bar)) dismissed?.Invoke();
        };
        Panel.Children.Add(bar);
        Announce(bar);
    }

    /// <summary>A tagged bar with its own controls under the message, placed first (it's what the panel waits for).</summary>
    public void ShowTagged(string tag, string? title, string message, InfoBarSeverity severity, UIElement content)
    {
        Remove(tag);
        var bar = new InfoBar { Tag = tag, IsOpen = true, IsClosable = true, Severity = severity, Title = title ?? "", Message = message, Content = content };
        bar.Closed += (_, _) => Panel.Children.Remove(bar);
        Panel.Children.Insert(0, bar);
        Announce(bar);
    }

    /// <summary>
    /// Tells a screen reader about a new bar once it is on screen (an InfoBar added later isn't read by itself): warnings and
    /// errors go first; every one is read (two bars can arrive together). Nothing while the panel is hidden or off screen.
    /// </summary>
    private void Announce(InfoBar bar)
    {
        void Loaded(object sender, RoutedEventArgs e)
        {
            bar.Loaded -= Loaded;
            try
            {
                if (!popup.IsOnScreen) return;
                var text = string.Join(". ", new[] { bar.Title, bar.Message }.Where(t => !string.IsNullOrWhiteSpace(t)));
                if (text.Length == 0) return;
                var urgent = bar.Severity is InfoBarSeverity.Error or InfoBarSeverity.Warning;
                (FrameworkElementAutomationPeer.FromElement(bar) ?? FrameworkElementAutomationPeer.CreatePeerForElement(bar))?.RaiseNotificationEvent(
                    AutomationNotificationKind.Other,
                    urgent ? AutomationNotificationProcessing.ImportantAll : AutomationNotificationProcessing.All,
                    text, "hotline-notice");
            }
            catch (Exception ex) { log.Error("announcing a notice failed", ex); } // never break a notice over it
        }
        bar.Loaded += Loaded;
    }

    /// <summary>Whether a bar with this tag is showing.</summary>
    public bool IsShowing(string tag) => Panel.Children.OfType<InfoBar>().Any(b => tag.Equals(b.Tag));

    public void Remove(string tag)
    {
        foreach (var old in Panel.Children.OfType<InfoBar>().Where(b => tag.Equals(b.Tag)).ToList()) Panel.Children.Remove(old);
    }

    /// <summary>Tags of bars that New chat leaves in place (the first-run connection chooser).</summary>
    public HashSet<string> Sticky { get; } = [];

    public void Clear()
    {
        foreach (var bar in Panel.Children.Where(c => c is not InfoBar { Tag: string t } || !Sticky.Contains(t)).ToList()) Panel.Children.Remove(bar);
    }

    /// <summary>
    /// Asks whether a tool may run: a bar with Allow once / Always / Deny. No answer within five minutes (or the answer
    /// being stopped) counts as Deny. Brings the panel up if it was hidden. Callable from any thread.
    /// </summary>
    public Task<ToolDecision> AskToolApprovalAsync(ToolCallRequest request, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<ToolDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Anything that goes wrong (shutting down, UI failure, cancellation) means Deny — never an endless wait.
        var registration = ct.Register(() => tcs.TrySetResult(ToolDecision.Deny));
        _ = tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        if (!popup.DispatcherQueue.TryEnqueue(() =>
        {
            try { ShowApproval(request, tcs); }
            catch (Exception ex)
            {
                log.Error("showing the tool approval failed", ex);
                tcs.TrySetResult(ToolDecision.Deny);
            }
        }))
            tcs.TrySetResult(ToolDecision.Deny);
        return tcs.Task;
    }

    /// <summary>The approval bar: the full arguments (pretty-printed, scrollable, selectable) — nothing is hidden.</summary>
    private void ShowApproval(ToolCallRequest request, TaskCompletionSource<ToolDecision> tcs)
    {
        var args = request.Arguments.ValueKind == JsonValueKind.Undefined ? "{}"
            : JsonSerializer.Serialize(request.Arguments, new JsonSerializerOptions { WriteIndented = true });
        var description = request.Tool.Description.Trim();
        if (description.Length > 200) description = description[..200] + "…";
        var details = new StackPanel { Spacing = 4 };
        if (description.Length > 0) details.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        details.Children.Add(new ScrollViewer
        {
            MaxHeight = 160, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = args, IsTextSelectionEnabled = true, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") },
        });
        var bar = new InfoBar
        {
            IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Tag = ApprovalTag,
            Title = L.F(Strings.Tool_AllowTitle, request.Tool.Server, request.Tool.Tool),
        };
        var timer = popup.DispatcherQueue.CreateTimer();
        void Answer(ToolDecision d)
        {
            timer.Stop();
            Panel.Children.Remove(bar);
            if (tcs.TrySetResult(d)) log.Info($"tool {request.Tool.Server}/{request.Tool.Tool}: {d}");
        }
        Button B(string text, ToolDecision d, bool accent = false)
        {
            var b = new Button { Content = text };
            if (accent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style s) b.Style = s;
            b.Click += (_, _) => Answer(d);
            return b;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 8) };
        buttons.Children.Add(B(Strings.Tool_AllowOnce, ToolDecision.AllowOnce, accent: true));
        if (request.AllowAlways) buttons.Children.Add(B(Strings.Tool_AllowAlways, ToolDecision.AllowAlways));
        buttons.Children.Add(B(Strings.Tool_Deny, ToolDecision.Deny));
        details.Children.Add(buttons);
        bar.Content = details;
        Panel.Children.Add(bar);
        Announce(bar); // read once it loads, after the panel below is up
        if (!popup.IsShown) popup.ShowPopup(readSelection: false);
        timer.Interval = TimeSpan.FromMinutes(5);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Answer(ToolDecision.Deny);
        timer.Start();
        // Cancelled or timed out elsewhere: take the bar down.
        _ = tcs.Task.ContinueWith(_ => popup.DispatcherQueue.TryEnqueue(() => { timer.Stop(); Panel.Children.Remove(bar); }), TaskScheduler.Default);
    }
}
