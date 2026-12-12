using System.Globalization;
using Hotline.Core.Chat;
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
internal sealed class UsageMeterView(PopupWindow popup, ChatController chat, NoticeArea notices, Func<UsageRing> ring)
{
    private const string Tag = "usage-meter";
    private readonly ProgressRing _ring = new() { IsIndeterminate = false, Minimum = 0, Maximum = 100, Width = 16, Height = 16, MinWidth = 0, MinHeight = 0 };
    private UsageMeter? Meter => chat.UsageMeter;
    private string _text = "";

    public void Initialize()
    {
        popup.UsageButton.Content = _ring;
        popup.UsageButton.Click += (_, _) => Open();
        popup.ToolbarChanged += () => { if (Meter?.Active != true) notices.Remove(Tag); Refresh(); }; // placed or taken off the bar
        // After the provider bar has switched the chat (its handler runs after this one): the open notice was the old
        // connection's, so it goes; the ring follows.
        popup.ProviderBox.SelectionChanged += (_, _) => popup.DispatcherQueue.TryEnqueue(() =>
        {
            try { notices.Remove(Tag); Refresh(); }
            catch (Exception) { /* never break the panel over the meter */ }
        });
        if (Meter is { } meter)
            meter.Changed += id => popup.DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    if (!string.Equals(id, chat.BackendId, StringComparison.OrdinalIgnoreCase)) return;
                    Refresh();
                    if (notices.IsShowing(Tag)) ShowNotice(); // the open notice follows the check
                }
                catch (Exception) { /* never break the panel over the meter */ }
            });
        Refresh();
    }

    /// <summary>Reads the meter again (after a turn, another connection, a settings change, a finished check).</summary>
    public void Refresh()
    {
        var id = chat.BackendId;
        var shows = Meter is { Active: true } meter && meter.Shows(id); // off the bar: nothing to show, and its shortcut does nothing
        popup.UsageButton.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        popup.UsageButton.IsEnabled = shows;
        if (!shows)
        {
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
        _text = Describe(state, now);
        ToolTipService.SetToolTip(popup.UsageButton, popup.ShortcutTip("usage", _text));
        AutomationProperties.SetName(popup.UsageButton, Strings.Bar_usage + ": " + _text);
    }

    private void Open()
    {
        if (Meter is not { Active: true } meter) return;
        var id = chat.BackendId;
        ShowNotice();
        _ = meter.RefreshAsync(id, force: false, CancellationToken.None); // Changed updates the notice when it is done
    }

    private void ShowNotice()
    {
        var id = chat.BackendId;
        notices.ShowTagged(Tag, Strings.Bar_usage, _text, InfoBarSeverity.Informational, closable: true,
            action: Meter is { } meter && meter.Shows(id) ? (Strings.Usage_Refresh, () => _ = meter.RefreshAsync(chat.BackendId, force: true, CancellationToken.None)) : null);
    }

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
            : Math.Abs((local.Date - today).TotalDays) < 7 ? local.ToString("ddd t", CultureInfo.CurrentCulture)
            : local.ToString("g", CultureInfo.CurrentCulture);
    }
}
