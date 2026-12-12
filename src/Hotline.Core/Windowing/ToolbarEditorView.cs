using System.Globalization;
using System.Text;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Windowing;

/// <summary>One item of a quadrant strip of Settings' editor (a picker is an item like any other), with which arrows would
/// change something.</summary>
public sealed record EditorUnit(
    string Id, bool CanMoveLeft, bool CanMoveRight, bool CanShiftUp, bool CanShiftDown, bool CanShiftLeft, bool CanShiftRight)
{
    public bool IsPicker => ToolbarPlan.IsPicker(Id);
}

/// <summary>Why a custom button can't be added or saved as it is (Settings shows a notice for each).</summary>
public enum CustomProblem { None, NoLabel, NoAction, BadQuickAction, TooManyButtons, GroupFull, BadPlugin }

/// <summary>The whole bar's width as Settings' compact / normal / wide / custom display: the preset whose width every button has
/// (half, one or two cells), or Custom when it is another width or the items don't all share it.</summary>
public enum BarSizeChoice { Compact, Normal, Wide, Custom }

/// <summary>
/// The pure half of Settings' quadrant editor (<see cref="ToolbarEditor"/> does the edits): what each strip shows, the
/// arrows' states, ids for new custom buttons, the icon choices and the checks behind its notices.
/// </summary>
public static class ToolbarEditorView
{
    /// <summary>The icons a custom button can have (Segoe Fluent Icons): star, message, document, edit, copy, search, globe,
    /// chat, lightning, code, mail, calendar, flag, heart, check mark, help.</summary>
    public static readonly IReadOnlyList<string> Icons =
        [ToolbarModel.DefaultIcon, "E8BD", "E8A5", "E70F", "E8C8", "E721", "E774", "E8F2", "E945", "E943", "E715", "E787", "E7C1", "EB51", "E8FB", "E897"];

    /// <summary>The widths the whole bar and each item can pick (cells), smallest first.</summary>
    public static IReadOnlyList<double> Widths => ToolbarModel.CellChoices;

    /// <summary>A width's name: Compact, Normal or Wide for 0.5, 1 and 2 cells, "3 cells" and "4 cells" for those.</summary>
    public static string WidthName(double cells) => cells switch
    {
        0.5 => Strings.Bar_SizeCompact,
        1 => Strings.Bar_SizeNormal,
        2 => Strings.Bar_SizeWide,
        _ => L.F(Strings.Bar_WidthNCells, cells.ToString("0.##", CultureInfo.CurrentCulture)),
    };

    /// <summary>The width every button of the bar is drawn with, or null when they differ: the bar's width, if no shown button of the
    /// bar has a width of its own that differs from it (the pickers have no width).</summary>
    public static double? BarWidth(ToolbarModel m)
    {
        var width = ToolbarPlan.WidthCells(m.Style);
        var odd = m.Overrides.Any(o => !ToolbarPlan.IsPicker(o.Key) && ToolbarPlan.WidthCells(m.EffectiveStyle(o.Key)) != width);
        return odd ? null : width;
    }

    /// <summary>The compact / normal / wide / custom display of <see cref="BarWidth"/> (derived from the cell widths drawn, never stored).</summary>
    public static BarSizeChoice BarSize(ToolbarModel m) => BarWidth(m) switch
    {
        0.5 => BarSizeChoice.Compact,
        1 => BarSizeChoice.Normal,
        2 => BarSizeChoice.Wide,
        _ => BarSizeChoice.Custom,
    };

    /// <summary>The outline colour swatches besides the accent colour: red, orange, yellow, green, teal, blue, purple, pink
    /// (the Windows accent palette's, readable on light and dark).</summary>
    public static readonly IReadOnlyList<string> OutlineColors =
        ["#E81123", "#F7630C", "#FFB900", "#107C10", "#00B7C3", "#0078D4", "#8764B8", "#E3008C"];

    /// <summary>A colour's accessible name: the accent colour for null, a swatch's name, or the hex of one set by hand.</summary>
    public static string ColorName(string? hex) => hex?.ToUpperInvariant() switch
    {
        null => Strings.Bar_ColorAccent,
        "#E81123" => Strings.Bar_ColorRed,
        "#F7630C" => Strings.Bar_ColorOrange,
        "#FFB900" => Strings.Bar_ColorYellow,
        "#107C10" => Strings.Bar_ColorGreen,
        "#00B7C3" => Strings.Bar_ColorTeal,
        "#0078D4" => Strings.Bar_ColorBlue,
        "#8764B8" => Strings.Bar_ColorPurple,
        "#E3008C" => Strings.Bar_ColorPink,
        _ => hex!,
    };

