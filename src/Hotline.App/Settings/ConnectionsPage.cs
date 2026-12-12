using Hotline.Core.Backends;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Settings;

internal sealed class ConnectionsPage(SettingsPageContext context, ConnectionCommands commands, ConnectionForm form)
{
    private string? _selectedConnection;

    /// <summary>The connection the Connections page shows next (one just added from the panel).</summary>
    internal void SelectConnection(string? id) => _selectedConnection = id;

    internal void Build(StackPanel pageHost)
    {
        var chat = context.Settings.Current.Chat;
        _selectedConnection = ConnectionSelection.Resolve(chat, _selectedConnection);
        var any = _selectedConnection is not null; // every connection can be removed; then there's nothing to act on

        var add = new DropDownButton { Content = Strings.Conn_Add };
        var addMenu = new MenuFlyout();
        foreach (var type in ConnectionTypes.All)
        {
            var item = new MenuFlyoutItem { Text = type.DisplayName };
            item.Click += (_, _) => commands.Add(type.Type, SelectConnection);
            addMenu.Items.Add(item);
        }
        foreach (var server in LocalServers.Presets)
        {
            var item = new MenuFlyoutItem { Text = server.Name };
            item.Click += (_, _) => commands.Add(server, SelectConnection);
            addMenu.Items.Add(item);
        }
        add.Flyout = addMenu;
        var duplicate = new Button { Content = Strings.Conn_Duplicate, IsEnabled = any };
        duplicate.Click += (_, _) => commands.Duplicate(_selectedConnection!, SelectConnection);
        var remove = new Button { Content = Strings.Common_Remove, IsEnabled = any };
        remove.Click += async (_, _) => await commands.RemoveAsync(chat, _selectedConnection, SelectConnection);
        var makeDefault = new Button { Content = Strings.Conn_UseByDefault, IsEnabled = any && !string.Equals(_selectedConnection, chat.DefaultBackend, StringComparison.OrdinalIgnoreCase) };
        makeDefault.Click += (_, _) => commands.SetDefault(_selectedConnection!);
        Action? updateOrderNames = null;
        Button MoveButton(string glyph, string tip, int delta)
        {
            var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, IsEnabled = any };
            ToolTipService.SetToolTip(b, tip);
            void UpdateName() => AutomationProperties.SetName(b, L.F(delta < 0 ? Strings.Conn_MoveNamedUp : Strings.Conn_MoveNamedDown,
                chat.Connections.FirstOrDefault(p => string.Equals(p.Id, _selectedConnection, StringComparison.OrdinalIgnoreCase))?.Name ?? ""));
            UpdateName();
            updateOrderNames += UpdateName;
            b.Click += (_, _) => commands.Move(_selectedConnection!, delta);
            return b;
        }
        pageHost.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { add, duplicate, remove, makeDefault, MoveButton("\uE74A", Strings.Conn_MoveUp, -1), MoveButton("\uE74B", Strings.Conn_MoveDown, +1) },
        });

        if (!any)
            pageHost.Children.Add(new TextBlock { Text = Strings.Conn_None, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 8, 0, 0) });
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, Margin = new Thickness(0, 8, 0, 8) };
        foreach (var p in chat.Connections)
        {
            var info = ConnectionTypes.Of(p.Type);
            var subtitle = string.Equals(p.Id, chat.DefaultBackend, StringComparison.OrdinalIgnoreCase) ? L.F(Strings.Conn_DefaultSuffix, info.DisplayName) : info.DisplayName;
            list.Items.Add(new ListViewItem
            {
                Tag = p.Id,
                Content = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = p.Name }, new TextBlock { Text = subtitle, FontSize = 12, Opacity = 0.7 } } },
            });
        }
        list.SelectedItem = list.Items.OfType<ListViewItem>().FirstOrDefault(i => string.Equals((string)i.Tag, _selectedConnection, StringComparison.OrdinalIgnoreCase));
        var editorHost = new StackPanel { Spacing = 8 };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not ListViewItem { Tag: string id }) return;
            _selectedConnection = id;
            updateOrderNames?.Invoke();
            makeDefault.IsEnabled = !string.Equals(id, chat.DefaultBackend, StringComparison.OrdinalIgnoreCase);
            // A connection removed by an external reload while this page was open: show no editor (never the previous one).
            if (chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase)) is { } picked) form.Build(editorHost, picked);
            else { editorHost.Children.Clear(); makeDefault.IsEnabled = false; }
        };
        pageHost.Children.Add(list);
        pageHost.Children.Add(editorHost);
        if (chat.Connections.FirstOrDefault(b => string.Equals(b.Id, _selectedConnection, StringComparison.OrdinalIgnoreCase)) is { } selected) form.Build(editorHost, selected);
    }
}
