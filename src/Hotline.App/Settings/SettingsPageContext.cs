using Hotline.Core.Backends;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Settings;

/// <summary>Common services and presentation for the pages in one settings window.</summary>
internal sealed class SettingsPageContext(
    SettingsService settings, ISecretStore secrets, string settingsFile, FileLog log,
    FrameworkElement root, StackPanel pageHost, Func<nint> getWindowHandle,
    Action<string> showPage, Action refreshPage, Func<bool> isClosed, Func<string, bool> isCurrentPage)
{
    private bool _dialogOpen;

    internal SettingsService Settings { get; } = settings;
    internal ISecretStore Secrets { get; } = secrets;
    internal string SettingsFile { get; } = settingsFile;
    internal string DataDirectory => Path.GetDirectoryName(SettingsFile)!;
    internal string ToolbarPath => Path.Combine(DataDirectory, "toolbar.json");
    internal FileLog Log { get; } = log;
    internal Style CardStyle => (Style)root.Resources["CardStyle"];
    internal XamlRoot XamlRoot => root.XamlRoot;
    internal nint WindowHandle => getWindowHandle();
    internal bool IsClosed => isClosed();

    internal bool IsCurrentPage(string tag) => isCurrentPage(tag);
    internal void ShowPage(string tag) => showPage(tag);
    internal void RefreshPage() => refreshPage();
    internal void QueueRefresh() => root.DispatcherQueue.TryEnqueue(() => refreshPage());

    internal Border Card(string header, string? description, UIElement? control) =>
        CardWithStatus(header, description is null ? null : new TextBlock { Text = description }, control);

    /// <summary>A setting card whose description can change later (e.g. a status line).</summary>
    internal Border CardWithStatus(string header, TextBlock? descriptionBlock, UIElement? control)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = header, TextWrapping = TextWrapping.Wrap });
        if (descriptionBlock is not null)
        {
            (descriptionBlock.FontSize, descriptionBlock.Opacity, descriptionBlock.TextWrapping) = (12, 0.7, TextWrapping.Wrap);
            text.Children.Add(descriptionBlock);
        }
        grid.Children.Add(text);
        if (control is FrameworkElement fe)
        {
            if (string.IsNullOrEmpty(AutomationProperties.GetName(fe))) AutomationProperties.SetName(fe, header);
            Grid.SetColumn(fe, 1);
            fe.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(fe);
        }
        return new Border { Child = grid, Style = CardStyle };
    }

    /// <summary>
    /// The one confirmation style: a title, what will happen (text is wrapped), the action's own name on the primary button and
    /// Cancel as the default, so Enter never confirms by accident. True when confirmed.
    /// </summary>
    internal async Task<bool> ConfirmAsync(string title, object? content, string action) =>
        await ShowDialogAsync(new ContentDialog
        {
            Title = title, Content = content is string text ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } : content,
            PrimaryButtonText = action, CloseButtonText = Strings.Common_Cancel, DefaultButton = ContentDialogButton.Close,
        }) == ContentDialogResult.Primary;

    /// <summary>
    /// The one page notice style: under the page title, 8 px above what follows, closable unless it describes the page's own
    /// state (a broken file, an override that stays). Returns it (a caller may add an action button).
    /// </summary>
    /// <param name="announce">Read to a screen reader (the outcome of a button press; the bar may be scrolled out of view).</param>
    internal InfoBar Banner(string message, InfoBarSeverity severity, bool closable = true, string? title = null, bool announce = false)
    {
        var bar = new InfoBar
        {
            IsOpen = true, IsClosable = closable, Severity = severity, Title = title, Message = message, Margin = new Thickness(0, 0, 0, 8),
        };
        if (announce)
        {
            void Loaded(object sender, RoutedEventArgs e)
            {
                bar.Loaded -= Loaded;
                try
                {
                    (Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(bar)
                        ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(bar))?.RaiseNotificationEvent(
                        Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
                        severity is InfoBarSeverity.Error or InfoBarSeverity.Warning
                            ? Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantAll
                            : Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.All,
                        message, "hotline-settings");
                }
                catch (Exception ex) { Log.Error("announcing a banner failed", ex); }
            }
            bar.Loaded += Loaded;
        }
        pageHost.Children.Insert(Math.Min(1, pageHost.Children.Count), bar); // after the title ShowPage adds first
        return bar;
    }

    /// <summary>Only one ContentDialog may be open; a second request is ignored (treated as Cancel).</summary>
    internal async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen) return ContentDialogResult.None;
        _dialogOpen = true;
        dialog.XamlRoot ??= XamlRoot; // WinUI throws on ShowAsync without one
        try { return await dialog.ShowAsync(); }
        finally { _dialogOpen = false; }
    }

    /// <summary>
    /// A failure inside a click or value handler (they run as async void, where an exception would take the app down): logged, and
    /// shown as a notice at the top of the page. The message is the exception's own text.
    /// </summary>
    internal void Fail(string what, Exception ex)
    {
        Log.Error(what, ex);
        if (IsClosed) return;
        Banner(L.F(Strings.Settings_ActionFailed, ex.Message), InfoBarSeverity.Error);
    }
}
