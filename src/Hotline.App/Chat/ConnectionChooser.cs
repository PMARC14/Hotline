using Hotline.Core.Backends;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Chat;

/// <summary>
/// First run (chat.defaultBackend empty): instead of starting a CLI nobody chose, the panel opens on a card listing the
/// connections that can work on this PC (installed CLIs and responding loopback model servers) plus API keys, and a link
/// to the Copilot key setting. No chat is sent until a connection is picked. The card comes back on each open (and on a send)
/// until then; choosing in the toolbar or in Settings works too.
/// </summary>
internal sealed class ConnectionChooser(PopupWindow popup, NoticeArea notices, SettingsService settings, Action<string> select,
    Action<string> openConnectionSettings, LocalServers localServers, ISecretStore secrets, FileLog log)
{
    private const string Tag = "choose-connection";
    private CancellationTokenSource? _discovery;

    public static bool Chosen(HotlineSettings s) => !string.IsNullOrEmpty(s.Chat.DefaultBackend);

    public void Initialize()
    {
        notices.Sticky.Add(Tag);
        popup.Shown += () => { if (!Chosen(settings.Current)) Show(); };
        popup.Hidden += () => _discovery?.Cancel();
        if (popup.IsShown && !Chosen(settings.Current)) Show(); // already open when this was set up
        settings.Changed += () => popup.DispatcherQueue.TryEnqueue(() =>
        {
            if (!Chosen(settings.Current)) return;
            _discovery?.Cancel();
            notices.Remove(Tag);
        });
    }

    /// <summary>Shows or refreshes the card. Both local server discovery and the installed CLI lookup run off the UI thread.</summary>
    public void Show() => _ = ShowAsync();

    private async Task ShowAsync()
    {
        _discovery?.Cancel();
        using var discovery = new CancellationTokenSource();
        _discovery = discovery;
        var addresses = settings.Current.Chat.LocalServers.ToArray();
        var servers = Task.Run(() => localServers.DiscoverAsync(addresses, log.Info, discovery.Token));
        List<BackendType> installed;
        IReadOnlyList<LocalServer> local;
        try
        {
            try { installed = await Task.Run(Installed); }
            catch (Exception ex) { log.Error("looking for installed CLIs failed", ex); installed = []; }
            local = await servers;
        }
        finally
        {
            if (ReferenceEquals(_discovery, discovery)) _discovery = null;
        }
        if (discovery.IsCancellationRequested || Chosen(settings.Current)) return;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var missing = new List<string>();
        foreach (var (type, isInstalled) in ConnectionChoices.Plan(installed))
        {
            var name = ConnectionTypes.Of(type).DisplayName;
            var button = new Button { Content = L.F(Strings.Choose_Use, name), IsEnabled = isInstalled };
            if (!isInstalled) missing.Add(name);
            button.Click += (_, _) => Pick(type);
            AddButton(button);
        }
        foreach (var server in local)
        {
            var button = new Button { Content = L.F(Strings.Choose_Use, server.Name) };
            button.Click += (_, _) => Pick(BackendType.Local, server);
            AddButton(button);
        }

        void AddButton(Button button)
        {
            if (button.IsEnabled && buttons.Children.All(b => b is Button { IsEnabled: false }) &&
                Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style s)
                button.Style = s;
            buttons.Children.Add(button);
        }
        // An API key: pick the service, and Settings opens on that new connection for its key.
        var apiMenu = new MenuFlyout();
        var hold = new FlyoutHold(popup, apiMenu); // the panel keeps its size and stays open while the menu is up
        foreach (var type in ConnectionChoices.ApiKeys)
        {
            var item = new MenuFlyoutItem { Text = ConnectionTypes.Of(type).DisplayName };
            item.Click += (_, _) => { apiMenu.Hide(); hold.Release(); if (Pick(type) is { } id) openConnectionSettings(id); };
            apiMenu.Items.Add(item);
        }
        var apiButton = new DropDownButton { Content = Strings.Choose_ApiKey, Flyout = apiMenu };
        apiButton.Unloaded += (_, _) => { apiMenu.Hide(); hold.Release(); }; // the card went away with the menu up
        buttons.Children.Add(apiButton);
        var copilotKey = new HyperlinkButton { Content = Strings.Choose_CopilotKey, Padding = new Thickness(0, 2, 0, 2) };
        copilotKey.Click += (_, _) => _ = CopilotKeySettings.OpenAsync(log);
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(new ScrollViewer
        {
            Content = buttons, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled,
        });
        var found = installed.Count > 0 || local.Count > 0;
        if (missing.Count > 0 && found) // Choose_NoneFound already covers this when nothing was found
            panel.Children.Add(new TextBlock { Text = L.F(Strings.Choose_NotInstalled, string.Join(", ", missing)), TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        panel.Children.Add(copilotKey);
        notices.ShowTagged(Tag, Strings.Choose_Title, found ? Strings.Choose_Body : Strings.Choose_NoneFound,
            InfoBarSeverity.Informational, panel);
    }

    private static List<BackendType> Installed() => ConnectionChoices.DetectInstalled(File.Exists,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("LOCALAPPDATA"),
        Environment.GetEnvironmentVariable("PATH"),
        System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64");

    private string? Pick(BackendType type, LocalServer? server = null)
    {
        var chat = settings.Current.Chat;
        var id = server is null ? chat.Connections.FirstOrDefault(b => b.Type == type)?.Id : ConnectionEditor.FindLocal(chat, server)?.Id;
        try
        {
            if (id is null)
                settings.Update(s => id = (server is null ? ConnectionEditor.Add(s.Chat, type, secrets) : ConnectionEditor.Add(s.Chat, server, secrets)).Id);
        }
        catch (IOException ex)
        {
            log.Error("adding the first connection failed", ex);
            notices.Show(L.F(Strings.Settings_ActionFailed, ex.Message), InfoBarSeverity.Error);
            return null;
        }
        log.Info($"first connection chosen: {type}");
        notices.Remove(Tag);
        select(id!);
        return id!;
    }
}

/// <summary>Windows Settings › Personalization › Text input › Customize Copilot key on keyboard (where Hotline is picked).</summary>
internal static class CopilotKeySettings
{
    public static async Task OpenAsync(FileLog log)
    {
        try
        {
            // Windows builds without this page open Settings on its home page (LaunchUriAsync still reports success).
            await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:personalization-textinput-copilot-hardwarekey"));
        }
        catch (Exception ex) { log.Error("could not open the Copilot key setting", ex); }
    }
}
