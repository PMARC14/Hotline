using Hotline.App.Interop;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Hotline.App.Settings;

/// <summary>Native settings window. Pages are generated from <see cref="SettingsSchema"/>; connections and prompts are custom.</summary>
public sealed partial class SettingsWindow : Window
{
    private readonly SettingsService _settings;
    private readonly SettingsPageContext _pageContext;
    private readonly ConnectionsPage _connectionsPage;
    private readonly Dictionary<string, Action<StackPanel>> _pages;
    private readonly FileLog _log;
    private bool _closed;

    internal SettingsWindow(SettingsService settings, ISecretStore secrets, ModelCatalog models, Func<string, ValueTask> invalidate,
        PromptLibrary prompts, string settingsFile, string logsDir, FileLog log, Hotline.Core.Tools.McpToolHost? toolHost = null,
        string? mcpPath = null, string? odrPath = null, Func<double>? barRoom = null,
        Hotline.Core.State.StateStore? state = null, Hotline.Core.Plugins.PluginSession? plugins = null)
    {
        _settings = settings;
        _log = log;
        InitializeComponent();
        _pageContext = new SettingsPageContext(settings, secrets, settingsFile, log, Root, PageHost,
            () => WinRT.Interop.WindowNative.GetWindowHandle(this), ShowPage, () => ShowPage(_currentPage),
            () => _closed, tag => !_closed && _currentPage == tag);
        var schema = new SettingsSchemaCards(_pageContext);
        var continueIn = new ContinueInEditor(_pageContext);
        var commands = new ConnectionCommands(_pageContext, invalidate);
        var form = new ConnectionForm(_pageContext, commands, models, prompts, continueIn);
        _connectionsPage = new ConnectionsPage(_pageContext, commands, form);
        _pages = new()
        {
            ["General"] = new GeneralPage(_pageContext, schema).Build,
            ["Connections"] = _connectionsPage.Build,
            ["Prompts"] = new PromptsPage(_pageContext, prompts).Build,
            ["Actions"] = new ActionsPage(_pageContext).Build,
            ["Appearance"] = new AppearancePage(_pageContext, schema).Build,
            ["Window"] = new WindowPage(_pageContext, schema, state, barRoom).Build,
            ["Chat"] = new ChatPage(_pageContext, schema, state, continueIn).Build,
            ["Tools"] = new ToolsPage(_pageContext, toolHost, mcpPath ?? "", odrPath, state).Build,
            ["Plugins"] = new PluginsPage(_pageContext, plugins).Build,
            ["Advanced"] = new AdvancedPage(_pageContext, schema, logsDir, state, invalidate).Build,
            ["Backup"] = new BackupPage(_pageContext, state).Build,
            ["Guide"] = new GuidePage(_pageContext).Build,
            ["About"] = new AboutPage(_pageContext, odrPath, state).Build,
        };
        Title = AppTitleBar.Title = Strings.Settings_Title;
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon("Assets\\Hotline.ico");
        FitInitialWindow();
        Activated += FitOnceAfterFirstActivation;
        ApplyTheme();
        _settings.Changed += OnSettingsChanged;
        _settings.SaveFailed += OnSaveFailed;
        SystemTheme.Changed += OnSettingsChanged;
        Closed += (_, _) => { _closed = true; Activated -= FitOnceAfterFirstActivation; _settings.Changed -= OnSettingsChanged; _settings.SaveFailed -= OnSaveFailed; SystemTheme.Changed -= OnSettingsChanged; };
        Nav.SelectedItem = Nav.MenuItems[0];
        // After the first layout (queued: not inside it): the pane widens when a label is trimmed (SettingsWindow.NavPane.cs).
        Nav.Loaded += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!_closed) FitNavPane(); });
    }

    /// <summary>Self-test: builds every page once (hidden window) so a broken page fails the smoke test.</summary>
    internal IReadOnlyList<string> BuildAllPages()
    {
        var failures = new List<string>();
        foreach (var tag in Nav.MenuItems.OfType<NavigationViewItem>().Select(i => (string)i.Tag))
        {
            try { ShowPage(tag); }
            catch (Exception ex) { failures.Add($"{tag}: {ex.Message}"); }
        }
        return failures;
    }

    private void OnSettingsChanged() => DispatcherQueue.TryEnqueue(() => { if (!_closed) ApplyTheme(); });

    /// <summary>A save left something undone (a file couldn't be backed up or written): said at the top of the page, not only in the log.</summary>
    private void OnSaveFailed(IReadOnlyList<string> problems) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_closed) return;
        _pageContext.Banner(string.Join(" ", problems.Take(3)), InfoBarSeverity.Error);
    });

    private void ApplyTheme()
    {
        Root.RequestedTheme = SystemTheme.Resolve(_settings.Current.Window.Theme);
        SystemTheme.ApplyTitleBar(AppWindow, _settings.Current.Window.Theme);
    }

    private void FitInitialWindow()
    {
        if (_closed) return;
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
        var wa = area?.WorkArea ?? Microsoft.UI.Windowing.DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
        var work = new Hotline.Core.Windowing.RectI(wa.X, wa.Y, wa.Width, wa.Height);
        var dpi = Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;
        var target = Hotline.Core.Windowing.WindowSizing.Centered(work, 1000, 740, scale);
        var pos = AppWindow.Position;
        var size = AppWindow.Size;
        if (pos.X != target.X || pos.Y != target.Y || size.Width != target.Width || size.Height != target.Height)
        {
            AppWindow.MoveAndResize(new RectInt32(target.X, target.Y, target.Width, target.Height));
        }
    }

    private void FitOnceAfterFirstActivation(object sender, WindowActivatedEventArgs args)
    {
        Activated -= FitOnceAfterFirstActivation;
        if (DispatcherQueue is null || !DispatcherQueue.TryEnqueue(FitInitialWindow))
        {
            FitInitialWindow();
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        => ShowPage(args.SelectedItemContainer?.Tag as string ?? "General");

    private string _currentPage = "General";

    /// <summary>The connection the Connections page shows next (one just added from the panel).</summary>
    internal void SelectConnection(string id) => _connectionsPage.SelectConnection(id);

    /// <summary>Selects a page by its navigation tag (ignored if there is none).</summary>
    internal void OpenPage(string tag)
    {
        if (Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == tag) is not { } item) return;
        if (ReferenceEquals(Nav.SelectedItem, item)) ShowPage(tag); // no SelectionChanged when it's already selected
        else Nav.SelectedItem = item;
    }

    private void ShowPage(string tag)
    {
        if (_closed) return;
        _currentPage = tag;
        PageHost.Children.Clear();
        PageHost.Children.Add(new TextBlock
        {
            Text = Nav.MenuItems.OfType<NavigationViewItem>().First(i => (string)i.Tag == tag).Content as string,
            Style = (Style)Application.Current.Resources["TitleTextBlockStyle"], Margin = new Thickness(0, 0, 0, 12),
        });
        _pages[tag](PageHost);
    }
}
