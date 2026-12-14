using Hotline.Core.Diagnostics;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Hotline.App;

/// <summary>Resolves toolbar shortcuts, labels the controls and dispatches shortcut presses.</summary>
internal sealed class ToolbarCommands(
    FileLog log,
    IReadOnlyDictionary<string, ButtonBase> builtIn,
    IReadOnlyDictionary<string, (Button Button, CustomButton Definition)> customButtons,
    IReadOnlyDictionary<string, ComboBox> pickers,
    IReadOnlyList<ToolbarRenderer.Row> rows,
    ToolbarOverflowMenu overflow)
{
    private IReadOnlyList<Hotline.Core.Diagnostics.ConfigWarning> _shortcutWarnings = [];
    private IReadOnlyDictionary<string, string> _shortcuts = PanelShortcuts.Defaults;
    public IReadOnlyDictionary<string, string> Shortcuts => _shortcuts;

    public string ShortcutTip(string id, string text) => _shortcuts.TryGetValue(id, out var combo) && combo.Length > 0
        ? text + "\n" + L.F(Strings.Shortcuts_Tooltip, combo) : text;

    public void SetShortcuts(ToolbarModel model)
    {
        var resolved = model.ResolveShortcuts();
        var warnings = resolved.Warnings.Except(model.Warnings).ToList();
        if (!warnings.SequenceEqual(_shortcutWarnings))
        {
            _shortcutWarnings = warnings;
            foreach (var warning in warnings) log.Info("toolbar.json: " + warning.LogText); // code and English
        }
        var shortcuts = model.EffectiveShortcuts();
        foreach (var b in resolved.Buttons)
            if (b.Shortcut is { } combo) shortcuts[b.Id] = combo;
        _shortcuts = shortcuts;
        foreach (var (id, button) in builtIn)
            ShortcutHelp(button, id, AutomationProperties.GetName(button));
        foreach (var (id, picker) in pickers)
        {
            var text = AutomationProperties.GetName(picker);
            if (id != "effort" && picker.SelectedItem is string name && name.Trim().Length > 0) text += ": " + name.Trim();
            ShortcutHelp(picker, id, text);
        }
        foreach (var row in rows)
            ShortcutHelp(row.More, "more", Strings.Transcript_More);
        foreach (var (id, custom) in customButtons)
            ShortcutHelp(custom.Button, id, custom.Definition.Label);
    }

    public void ShortcutHelp(DependencyObject element, string id, string text)
    {
        ToolTipService.SetToolTip(element, ShortcutTip(id, text));
        AutomationProperties.SetAcceleratorKey(element, _shortcuts.GetValueOrDefault(id, ""));
    }

    /// <summary>Uses the same Click/toggle/flyout path as the bar and overflow. Pickers cycle through their items.</summary>
    public void InvokeShortcut(string id, IReadOnlyDictionary<string, double> pickerWidths)
    {
        if (customButtons.TryGetValue(id, out var custom))
        {
            if (custom.Button.IsEnabled) overflow.Invoke(custom.Button, overflow.Anchor(custom.Button));
            return;
        }
        if (pickers.TryGetValue(id, out var picker))
        {
            // Only a picker on the bar with room to show (the last fit gave it a width): cycling a hidden one would change and save
            // the model or default connection without the user seeing it.
            if (pickerWidths.GetValueOrDefault(id) <= 0) return;
            if (picker.IsEnabled && picker.Items.Count > 0)
                picker.SelectedIndex = (picker.SelectedIndex + 1) % picker.Items.Count;
            return;
        }
        if (id == "more")
        {
            var row = rows.FirstOrDefault(r => r.Plan.HasMore) ?? rows.FirstOrDefault(r => r.Dropped.Count > 0);
            if (row is not null)
            {
                var more = overflow.MenuButton(row);
                overflow.Invoke(more, more);
            }
            return;
        }
        if (!builtIn.TryGetValue(id, out var button) || !button.IsEnabled) return;
        if (button is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
        else overflow.Invoke((Button)button, overflow.Anchor(button));
    }
}
