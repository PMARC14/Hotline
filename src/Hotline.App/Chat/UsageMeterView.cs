using System.Globalization;
using Hotline.Core.Chat;
using Hotline.Core.Plugins;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;
using Hotline.Core.Usage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Chat;

/// <summary>
/// The bar's "usage" item: a ring for the fullest limit of the chat's connection (amber from 80 %, red from 95 %, dimmed
/// while out of date), every limit in its tooltip; a click (or its shortcut) shows them in a notice with a Refresh link and
/// starts a check when the reading is missing or old (UsageMeter). Hidden for connections that report no limits.
/// </summary>
internal sealed class UsageMeterView(PopupWindow popup, ChatController chat, NoticeArea notices, PluginSession plugins,
    Func<UsageRing> ring, Func<bool> autoChecks, UiTasks tasks)
{
    private const string Tag = "usage-meter";
    private readonly ProgressRing _ring = new() { IsIndeterminate = false, Minimum = 0, Maximum = 100, Width = 16, Height = 16, MinWidth = 0, MinHeight = 0 };
    private UsageMeter? Meter => chat.UsageMeter;
    private CancellationTokenSource? _pluginRead;
    private string _text = "";

    public void Initialize()
    {
        popup.UsageButton.Content = _ring;
        popup.UsageButton.Click += (_, _) => Open();
        popup.ToolbarChanged += () => { Refresh(); RefreshPlugins(); };
        popup.Shown += () =>
        {
            Refresh();
            RefreshPlugins();
        };
        popup.Hiding += Close;
        popup.AppWindow.Changed += (window, change) =>
        {
            if (change.DidVisibilityChange && !window.IsVisible) Close();
        };
        // Close the old connection's notice immediately. Refresh the ring after the provider bar switches the chat.
        popup.ProviderBox.SelectionChanged += (_, _) =>
        {
            tasks.Guard("closing the usage notice", Close);
            popup.DispatcherQueue.TryEnqueue(() => tasks.Guard("refreshing the usage meter", Refresh));
        };
        if (Meter is { } meter)
            meter.Changed += id => popup.DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    if (!string.Equals(id, chat.BackendId, StringComparison.OrdinalIgnoreCase)) return;
                    Refresh();
                }
                catch (Exception) { /* never break the panel over the meter */ }
            });
        Refresh();
    }

    /// <summary>Reads the meter again (after a turn, another connection, a settings change, a finished check).</summary>
    public void Refresh()
    {
        var id = chat.BackendId;
        var backendShows = Meter?.Shows(id) == true;
        var shows = Meter?.Active == true && (backendShows || plugins.HasMeters);
        popup.UsageButton.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        popup.UsageButton.IsEnabled = shows;
        if (!shows)
        {
            Close();
            _text = Strings.Usage_NoLimits;
            ToolTipService.SetToolTip(popup.UsageButton, _text);
            AutomationProperties.SetName(popup.UsageButton, Strings.Bar_usage);
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var state = Meter!.Store.Get(id);
        var fullest = state?.Reading?.Ring(now, ring()); // chat.usageRing: the fullest window, or only the short or weekly one
        _ring.Value = fullest is { } f ? Math.Clamp(f * 100, 0, 100) : 0;
        if (Brush(fullest switch { >= 0.95 => "SystemFillColorCriticalBrush", >= 0.8 => "SystemFillColorCautionBrush", _ => "AccentFillColorDefaultBrush" }) is { } brush)
            _ring.Foreground = brush;
        _ring.Opacity = state?.OutOfDate == true ? 0.5 : 1;
        _text = backendShows ? Describe(state, now) : Strings.Usage_NoLimits;
        ToolTipService.SetToolTip(popup.UsageButton, popup.ShortcutTip("usage", _text));
        AutomationProperties.SetName(popup.UsageButton, Strings.Bar_usage + ": " + _text);
        if (notices.IsShowing(Tag)) ShowNotice();
    }

    public void RefreshPlugins() => tasks.Run("discover meter plugins", async () =>
    {
        if (!popup.IsOnScreen || Meter?.Active != true) return;
        await plugins.DiscoverAsync(CancellationToken.None);
        if (popup.IsOnScreen) Refresh();
    });

    private void Open()
    {
        if (Meter is not { Active: true } || !popup.IsOnScreen || !popup.UsageButton.IsEnabled) return;
        ShowNotice();
        Read(force: false);
        if (!autoChecks()) RefreshPlugins();
    }

    public void Close()
    {
        CancelPluginRead();
        notices.Remove(Tag);
    }

    private void CancelPluginRead()
    {
        _pluginRead?.Cancel();
        _pluginRead = null;
    }

    private void Read(bool force)
    {
        if (!popup.IsOnScreen || Meter is not { Active: true } meter) return;
        _ = meter.RefreshAsync(chat.BackendId, force, CancellationToken.None);
        if (_pluginRead is not null || (!force && !autoChecks())) return;
        var request = new CancellationTokenSource();
        _pluginRead = request;
        tasks.Run("plugin meters", async () =>
        {
            try
            {
                await plugins.RefreshMetersAsync(request.Token);
                if (!request.IsCancellationRequested && popup.IsOnScreen && notices.IsShowing(Tag)) Refresh();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                if (_pluginRead == request) _pluginRead = null;
                request.Dispose();
            }
        });
    }

    private void ShowNotice()
    {
        var id = chat.BackendId;
        var sections = PluginSections();
        notices.ShowTagged(Tag, Strings.Bar_usage, _text, InfoBarSeverity.Informational, closable: true,
            action: Meter?.Shows(id) == true || sections is not null ? (Strings.Usage_Refresh, () => Read(force: true)) : null,
            content: sections, dismissed: CancelPluginRead);
    }

    private ScrollViewer? PluginSections()
    {
        var sections = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 4) };
        var now = DateTimeOffset.UtcNow;
        foreach (var (plugin, answer) in plugins.Meters())
        {
            var name = plugin.Manifest!.Name;
            if (PluginSession.MeterNotice(name, answer) is { } failure)
            {
                sections.Children.Add(PluginLine(failure));
                continue;
            }
            var section = new StackPanel { Spacing = 3 };
            var title = PluginLine(name);
            title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            section.Children.Add(title);
            if (answer is null) section.Children.Add(PluginLine(Strings.Usage_NoReading));
            else if (answer.Meters.Count == 0) section.Children.Add(PluginLine(Strings.Plugin_NoMeters));
            else foreach (var reading in answer.Meters)
            {
                var line = reading.Fraction is { } fraction
                    ? L.F(Strings.Plugin_MeterFraction, reading.Label, fraction.ToString("P0", CultureInfo.CurrentCulture))
                    : reading.Label;
                if (reading.Detail.Length > 0) line += " · " + reading.Detail;
                if (reading.ResetsAt is { } reset) line += " · " + L.F(Strings.Usage_Resets, When(reset, now));
                var label = PluginLine(line);
                if (reading.Fraction is { } value)
                {
                    var row = new Grid { ColumnSpacing = 6 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var level = new ProgressRing
                    {
                        IsIndeterminate = false, Minimum = 0, Maximum = 1, Value = value,
                        Width = 14, Height = 14, MinWidth = 0, MinHeight = 0,
                    };
                    AutomationProperties.SetAccessibilityView(level, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                    Grid.SetColumn(label, 1);
                    row.Children.Add(level);
                    row.Children.Add(label);
                    section.Children.Add(row);
                }
                else section.Children.Add(label);
            }
            sections.Children.Add(section);
        }
        return sections.Children.Count == 0 ? null : new ScrollViewer
        {
            Content = sections, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    private static TextBlock PluginLine(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static Microsoft.UI.Xaml.Media.Brush? Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Microsoft.UI.Xaml.Media.Brush : null;

    /// <summary>One line per limit ("5 hours: 42 % used · resets 18:00"), the reading's time, and the last failure.</summary>
    private static string Describe(UsageState? state, DateTimeOffset now)
    {
        if (state?.Reading is not { } reading)
            return state?.LastError is { } error ? error : Strings.Usage_NoReading;
        var lines = reading.Windows.Select(w => w.At(now)).Select(w =>
        {
            var line = w.Fraction is { } f ? L.F(Strings.Usage_Line, w.Label, f.ToString("P0", CultureInfo.CurrentCulture)) : $"{w.Label}: {w.Detail}";
            var reset = w.ResetSince ? Strings.Usage_ResetSince : w.ResetsAt is { } at ? L.F(Strings.Usage_Resets, When(at, now)) : w.Fraction is null ? null : w.Detail;
            return reset is null ? line : line + " · " + reset;
        }).ToList();
        lines.Add(L.F(Strings.Usage_AsOf, When(reading.TakenAt, now)));
        if (state.LastError is { } failed) lines.Add(failed);
        return string.Join("\n", lines);
    }

    /// <summary>A local time: the time alone today, the weekday and time within a week, else the date.</summary>
    private static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        var today = now.ToLocalTime().Date;
        return local.Date == today ? local.ToString("t", CultureInfo.CurrentCulture)
            : Math.Abs((local.Date - today).TotalDays) < 7 ? local.ToString("ddd", CultureInfo.CurrentCulture) + " " + local.ToString("t", CultureInfo.CurrentCulture)
            : local.ToString("g", CultureInfo.CurrentCulture);
    }
}