    /// <summary>A quadrant's strip: one unit per item, in order.</summary>
    public static IReadOnlyList<EditorUnit> Units(ToolbarModel m, Quadrant q)
    {
        var items = m.Items(q);
        var (column, top) = (ToolbarEditor.Column(q), q is Quadrant.TopLeft or Quadrant.TopCenter or Quadrant.TopRight);
        return [.. items.Select((id, i) => new EditorUnit(id, i > 0, i < items.Count - 1, !top, top, column > 0, column < 2))];
    }

    /// <summary>The "More menu" card's strip: one unit per entry of <see cref="ToolbarModel.Menu"/>, in order. Only the move arrows apply
    /// (within the menu); getting an entry back onto the bar is <see cref="Show"/>.</summary>
    public static IReadOnlyList<EditorUnit> MenuUnits(ToolbarModel m) =>
        [.. m.Menu.Select((id, i) => new EditorUnit(id, i > 0, i < m.Menu.Count - 1, false, false, false, false))];

    /// <summary>Whether the "Move to menu" button of an item does something: any button that isn't in the menu already (pickers and the
    /// more button itself never go in).</summary>
    public static bool CanMoveToMenu(ToolbarModel m, string id) =>
        !ToolbarPlan.Stays(id) && ToolbarEditor.InMenu(m, id) is null && m.Buttons.Select(b => b.Id).Concat(ToolbarModel.BuiltIn).Contains(id);

    /// <summary>The "Not shown" strip's add button: a hidden item (a picker too) goes to the end of bottom left. A shown or
    /// unknown id returns the input.</summary>
    public static ToolbarModel Show(ToolbarModel m, string id) => ToolbarEditor.Show(m, id!, Quadrant.BottomLeft);

    /// <summary>
    /// An id for a new custom button made from its label: lower case a-z, 0-9 and single dashes (accents dropped, other
    /// characters become dashes), at most 32 characters, "button" when nothing is left, and "-2", "-3"… when it is a
    /// built-in or already used (ignoring case).
    /// </summary>
    public static string NewCustomId(ToolbarModel m, string? label)
    {
        var slug = new StringBuilder();
        foreach (var c in (label ?? "").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9') slug.Append(lower);
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }
        var id = Cut(slug.ToString(), ToolbarModel.MaxId);
        if (id.Length == 0) id = "button";
        var taken = ToolbarModel.BuiltIn.Concat(m.Buttons.Select(b => b.Id)).Append("spacer").Append("stop").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(id)) return id;
        for (var n = 2; ; n++)
        {
            var suffix = "-" + n;
            var candidate = Cut(id, ToolbarModel.MaxId - suffix.Length) + suffix;
            if (!taken.Contains(candidate)) return candidate;
        }

        static string Cut(string s, int max) => (s.Length > max ? s[..max] : s).Trim('-');
    }

    /// <summary>The quick actions a custom button can run: valid names (see <see cref="ToolbarModel"/>), not Hotline's own
    /// commands, once each, sorted; plus <paramref name="current"/> (the button's own) when its file is gone.</summary>
    public static IReadOnlyList<string> ActionChoices(IEnumerable<string> names, string? current)
    {
        var builtIns = Chat.QuickActions.BuiltIns.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices = names.Append(current).OfType<string>()
            .Where(n => ToolbarModel.IsActionName(n) && !builtIns.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return [.. choices.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>What stops <paramref name="b"/> from being added (<paramref name="adding"/>) or saved: no label, neither a
    /// quick action nor text, an invalid quick action name, or no room (24 buttons, or 40 items bottom left, where a new
    /// button goes). <see cref="CustomProblem.None"/> means <see cref="ToolbarEditor.AddCustom"/> takes it.</summary>
    public static CustomProblem Check(ToolbarModel m, CustomButton b, bool adding)
    {
        if (string.IsNullOrWhiteSpace(b.Label)) return CustomProblem.NoLabel;
        if (!b.HasOneAction) return CustomProblem.NoAction;
        if (b.Plugin is { } plugin) { if (!Plugins.PluginCatalog.IsId(plugin)) return CustomProblem.BadPlugin; }
        else if (b.QuickAction is { Length: > 0 } action) { if (!ToolbarModel.IsActionName(action)) return CustomProblem.BadQuickAction; }
        else if (string.IsNullOrWhiteSpace(b.Text)) return CustomProblem.NoAction;
        if (adding && m.Buttons.Count >= ToolbarModel.MaxButtons) return CustomProblem.TooManyButtons;
        if (adding && m.Items(Quadrant.BottomLeft).Count >= ToolbarModel.MaxItems) return CustomProblem.GroupFull;
        return CustomProblem.None;
    }
}
