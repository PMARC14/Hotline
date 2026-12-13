using System.Globalization;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Chat;

/// <summary>
/// The bar's "context" item: a small ring that fills as the chat uses the model's context window (amber from 80 %,
/// red from 95 %), with the numbers in its tooltip; a click (or its shortcut) says the same in a notice. Exact when the
/// backend counted the last turn, "about" otherwise (ContextMeter).
/// </summary>
internal sealed class ContextMeterView(PopupWindow popup, ChatController chat, HotlineSettings settings, NoticeArea notices,
    LocalServers localServers, UiTasks tasks)
{
    private readonly ProgressRing _ring = new() { IsIndeterminate = false, Minimum = 0, Maximum = 100, Width = 16, Height = 16, MinWidth = 0, MinHeight = 0 };
    private string _text = "";
    private Task<int?>? _pending;

    public void Initialize()
    {
        popup.ContextButton.Content = _ring;
        popup.ContextButton.Click += (_, _) => notices.ShowTagged("context-meter", null, _text, InfoBarSeverity.Informational, closable: true);
        popup.ProviderBox.SelectionChanged += (_, _) => Refresh();
        popup.ModelBox.SelectionChanged += (_, _) => Refresh();
        popup.Shown += Refresh;
        Refresh();
    }

    /// <summary>Reads the meter again (after a turn, a new or reopened chat, another connection or model, a settings change).</summary>
    public void Refresh()
    {
        var profile = settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, chat.BackendId, StringComparison.OrdinalIgnoreCase));
        int? detected = null;
        if (popup.IsShown && profile is { Type: BackendType.Local, ContextWindow: null })
        {
            var lookup = localServers.ContextWindowAsync(profile);
            if (lookup.IsCompletedSuccessfully) detected = lookup.Result;
            else if (_pending != lookup)
            {
                _pending = lookup;
                tasks.Run("read local model context", async () =>
                {
                    if (await lookup is not null && _pending == lookup) Refresh();
                });
            }
        }
        var reading = ContextMeter.Read(chat.Messages, chat.LastUsage, chat.BackendId,
            ContextMeter.WindowFor(profile?.Model, profile?.ContextWindow, detected), profile?.Model, chat.CurrentCapabilities);
        _ring.Value = reading.Fraction is { } f ? Math.Clamp(f * 100, 0, 100) : 0;
        if (Brush(reading.LevelOf switch
            {
                ContextMeter.Level.Full => "SystemFillColorCriticalBrush",
                ContextMeter.Level.High => "SystemFillColorCautionBrush",
                _ => "AccentFillColorDefaultBrush",
            }) is { } brush) _ring.Foreground = brush;
        _text = Describe(reading);
        ToolTipService.SetToolTip(popup.ContextButton, popup.ShortcutTip("context", _text));
        AutomationProperties.SetName(popup.ContextButton, _text);
    }

    private static Microsoft.UI.Xaml.Media.Brush? Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Microsoft.UI.Xaml.Media.Brush : null;

    private static string Describe(ContextMeter.Reading r)
    {
        var tokens = r.Tokens.ToString("N0", CultureInfo.CurrentCulture);
        var used = r.Window is { } window
            ? L.F(r.Estimated ? Strings.Context_AboutOf : Strings.Context_Of, tokens, window.ToString("N0", CultureInfo.CurrentCulture),
                (r.Fraction ?? 0).ToString("P0", CultureInfo.CurrentCulture))
            : L.F(r.Estimated ? Strings.Context_AboutTokens : Strings.Context_Tokens, tokens);
        return r.LevelOf == ContextMeter.Level.Ok ? used : used + " " + Strings.Context_NearlyFull;
    }
}
