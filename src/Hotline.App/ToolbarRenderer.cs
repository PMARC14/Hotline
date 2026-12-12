using Hotline.App.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Hotline.App;

/// <summary>
/// Draws toolbar.json (a resolved <see cref="ToolbarModel"/>) into the panel's two button rows. Each row is
/// <c>[left group…] [*] [right group…]</c>; the three pickers are items like the buttons, each placed where the model lists it. Built-in buttons are the XAML ones,
/// custom buttons are made anew on every apply (with their picture when they have one, see <see cref="CustomButtonPicture"/>). When a row is too narrow its last left buttons move into a "⋯" menu
/// (<see cref="Fit"/>, run after layout by ProviderBar). What goes where is decided in <see cref="ToolbarPlan"/>.
/// </summary>
internal sealed partial class ToolbarRenderer
{
    internal sealed class Row(Grid grid, Button more)
    {
        public Grid Grid { get; } = grid;
        public Button More { get; } = more;
        public RowPlan Plan { get; set; } = new([], [], []);
        /// <summary>The buttons in the "⋯" menu, in bar order: left, centre, then the right group's.</summary>
        public IReadOnlyList<string> Dropped { get; set; } = [];
        /// <summary>The buttons the user put in the more button's menu, when this row holds that button (they come first in its menu).</summary>
        public IReadOnlyList<string> UserMenu { get; set; } = [];
        public (int LeftShown, int RightDropped, bool Overflow, string HiddenPickers, bool Fill)? Arranged { get; set; }
        /// <summary>The last fit's cell width of each shown button (<see cref="ToolbarPlan.RowLayout.ButtonWidths"/>): what is drawn,
        /// including the last right button shrunk to one cell when the row is very narrow.</summary>
        public IReadOnlyDictionary<string, double> Widths { get; set; } = new Dictionary<string, double>();
        public bool ShrunkLastRight { get; set; }
    }

    private readonly PopupWindow _popup;
    private readonly Action<CustomButton> _custom;
    private readonly FileLog _log;
    private readonly Dictionary<string, ButtonBase> _builtIn;
    private readonly Dictionary<string, (Button Button, CustomButton Definition)> _customButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Row _top, _bottom;
    private readonly ToolbarCommands _commands;
    private readonly ToolbarOverflowMenu _overflow;

    /// <summary>The model the rows show; set only once a whole apply has succeeded.</summary>
    public ToolbarModel Model { get; private set; } = ToolbarModel.Defaults;

    /// <summary>The last fit's room and available pickers: an apply fits to them at once, so a changed bar isn't drawn too wide
    /// for a frame before the queued layout (which then fits to the current width).</summary>
    private (double Room, IReadOnlyCollection<string> Available)? _lastFit;

    private readonly Dictionary<string, ComboBox> _pickers;
    /// <summary>The last fit's picker widths (0 or missing = hidden or not on the bar).</summary>
    private IReadOnlyDictionary<string, double> _pickerWidths = new Dictionary<string, double>();

    public ToolbarRenderer(PopupWindow popup, Action<CustomButton> custom, FileLog log)
    {
        (_popup, _custom, _log) = (popup, custom, log);
        // The placed more item takes the place of its row's automatic "⋯".
        var moreItem = MoreButton();
        _builtIn = new Dictionary<string, ButtonBase>
        {
            ["pin"] = popup.PinButton, ["captureWindow"] = popup.CaptureWindowButton, ["captureScreen"] = popup.CaptureScreenButton,
            ["captureRegion"] = popup.CaptureRegionButton, ["prompt"] = popup.PromptButton, ["recent"] = popup.RecentButton,
            ["continueIn"] = popup.ContinueInButton, ["newChat"] = popup.NewChatButton, ["settings"] = popup.SettingsButton,
            [ToolbarModel.MoreId] = moreItem,
            ["copyLastAnswer"] = popup.CopyLastAnswerButton,
            ["context"] = popup.ContextButton,
            ["readAnswer"] = popup.ReadAnswerButton,
            ["usage"] = popup.UsageButton,
        };
        // Clicking a bar button leaves keyboard focus in the message box: with 26H2 the Copilot key's keystrokes reached a
        // focused pin button and turned pinning off.
        foreach (var b in _builtIn.Values) b.AllowFocusOnInteraction = false;
        _pickers = new Dictionary<string, ComboBox> { ["effort"] = popup.EffortBox, ["model"] = popup.ModelBox, ["provider"] = popup.ProviderBox };
        // Every item is a cell of the grid with its padding inside (ToolbarPlan.CellGap / CellInset): the rows have no column gap.
        popup.TopToolbar.ColumnSpacing = popup.Toolbar.ColumnSpacing = ToolbarPlan.CellGap;
        // A picker is as tall as a button: the cell's height less the inset (PopupWindow.xaml's ComboBox styles carry the same value).
        foreach (var (id, picker) in _pickers)
        {
            (picker.Margin, picker.Height) = (new Thickness(ToolbarPlan.CellInset), ToolbarPlan.Inner(ToolbarPlan.BaseHeight));
            OwnLookBrushes(id, picker);
        }
        // A theme change (light, dark, contrast) changes the fill the filled look takes from the theme's button brush.
        popup.Root.ActualThemeChanged += (_, _) => { if (Model is { } m) Restyle(m); };
        _top = new Row(popup.TopToolbar, MoreButton());
        _bottom = new Row(popup.Toolbar, MoreButton());
        Row[] rows = [_top, _bottom];
        _overflow = new ToolbarOverflowMenu(popup, custom, log, _builtIn, _customButtons, rows, moreItem);
        _commands = new ToolbarCommands(log, _builtIn, _customButtons, _pickers, rows, _overflow);
        _overflow.Attach(_commands.ShortcutHelp);
    }

