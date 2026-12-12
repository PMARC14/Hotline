using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Hotline.App.Chat;

/// <summary>
/// The history list: the 🕘 button, Ctrl+↑ in an empty message box and "/resume [words]" all open it, centered over
/// the message bar and as wide as it. Saved chats run oldest (top) to newest (bottom); it opens on the newest one other
/// than the open chat; pinned chats sit at the top. Typing in its search box filters by title (every word) at once and,
/// after a pause, by the saved messages too (those rows show where). ↑/↓ move, Enter opens, Esc closes; a row's menu
/// (right click, the menu key or Shift+F10) pins it or exports it. "Continue this chat in ▸", "Export this chat" and
/// "Open history folder" sit above the list.
/// </summary>
internal sealed class RecentChatsMenu(PopupWindow popup, ChatController chat, NoticeArea notices, string dataDirectory, FileLog log,
    Func<int> listSize)
{
    /// <summary>Saved conversations, newest first (set by the app; null when history is off).</summary>
    public Func<int, IReadOnlyList<HistoryStore.Summary>>? Source { get; set; }

    /// <summary>Where the current chat can continue in a terminal window (set by the app).</summary>
    public ContinueIn? ContinueIn { get; set; }

    /// <summary>Pins or unpins a saved chat (set by the app): HistoryStore.SetPinned.</summary>
    public Func<string, bool, bool>? SetPinned { get; set; }

    /// <summary>The full-text search (set by the app): HistoryStore.Search. Runs off the UI thread.</summary>
    public Func<IEnumerable<string>, string, CancellationToken, IReadOnlyDictionary<string, string>>? SearchText { get; set; }

    /// <summary>"Export…": a saved chat by id, or the open chat (null).</summary>
    public Action<string?>? ExportRequested { get; set; }

    /// <summary>How long typing pauses before the saved messages are searched.</summary>
    private static readonly TimeSpan SearchPause = TimeSpan.FromMilliseconds(300);
    private IReadOnlyDictionary<string, string>? _matches;
    private string _matchesQuery = "";
    private CancellationTokenSource? _searchCts;


    private Flyout? _flyout;
    private TextBox _search = null!;
    private ListView _list = null!;
    private TextBlock _empty = null!;
    private StackPanel _actions = null!;
    private IReadOnlyList<HistoryStore.Summary> _all = [];
    private FlyoutHold? _hold;
    private readonly Dictionary<string, ListViewItem> _rows = [];

    public void Initialize()
    {
        popup.Hiding += chat.CancelResume;
        popup.RecentButton.Click += (_, _) => Show("");
        popup.ContinueInButton.Click += (_, _) => ShowContinueMenu(popup.ToolbarAnchor(popup.ContinueInButton)); // or "⋯" when it's in there
    }

    /// <summary>The toolbar's Continue in button: the same menu as in the history list, or a note when there's nowhere to go.</summary>
    private void ShowContinueMenu(FrameworkElement at)
    {
        if (ContinueMenu() is not { } menu) { notices.Show(Strings.Recent_ContinueNothing, InfoBarSeverity.Informational); return; }
        new FlyoutHold(popup, menu).ShowAt(at);
    }

    /// <summary>"Continue this chat in ▸": the chat's own CLI, other CLIs under More…; null when there's nowhere to go.</summary>
    private MenuFlyout? ContinueMenu()
    {
        var targets = ContinueIn?.Targets() ?? [];
        if (targets.Count == 0) return null;
        var menu = new MenuFlyout();
        var more = new MenuFlyoutSubItem { Text = Strings.Recent_ContinueMore }; // other CLIs, reading the chat from a file
        foreach (var t in targets)
        {
            var item = new MenuFlyoutItem { Text = t.Label };
            item.Click += async (_, _) =>
            {
                _flyout?.Hide();
                popup.HidePopup(); // the user is moving to the terminal
                try { await t.Run(); }
                catch (Exception ex) // async void: nothing may escape and end the process
                {
                    popup.ShowPopup(readSelection: false);
                    notices.Show(L.F(Strings.Recent_ContinueFailed, t.Label, ex.Message), InfoBarSeverity.Warning);
                }
            };
            (t.More ? more.Items : menu.Items).Add(item);
        }
        if (more.Items.Count > 0) menu.Items.Add(more);
        return menu;
    }

    /// <summary>Opens the list, filtered by <paramref name="query"/> (words that must all be in the title).</summary>
    /// <param name="fromTyping">Opened by typing "/resume ": keys typed in the message box meanwhile move to the search.</param>
    public async void Show(string query, bool fromTyping = false)
    {
        if (Source is not { } source) { notices.Show(Strings.Recent_HistoryOff, InfoBarSeverity.Informational); return; }
        if (_loading || _flyout?.IsOpen == true) return; // already opening or open (a second Ctrl+Up, a double click)
        _loading = true;
        try
        {
            // Open at once (the search takes the keyboard), then fill once the chats are read.
            var flyout = _flyout ??= Build();
            BuildActions();
            _all = [];
            _list.Items.Clear();
            _rows.Clear();
            _takeTyping = fromTyping;
            _search.Text = query;
            Fill(query);
            _hold!.ShowAt(popup.Composer, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
            if (!flyout.IsOpen) return;
            _all = await Task.Run(() => source(Math.Clamp(listSize(), 10, 5000))); // reads each chat's file: off the UI thread
            if (flyout.IsOpen)
            {
                Fill(_search.Text, preserveSelection: true); // what has been typed by now
                QueueSearch(_search.Text);
            }
        }
        catch (Exception ex) // async void: nothing may escape (an unreadable history folder, a WinUI refusal)
        {
            _hold?.Release();
            log.Error("opening the history list failed", ex);
            notices.Show(Strings.Recent_OpenFailed, InfoBarSeverity.Warning);
        }
        finally { _loading = false; }
    }

    private bool _loading, _takeTyping;

    private Flyout Build()
    {
        _search = new TextBox { PlaceholderText = Strings.History_Search };
        _search.TextChanged += (_, _) => { Fill(_search.Text); QueueSearch(_search.Text); };
        _search.PreviewKeyDown += OnSearchKey;
        _list = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, MaxHeight = 360 };
        // ListViewItems added directly: ItemClick reports their content (the row), which carries the chat id too.
        _list.ItemClick += (_, e) => { if (e.ClickedItem is FrameworkElement { Tag: string id }) Open(id); };
        _empty = new TextBlock { Opacity = 0.7, Margin = new Thickness(12, 8, 12, 8), TextWrapping = TextWrapping.Wrap };
        _actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };

        var grid = new Grid { RowSpacing = 6 };
        foreach (var _ in Enumerable.Range(0, 4)) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddRow(grid, _actions, 0);
        AddRow(grid, _list, 1);
        AddRow(grid, _empty, 2);
        AddRow(grid, _search, 3); // next to the message bar, where the eye already is

        var flyout = new Flyout { Content = grid, ShouldConstrainToRootBounds = false, AreOpenCloseAnimationsEnabled = true };
        var presenter = new Style(typeof(FlyoutPresenter)); // layered over the default style, which keeps the frame
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, double.PositiveInfinity)); // the default caps it at 456
        flyout.FlyoutPresenterStyle = presenter;
        _hold = new FlyoutHold(popup, flyout);
        flyout.Opening += (_, _) =>
        {
            grid.Width = Math.Max(320, popup.Composer.ActualWidth - 24); // as wide as the message bar (less the frame)
        };
        flyout.Opened += (_, _) =>
        {
            if (_takeTyping && popup.Input.Text.Length > 0) // typed after "/resume " before the list appeared
            {
                _search.Text += popup.Input.Text;
                popup.Input.Text = "";
            }
            _takeTyping = false;
            _search.Focus(FocusState.Programmatic);
            _search.SelectionStart = _search.Text.Length;
            if (_list.SelectedItem is { } selected) _list.ScrollIntoView(selected, ScrollIntoViewAlignment.Default);
        };
        flyout.Closed += (_, _) =>
        {
            _searchCts?.Cancel();
            (_matches, _matchesQuery) = (null, "");
            popup.Input.Focus(FocusState.Programmatic);
        };
        return flyout;

        static void AddRow(Grid g, FrameworkElement e, int row) { Grid.SetRow(e, row); g.Children.Add(e); }
    }

    private void Fill(string query, bool preserveSelection = false)
    {
        var view = HistoryList.Build(_all, chat.ConversationId, query, _matchesQuery == query.Trim() ? _matches : null);
        var selected = preserveSelection && _list.SelectedItem is ListViewItem { Tag: string id }
            ? HistorySelection.AfterRefill(view, id) : view.Selected;
        _list.Items.Clear();
        foreach (var c in view.Items)
        {
            var snippet = view.Snippets.GetValueOrDefault(c.Id);
            if (snippet is null && _rows.TryGetValue(c.Id, out var cached)) { _list.Items.Add(cached); continue; }
            var item = Row(c, snippet);
            if (snippet is null) _rows[c.Id] = item; // rows with a snippet change with the search
            _list.Items.Add(item);
        }
        _list.SelectedIndex = selected;
        if (selected >= 0) _list.ScrollIntoView(_list.Items[selected]);
        _empty.Text = view.Items.Count > 0 ? "" : _all.Count == 0 ? Strings.Recent_None : L.F(Strings.Recent_NoMatch, query.Trim());
        _empty.Visibility = view.Items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _list.Visibility = view.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>One chat: 📌 when pinned, its title, how long ago; under it, where the search words are (text matches).</summary>
    private ListViewItem Row(HistoryStore.Summary c, string? snippet)
    {
        var row = new Grid { ColumnSpacing = 8, Tag = c.Id };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (c.Pinned)
        {
            var pin = new FontIcon { Glyph = Glyphs.Pinned, FontSize = 12, Opacity = 0.7 };
            AutomationProperties.SetName(pin, Strings.Recent_Pinned);
            row.Children.Add(pin);
        }
        var title = new TextBlock { Text = c.Title, TextTrimming = TextTrimming.CharacterEllipsis };
        if (c.Id == chat.ConversationId) title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; // the open chat
        Grid.SetColumn(title, 1);
        var ago = new TextBlock { Text = Ago(c.LastAt), Opacity = 0.6 };
        Grid.SetColumn(ago, 2);
        row.Children.Add(title);
        row.Children.Add(ago);
        if (snippet is not null)
        {
            var where = new TextBlock { Text = snippet, FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(where, 1);
            Grid.SetColumn(where, 1);
            Grid.SetColumnSpan(where, 2);
            row.Children.Add(where);
        }
        var item = new ListViewItem { Content = row, Tag = c.Id, ContextFlyout = RowMenu(c) };
        ToolTipService.SetToolTip(item, L.F(Strings.Recent_Tip, c.MessageCount, c.LastAt.ToLocalTime()));
        AutomationProperties.SetName(item, c.Pinned ? $"{Strings.Recent_Pinned}: {c.Title}" : c.Title);
        return item;
    }

    /// <summary>A row's menu: Pin or Unpin, Export….</summary>
    private MenuFlyout RowMenu(HistoryStore.Summary c)
    {
        var menu = new MenuFlyout();
        _ = new FlyoutHold(popup, menu);
        if (SetPinned is not null)
        {
            var pin = new MenuFlyoutItem { Text = c.Pinned ? Strings.Recent_Unpin : Strings.Recent_Pin, Icon = new FontIcon { Glyph = c.Pinned ? Glyphs.Pin : Glyphs.Pinned } };
            pin.Click += (_, _) => _list.DispatcherQueue.TryEnqueue(() => TogglePin(c.Id)); // after the menu closes: the list it lives in is rebuilt
            menu.Items.Add(pin);
        }
        if (ExportRequested is { } export)
        {
            var item = new MenuFlyoutItem { Text = Strings.Recent_Export, Icon = new FontIcon { Glyph = Glyphs.Document } };
            item.Click += (_, _) => { _flyout?.Hide(); export(c.Id); };
            menu.Items.Add(item);
        }
        return menu;
    }

    private void TogglePin(string id)
    {
        if (SetPinned is not { } setPinned || _all.FirstOrDefault(s => s.Id == id) is not { } chat) return;
        var pinned = !chat.Pinned;
        bool done;
        try { done = setPinned(id, pinned); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("pinning a chat failed", ex);
            done = false;
        }
        if (!done) { notices.Show(Strings.Recent_PinFailed, InfoBarSeverity.Warning); return; }
        _all = _all.Select(s => s.Id == id ? s with { Pinned = pinned } : s).ToList();
        _rows.Remove(id);
        Fill(_search.Text);
        _search.Focus(FocusState.Programmatic);
    }

    /// <summary>After a pause in typing: search the saved messages (off the UI thread), then show those chats too.</summary>
    private async void QueueSearch(string query)
    {
        _searchCts?.Cancel();
        if (SearchText is not { } search || query.Trim().Length == 0 || _all.Count == 0) return;
        using var cts = new CancellationTokenSource();
        _searchCts = cts;
        var ids = _all.Select(c => c.Id).ToArray();
        try
        {
            await Task.Delay(SearchPause, cts.Token);
            var found = await Task.Run(() => search(ids, query, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _flyout?.IsOpen != true) return;
            (_matches, _matchesQuery) = (found, query.Trim());
            if (_search.Text.Trim() == _matchesQuery) Fill(_search.Text, preserveSelection: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { log.Error("searching the history failed", ex); } // async void: nothing may escape
        finally { if (ReferenceEquals(_searchCts, cts)) _searchCts = null; }
    }

    /// <summary>The search box keeps the keyboard: ↑/↓ move through the list, Enter opens, Esc closes, the menu key opens the row's menu.</summary>
    private void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        var count = _list.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Up when count > 0:
                _list.SelectedIndex = Math.Max(0, (_list.SelectedIndex < 0 ? count : _list.SelectedIndex) - 1);
                break;
            case VirtualKey.Down when count > 0:
                _list.SelectedIndex = Math.Min(count - 1, _list.SelectedIndex + 1);
                break;
            case VirtualKey.Enter when e.KeyStatus.WasKeyDown: // a repeat of the Enter that sent "/resume": swallow it
                break;
            case VirtualKey.Enter:
                if (_list.SelectedItem is ListViewItem { Tag: string id }) Open(id);
                break;
            case VirtualKey.Escape:
                _flyout?.Hide();
                break;
            case VirtualKey.Application:
            case VirtualKey.F10 when Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down):
                if (_list.SelectedItem is ListViewItem { ContextFlyout: { } rowMenu } row) rowMenu.ShowAt(row);
                break;
            default:
                return;
        }
        if (_list.SelectedItem is { } selected) _list.ScrollIntoView(selected);
        e.Handled = true;
    }

    private async void Open(string id)
    {
        _flyout?.Hide();
        if (id == chat.ConversationId) { chat.CancelResume(); return; } // already open
        if (chat.IsBusy) { notices.Show(Strings.Recent_Busy, InfoBarSeverity.Informational); return; }
        try
        {
            if (!await chat.ResumeAsync(id)) notices.Show(Strings.Recent_OpenFailed, InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log.Error("opening a recent chat failed", ex);
            notices.Show(Strings.Recent_OpenFailed, InfoBarSeverity.Warning);
        }
    }

    /// <summary>"Continue this chat in ▸" (when there is somewhere to go) and "Open history folder".</summary>
    private void BuildActions()
    {
        _actions.Children.Clear();
        if (ContinueMenu() is { } menu)
        {
            _ = new FlyoutHold(popup, menu);
            _actions.Children.Add(new DropDownButton
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = Strings.Recent_ContinueIn } }, // CommandPrompt
                },
                Flyout = menu,
            });
        }
        if (ExportRequested is { } export && chat.Messages.Count > 0)
        {
            var current = new Button { Content = Strings.Recent_ExportCurrent };
            current.Click += (_, _) => { _flyout?.Hide(); export(null); };
            _actions.Children.Add(current);
        }
        var folder = new Button { Content = Strings.Recent_OpenFolder };
        folder.Click += (_, _) => { _flyout?.Hide(); popup.HidePopup(); CliRunner.OpenFolder(Path.Combine(dataDirectory, "history")); };
        _actions.Children.Add(folder);
    }

    private static string Ago(DateTimeOffset at)
    {
        var span = DateTimeOffset.Now - at;
        return span.TotalMinutes < 1 ? Strings.Recent_JustNow
            : span.TotalHours < 1 ? L.F(Strings.Recent_MinutesAgo, (int)span.TotalMinutes)
            : span.TotalDays < 1 ? L.F(Strings.Recent_HoursAgo, (int)span.TotalHours)
            : span.TotalDays < 7 ? L.F(Strings.Recent_DaysAgo, (int)span.TotalDays)
            : at.ToLocalTime().ToString(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern, System.Globalization.CultureInfo.CurrentCulture);
    }
}
