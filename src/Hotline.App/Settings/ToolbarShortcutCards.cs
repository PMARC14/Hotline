using Hotline.Core.Settings;
using Hotline.Core.State;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class ToolbarShortcutCards(SettingsPageContext context, StateStore? state)
{
    /// <summary>toolbar.json as this page build read it: once per page, not once per shortcut row (cleared by context.ShowPage).</summary>
    private ToolbarSession? _pageToolbar;

    internal Border ShortcutCard(Hotline.Core.Settings.ShortcutItem row, string header, string? description)
    {
        var page = _pageToolbar ??= new ToolbarSession(context.ToolbarPath, state: state);
        if (page.Error is { } problem) return context.Card(header, problem, null);
        var id = row.Id;
        var box = new TextBox { Text = page.Model.ShortcutText(id), PlaceholderText = row.Default, Width = 240 };
        bool Accept(string value)
        {
            var valid = row.Validate(value) && row.ValidateFor(page.Model, value);
            box.Header = valid ? null : L.Get(row.Invalid!);
            return valid;
        }
        void Save(string? value)
        {
            // Reset (null) is checked too: the default may be taken by another command meanwhile.
            if (!Accept(value ?? Hotline.Core.Windowing.PanelShortcuts.Defaults.GetValueOrDefault(id, ""))) return;
            try
            {
                if (!Saved(page.SetShortcut(id, value), "saving toolbar shortcut failed")) return;
                box.Text = page.Model.ShortcutText(id);
                context.QueueRefresh();
            }
            catch (Exception ex) { context.Fail("saving toolbar shortcut failed", ex); }
        }
        box.LostFocus += (_, _) => { var value = box.Text.Trim(); if (value != page.Model.ShortcutText(id)) Save(value); };
        var capture = ShortcutBinder.Create(() => page.Model.ShortcutText(id), value => Save(value ?? ""), Accept, panel: true, stop: id == "stop");
        var reset = new Button { Content = Strings.Shortcuts_Reset };
        reset.Click += (_, _) => Save(null);
        return context.Card(header, description, new StackPanel { Spacing = 6, Children = { box, capture, reset } });
    }

    /// <summary>Chat and history › Reset all shortcuts: asks, then puts every panel command's shortcut back to its default
    /// in one save (the bar layout and custom buttons stay). Off while toolbar.json can't be used (the cards above say why).</summary>
    internal Border ResetCard(string header, string? description)
    {
        var page = _pageToolbar ??= new ToolbarSession(context.ToolbarPath, state: state);
        var button = new Button { Content = Strings.Shortcuts_Reset, IsEnabled = page.Error is null };
        button.Click += async (_, _) =>
        {
            if (!await context.ConfirmAsync(Strings.Shortcuts_ResetAllTitle, Strings.Shortcuts_ResetAllConfirm, Strings.Shortcuts_Reset)) return;
            try
            {
                if (Saved(page.ResetShortcuts(), "resetting toolbar shortcuts failed")) context.RefreshPage();
            }
            catch (Exception ex) { context.Fail("resetting toolbar shortcuts failed", ex); }
        };
        return context.Card(header, description, button);
    }

    /// <summary>True when a shortcut save went through (or changed nothing). When toolbar.json changed on disk since the page
    /// read it, nothing was saved: the page is shown as the file is now, with a note. Any other failure is reported.</summary>
    private bool Saved(ToolbarSaveResult result, string what)
    {
        if (result.Status == ToolbarSaveStatus.ChangedOnDisk)
        {
            context.RefreshPage();
            context.Banner(Strings.Bar_ChangedOnDisk, InfoBarSeverity.Warning);
            return false;
        }
        if (result.Error is { } error)
        {
            context.Fail(what, new IOException(error));
            return false;
        }
        return true;
    }
}