    private static Button MoreButton()
    {
        var more = new Button { Content = Glyphs.More, AllowFocusOnInteraction = false, Margin = new Thickness(ToolbarPlan.CellInset) };
        ToolTipService.SetToolTip(more, Strings.Transcript_More);
        AutomationProperties.SetName(more, Strings.Transcript_More);
        return more;
    }

    public IReadOnlyDictionary<string, string> Shortcuts => _commands.Shortcuts;
    public string ShortcutTip(string id, string text) => _commands.ShortcutTip(id, text);
    public void SetShortcuts(ChatSettings settings) => _commands.SetShortcuts(Model);
    public void InvokeShortcut(string id) => _commands.InvokeShortcut(id, _pickerWidths);
    public FrameworkElement Anchor(FrameworkElement button) => _overflow.Anchor(button);

    /// <summary>Rebuilds both rows from the model and fits them to the last known width (the queued layout follows).</summary>
    public void Apply(ToolbarModel model)
    {
        if (ToolbarPlan.Unknown(model) is { Count: > 0 } unknown) // only a model built in memory can have these
            _log.Error($"button rows: no such item {string.Join(", ", unknown)}; left out");
        foreach (var row in new[] { _top, _bottom }) { row.Grid.Children.Clear(); row.Grid.ColumnDefinitions.Clear(); }
        foreach (var (button, _) in _customButtons.Values) button.Click -= OnCustomClick;
        _customButtons.Clear();
        foreach (var b in model.Buttons)
        {
            var button = new Button { Content = Glyph(b.Icon), AllowFocusOnInteraction = false, Tag = b.Id };
            if (CustomButtonPicture.Read(b, _log.Info) is { } picture)
            {
                // Its picture instead of the glyph, sized from the style (never measured): the glyph comes back if it can't be drawn.
                var size = ToolbarPlan.Metrics(model, b.Id);
                button.Content = CustomButtonPicture.View(picture, Math.Round(Math.Min(ToolbarPlan.Inner(size.Width), ToolbarPlan.Inner(size.Height)) * 0.6), () =>
                {
                    _log.Info($"button rows: picture {b.IconFile} can't be drawn; its icon is used");
                    button.Content = Glyph(b.Icon);
                });
            }
            ToolTipService.SetToolTip(button, b.Label); // plain text: never markup
            AutomationProperties.SetName(button, b.Label);
            button.Click += OnCustomClick;
            _customButtons[b.Id] = (button, b);
        }
        foreach (var (row, top) in new[] { (_top, true), (_bottom, false) })
        {
            row.Plan = ToolbarPlan.Row(model, top);
            row.UserMenu = row.Plan.HasMore ? ToolbarPlan.MenuItems(model) : [];
            row.Arranged = null;
            (row.Widths, row.ShrunkLastRight) = (new Dictionary<string, double>(), false);
            Arrange(row, row.Plan.Droppable.Count(id => !ToolbarPlan.Stays(id)), rightDropped: 0, overflow: false, hiddenPickers: []); // as Fit counts them
            var visibility = row.Plan.Left.Count + row.Plan.Center.Count + row.Plan.Right.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (row.Grid.Visibility != visibility) row.Grid.Visibility = visibility;
        }
        // The look, after placing; only values that differ are set. The pickers take the outline and fill but not the width (that is ProviderBar's).
        // Sizes come from the same Metrics as Fit's widths (every button one cell high), so what is drawn is what was fitted.
        Restyle(model);
        Model = model;
        _commands.SetShortcuts(Model);
        // Not inside a layout pass (App's file timer, the self-test): only moves buttons between a row and its menu.
        if (_lastFit is { } last) Fit(last.Room, last.Available);
    }

