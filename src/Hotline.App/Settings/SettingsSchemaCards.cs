using Hotline.App.Interop;
using Hotline.Core.Activation;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Settings;

internal sealed class SettingsSchemaCards(SettingsPageContext context)
{
    internal void AddTo(StackPanel pageHost, SettingsPage page, ToolbarShortcutCards? shortcuts = null)
    {
        foreach (var item in SettingsSchema.Items.Where(i => i.Page == page))
            pageHost.Children.Add(BuildItem(item, shortcuts));
    }

    private Border BuildItem(SettingItem item, ToolbarShortcutCards? shortcuts)
    {
        // Schema text is resource keys (SettingsSchema); look them up now, in the interface language.
        var header = L.Get(item.Header);
        var description = item.Description is null ? null : L.Get(item.Description);
        if (item.RequiresRestart) description = description is null ? Strings.Settings_AppliesAfterRestart : $"{description} {Strings.Settings_AppliesAfterRestart}";
        var s = context.Settings.Current;
        switch (item)
        {
            case ToggleItem t:
            {
                var toggle = new ToggleSwitch { IsOn = t.Get(s), OnContent = "", OffContent = "", MinWidth = 0 };
                toggle.Toggled += (_, _) =>
                {
                    context.Settings.Update(x => t.Set(x, toggle.IsOn));
                    if (t.RefreshPage) context.QueueRefresh();
                };
                return context.Card(header, description, toggle);
            }
            case NumberItem n:
            {
                var box = new NumberBox
                {
                    Minimum = n.Min, Maximum = n.Max, SmallChange = n.Step, LargeChange = n.Step * 10, Value = n.Get(s), Width = 150,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
                };
                box.ValueChanged += (_, e) =>
                {
                    if (double.IsNaN(e.NewValue)) return;
                    try
                    {
                        context.Settings.Update(x => n.Set(x, e.NewValue));
                        // Saving normalises (1% becomes the 20% minimum, a width of 100 becomes 320): show what was kept, not what was typed.
                        var kept = n.Get(context.Settings.Current);
                        if (!double.IsNaN(kept) && kept != box.Value) box.Value = kept;
                    }
                    catch (Exception ex) { context.Fail("saving a setting failed", ex); }
                };
                var label = n.Unit is null ? (UIElement)box : new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { box, new TextBlock { Text = L.Get(n.Unit), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 } },
                };
                return context.Card(header, description, label);
            }
            case ChoiceItem c:
            {
                var combo = new ComboBox { MinWidth = 200 };
                foreach (var o in c.Options) combo.Items.Add(new ComboBoxItem { Content = L.Get(o.Label), Tag = o.Value });
                combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == c.Get(s));
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is not ComboBoxItem { Tag: string v } || v == c.Get(context.Settings.Current)) return;
                    context.Settings.Update(x => c.Set(x, v));
                    if (c.RefreshPage) context.QueueRefresh();
                };
                return context.Card(header, description, combo);
            }
            case HotkeyItem hk:
                return context.Card(header, description, HotkeyBinder(hk));
            case ShortcutItem sc when shortcuts is not null:
                return shortcuts.ShortcutCard(sc, header, description);
            case ResetShortcutsItem when shortcuts is not null:
                return shortcuts.ResetCard(header, description);
            case TextItem tx:
            {
                var box = new TextBox { Text = tx.Get(s) ?? "", PlaceholderText = tx.Placeholder is null ? "" : L.Get(tx.Placeholder), Width = 240 };
                box.LostFocus += (_, _) =>
                {
                    if (tx.Validate is { } valid && !string.IsNullOrWhiteSpace(box.Text) && !valid(box.Text.Trim()))
                    {
                        box.Header = tx.Invalid is null ? Strings.Settings_InvalidValue : L.Get(tx.Invalid);
                        return;
                    }
                    box.Header = null;
                    if ((tx.Get(context.Settings.Current) ?? "") != box.Text.Trim()) context.Settings.Update(x => tx.Set(x, box.Text));
                };
                return context.Card(header, description, box);
            }
            default:
                return context.Card(header, description, null);
        }
    }

    /// <summary>
    /// A key binder: click, then press the shortcut (Esc cancels, Backspace clears). It saves the same text settings.json
    /// holds, and refuses a combination another app already holds.
    /// </summary>
    private Button HotkeyBinder(HotkeyItem item) => ShortcutBinder.Create(() => item.Get(context.Settings.Current),
        value => context.Settings.Update(x => item.Set(x, value)), value =>
            string.Equals(value, item.Get(context.Settings.Current), StringComparison.OrdinalIgnoreCase)
            || !Hotkey.TryParse(value, out var hotkey)
            || HotkeyRegistration.IsFree(context.WindowHandle, hotkey));
}
