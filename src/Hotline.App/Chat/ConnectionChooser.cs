using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Chat;

/// <summary>
/// First run (chat.defaultBackend empty): instead of starting a CLI nobody chose, the panel opens on a card listing the
/// connections that can work on this PC (installed Claude Code / Antigravity / Codex) plus API keys, and a link to the Copilot
/// key setting. Nothing is sent and no CLI runs until one is picked. The card comes back on each open (and on a send)
/// until then; choosing in the toolbar or in Settings works too.
/// </summary>
internal sealed class ConnectionChooser(PopupWindow popup, NoticeArea notices, SettingsService settings, Action<string> select,
    Action<string> openConnectionSettings, FileLog log)
{
    private const string Tag = "choose-connection";

    public static bool Chosen(HotlineSettings s) => !string.IsNullOrEmpty(s.Chat.DefaultBackend);

    public void Initialize()
    {
        notices.Sticky.Add(Tag);
        popup.Shown += () => { if (!Chosen(settings.Current)) Show(); };
        if (popup.IsShown && !Chosen(settings.Current)) Show(); // already open when this was set up
        settings.Changed += () => popup.DispatcherQueue.TryEnqueue(() => { if (Chosen(settings.Current)) notices.Remove(Tag); });
    }

    /// <summary>Shows (or refreshes) the card. The installed-CLI lookup (file checks over PATH) runs off the UI thread.</summary>
    public void Show() => _ = ShowAsync();

    private async Task ShowAsync()
    {
        List<BackendType> installed;
        try { installed = await Task.Run(Installed); }
        catch (Exception ex) { log.Error("looking for installed CLIs failed", ex); installed = []; }
        if (Chosen(settings.Current)) return; // picked meanwhile
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var missing = new List<string>();
        foreach (var (type, isInstalled) in ConnectionChoices.Plan(installed))
        {
            var name = ConnectionTypes.Of(type).DisplayName;
            var button = new Button { Content = L.F(Strings.Choose_Use, name), IsEnabled = isInstalled };
            if (!isInstalled) missing.Add(name);
            else if (buttons.Children.All(b => b is Button { IsEnabled: false }) && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style s)
                button.Style = s; // the first one that can be picked
            button.Click += (_, _) => Pick(type);
            buttons.Children.Add(button);
        }
        // An API key: pick the service, and Settings opens on that new connection for its key.
        var apiMenu = new MenuFlyout();
        var hold = new FlyoutHold(popup, apiMenu); // the panel keeps its size and stays open while the menu is up
        foreach (var type in ConnectionChoices.ApiKeys)
        {
            var item = new MenuFlyoutItem { Text = ConnectionTypes.Of(type).DisplayName };
            item.Click += (_, _) => { apiMenu.Hide(); hold.Release(); openConnectionSettings(Pick(type)); };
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
        if (missing.Count > 0 && installed.Count > 0) // with none installed, Choose_NoneFound already says so
            panel.Children.Add(new TextBlock { Text = L.F(Strings.Choose_NotInstalled, string.Join(", ", missing)), TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        panel.Children.Add(copilotKey);
        notices.ShowTagged(Tag, Strings.Choose_Title, installed.Count > 0 ? Strings.Choose_Body : Strings.Choose_NoneFound,
            InfoBarSeverity.Informational, panel);
    }

    private static List<BackendType> Installed()
    {
        var found = new List<BackendType>();
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            if (ClaudeLocator.Find(null, File.Exists, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path) is not null)
                found.Add(BackendType.ClaudeCode);
            if (AgyLocator.Find(null, File.Exists, Environment.GetEnvironmentVariable("LOCALAPPDATA"), path) is not null)
                found.Add(BackendType.Antigravity);
            if (Hotline.Core.Backends.Codex.CodexLocator.Find(null, File.Exists, path, System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64") is not null)
                found.Add(BackendType.Codex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return found;
    }

    private string Pick(BackendType type)
    {
        var id = settings.Current.Chat.Connections.FirstOrDefault(b => b.Type == type)?.Id;
        if (id is null) settings.Update(s => id = ConnectionEditor.Add(s.Chat, type).Id);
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