    private void OnCustomClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id } && _customButtons.TryGetValue(id, out var custom)) _custom(custom.Definition);
    }

    /// <summary>A validated icon code (E000-F8FF, see ToolbarModel) as its Segoe Fluent Icons character.</summary>
    internal static string Glyph(string hex) =>
        char.ConvertFromUtf32(int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var code) ? code : Convert.ToInt32(ToolbarModel.DefaultIcon, 16));

    private FrameworkElement Element(string id) =>
        _pickers.TryGetValue(id, out var picker) ? picker
        : _builtIn.TryGetValue(id, out var b) ? b
        : _customButtons[id].Button;

    /// <summary>Lays a row out: the left items kept (every picker stays in its group), "⋯" when some buttons moved into it, a flexible
    /// gap, the centre group (between two flexible gaps, so it sits in the free space), the right group (without the buttons it
    /// gave up). A picker in <paramref name="hiddenPickers"/> (no room, or nothing to show) is left out of the grid, so it costs
    /// no column gap. A filled row uses the planned item widths without flexible group gaps.</summary>
    private void Arrange(Row row, int leftShown, int rightDropped, bool overflow, IReadOnlyCollection<string> hiddenPickers, bool fill = false)
    {
        var hiddenKey = string.Join(",", hiddenPickers.Order());
        if (row.Arranged == (leftShown, rightDropped, overflow, hiddenKey, fill)) return;
        row.Arranged = (leftShown, rightDropped, overflow, hiddenKey, fill);
        var (shown, dropped) = ToolbarPlan.Split(row.Plan.Droppable, leftShown); // the left group, then the centre: the centre goes first
        var (rightShown, rightGone) = ToolbarPlan.SplitRight(row.Plan.Right, rightDropped);
        row.Dropped = [.. dropped, .. rightGone];
        var grid = row.Grid;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        void Add(FrameworkElement element)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(element, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(element);
        }
        void Gap()
        {
            if (!fill) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        foreach (var id in shown.Where(row.Plan.Left.Contains).Where(Visible)) Add(Element(id));
        if (overflow && !row.Plan.HasMore) Add(row.More); // a row with the more item has that as its menu button
        Gap();
        var centre = shown.Where(row.Plan.Center.Contains).Where(Visible).ToList();
        if (centre.Count > 0)
        {
            foreach (var id in centre) Add(Element(id));
            Gap();
        }
        foreach (var id in rightShown.Where(Visible)) Add(Element(id));
        // A row whose items are all hidden pickers has no children: collapse it, or its margin stays as a blank gap.
        var rowVisibility = grid.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (grid.Visibility != rowVisibility) grid.Visibility = rowVisibility;

        bool Visible(string id) => !hiddenPickers.Contains(id);
    }

    /// <summary>
    /// Moves the buttons that don't fit (the left ones, and only when the right group alone is too wide, its first ones) in <paramref name="room"/> into each row's "⋯" menu (and back), keeping
    /// the pickers' minimum when it can (see <see cref="ToolbarPlan.PlanRow"/>). Widths come from the resolved sizes, never
    /// from measuring (a moved button measures 0), so the result doesn't depend on the last pass. Returns each picker's width
    /// (0 = hidden, and then it is not in its row at all); <paramref name="availablePickers"/> are the ones with something to show.
    /// </summary>
    public IReadOnlyDictionary<string, double> Fit(double room, IReadOnlyCollection<string> availablePickers)
    {
        _lastFit = (room, availablePickers);
        var widths = new Dictionary<string, double>();
        _pickerWidths = widths;
        foreach (var (row, top) in new[] { (_top, true), (_bottom, false) })
        {
            if (row.Plan.Droppable.Count + row.Plan.Right.Count == 0) continue;
            // The same call the tests make: which buttons stay, and the widths of the row's pickers from what they leave. The
            // row's column gap lies between any two items, pickers too.
            var layout = ToolbarPlan.PlanRow(Model, top, room, row.Grid.ColumnSpacing, availablePickers, fill: Model.Style.Fill == true);
            var hidden = layout.PickerWidths.Where(p => p.Value <= 0).Select(p => p.Key).ToList();
            Arrange(row, layout.Fit.LeftShown, layout.Fit.RightDropped, layout.Fit.Overflow, hidden, fill: Model.Style.Fill == true);
            (row.Widths, row.ShrunkLastRight) = (layout.ButtonWidths, layout.Fit.ShrunkLastRight);
            ApplyWidths(row);
            foreach (var (id, width) in layout.PickerWidths) widths[id] = width;
        }
        return widths;
    }

    /// <summary>Sizes each shown button, including automatic more, to its planned cell (<see cref="Row.Widths"/>).
    /// Only values that differ are set.</summary>
    private void ApplyWidths(Row row)
    {
        foreach (var (id, cell) in row.Widths)
        {
            var element = id == ToolbarModel.MoreId ? _overflow.MenuButton(row) : Element(id);
            var width = ToolbarPlan.Inner(cell);
            if (element.Width != width) element.Width = width;
        }
    }

    /// <summary>For the self-test: each shown button whose drawn width differs from its fitted cell (less the inset), and whether a
    /// row shrank its last right button.</summary>
    public (IReadOnlyList<string> Problems, bool AnyShrunk) DrawnWidths()
    {
        var problems = new List<string>();
        foreach (var (row, label) in new[] { (_top, "top"), (_bottom, "bottom") })
        foreach (var (id, cell) in row.Widths)
                if ((id == ToolbarModel.MoreId ? _overflow.MenuButton(row) : Element(id)) is { ActualWidth: > 0 } e && Math.Abs(e.ActualWidth - ToolbarPlan.Inner(cell)) > 0.5)
                    problems.Add($"{label} {id} is {e.ActualWidth} wide, fitted {ToolbarPlan.Inner(cell)}");
        return (problems, _top.ShrunkLastRight || _bottom.ShrunkLastRight);
    }
}
