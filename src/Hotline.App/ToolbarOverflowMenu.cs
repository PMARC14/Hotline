using Hotline.Core.Diagnostics;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Row = Hotline.App.ToolbarRenderer.Row;

namespace Hotline.App;

/// <summary>Builds the toolbar's more menus and opens flyouts at the visible button.</summary>
internal sealed class ToolbarOverflowMenu(
    PopupWindow popup,
    Action<CustomButton> runCustom,
    FileLog log,
    IReadOnlyDictionary<string, ButtonBase> builtIn,
    IReadOnlyDictionary<string, (Button Button, CustomButton Definition)> customButtons,
    IReadOnlyList<Row> rows,
    Button moreItem)
{
    private readonly Dictionary<FlyoutBase, FlyoutHold> _flyoutHolds = [];

    public void Attach(Action<DependencyObject, string, string> shortcutHelp)
    {
        foreach (var row in rows)
            row.More.Flyout = OverflowMenu(() => row, shortcutHelp);
        moreItem.Flyout = OverflowMenu(() => rows.FirstOrDefault(r => r.Plan.HasMore), shortcutHelp);
    }

    /// <summary>The row's menu button: its placed more item, else its automatic "⋯".</summary>
    public Button MenuButton(Row row) => row.Plan.HasMore ? moreItem : row.More;

    /// <summary>Where a menu that belongs to a bar button opens: the button, or the row's menu button while it is in that menu (dropped
    /// from the row, or listed in the more menu).</summary>
    public FrameworkElement Anchor(FrameworkElement button)
    {
        foreach (var row in rows)
            if (row.Dropped.Concat(row.UserMenu).Any(id => ReferenceEquals(builtIn.GetValueOrDefault(id), button))) return MenuButton(row);
        return button.Parent is not null && button.ActualWidth > 0 ? button : popup.Input;
    }

    /// <summary>The menu of a row's menu button: the user's more-menu entries, a separator, then what the row dropped. Empty (the placed more
    /// item with nothing in it): one disabled "Nothing here" entry.</summary>
    private MenuFlyout OverflowMenu(Func<Row?> rowOf, Action<DependencyObject, string, string> shortcutHelp)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.TopEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (rowOf() is not { } row) return;
            foreach (var id in row.UserMenu) menu.Items.Add(Item(id, row, shortcutHelp));
            if (row.UserMenu.Count > 0 && row.Dropped.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var id in row.Dropped) menu.Items.Add(Item(id, row, shortcutHelp));
            if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = Strings.Bar_NothingHere, IsEnabled = false });
        };
        _ = HoldFor(menu);
        return menu;
    }

    /// <summary>A menu entry doing what the button does (through the button's own handlers).</summary>
    private MenuFlyoutItemBase Item(string id, Row row, Action<DependencyObject, string, string> shortcutHelp)
    {
        if (customButtons.TryGetValue(id, out var custom))
        {
            var item = new MenuFlyoutItem { Text = custom.Definition.Label, Icon = new FontIcon { Glyph = ToolbarRenderer.Glyph(custom.Definition.Icon) } };
            shortcutHelp(item, id, custom.Definition.Label);
            if (CustomButtonPicture.Read(custom.Definition, log.Info) is { } picture)
            {
                var image = new ImageIcon();
                item.Icon = image;
                CustomButtonPicture.Load(picture, 16, bitmap => image.Source = bitmap,
                    () => item.Icon = new FontIcon { Glyph = ToolbarRenderer.Glyph(custom.Definition.Icon) });
            }
            item.Click += (_, _) => runCustom(custom.Definition);
            return item;
        }
        var button = builtIn[id];
        var text = L.Get("Bar_" + id);
        var icon = new FontIcon { Glyph = button.Content as string ?? button.Tag as string ?? "" }; // Tag: a button that shows more than a glyph
        if (button is ToggleButton toggle)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, Icon = icon, IsChecked = toggle.IsChecked == true };
            shortcutHelp(item, id, text);
            item.Click += (_, _) => toggle.IsChecked = toggle.IsChecked != true; // its Checked/Unchecked handlers do the rest
            return item;
        }
        var entry = new MenuFlyoutItem { Text = text, Icon = icon, IsEnabled = button.IsEnabled }; // e.g. usage for a connection without limits
        shortcutHelp(entry, id, text);
        if (!button.IsEnabled && ToolTipService.GetToolTip(button) is string reason) // why it is disabled, e.g. usage without limits
        {
            ToolTipService.SetToolTip(entry, reason);
            AutomationProperties.SetHelpText(entry, reason);
        }
        // After this menu has closed, so a menu the button opens isn't closed with it.
        entry.Click += (_, _) => popup.DispatcherQueue.TryEnqueue(() =>
        {
            // An exception escaping a DispatcherQueue callback ends the process.
            try { Invoke((Button)button, MenuButton(row)); }
            catch (Exception ex) { log.Error($"bar item {id} from the overflow menu failed", ex); }
        });
        return entry;
    }

    public void Invoke(Button button, FrameworkElement anchor)
    {
        if (button.Flyout is { } flyout)
        {
            // Its own menu (the prompt list), opened at the row's menu button: the button itself isn't on screen.
            HoldFor(flyout).ShowAt(anchor);
            return;
        }
        new ButtonAutomationPeer(button).Invoke(); // raises its Click: the same handlers as the button
    }

    private FlyoutHold HoldFor(FlyoutBase flyout)
    {
        if (!_flyoutHolds.TryGetValue(flyout, out var hold)) _flyoutHolds[flyout] = hold = new FlyoutHold(popup, flyout);
        return hold;
    }
}
