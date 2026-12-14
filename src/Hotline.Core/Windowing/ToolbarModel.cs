using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Activation;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Windowing;

/// <summary>Where an item sits. The declaration order decides which place keeps an item listed in two.</summary>
public enum Quadrant { BottomLeft, BottomCenter, BottomRight, TopLeft, TopCenter, TopRight }

/// <summary>The look of the whole bar or of one item; a null field inherits (item, then bar, then the defaults).
/// <see cref="Width"/> is the width in cells (0.5, 1, 2, 3 or 4; a button is always one cell high) and applies to icon
/// buttons only: a picker takes the look (<see cref="Outline"/>, <see cref="OutlineColor"/>, <see cref="Filled"/>) but its
/// width is its span. <see cref="OutlineColor"/> is a validated "#RRGGBB" (upper case) for the outline, null for the accent colour.</summary>
public sealed record ButtonStyle(double? Width = null, bool? Outline = null, bool? Filled = null, string? OutlineColor = null, bool? Fill = null);

/// <summary>A user-defined button: runs the quick action of that name (a file in actions\) or inserts <see cref="Text"/>
/// in the message box (and sends it when <see cref="Send"/>), or attaches text from a plugin. Exactly one action is set. <see cref="IconFile"/> is
/// its picture in icons\ (always "&lt;id&gt;.png", see <see cref="CustomIcons"/>), shown instead of the <see cref="Icon"/>
/// glyph when it can be read; the glyph stays as the fallback. <see cref="Shortcut"/> optionally runs the same action
/// while the panel has focus.</summary>
public sealed record CustomButton(string Id, string Label, string Icon, string? QuickAction, string? Text, bool Send, string? IconFile = null,
    string? Shortcut = null)
{
    public string? Plugin { get; init; }

    internal bool HasOneAction => (QuickAction is null ? 0 : 1) + (Text is null ? 0 : 1) + (Plugin is null ? 0 : 1) == 1;

    /// <summary>The user's binding when runtime validation disabled it. Written back unchanged.</summary>
    public string? RequestedShortcut { get; init; }
}

/// <summary>
/// ~/.hotline/toolbar.json v3, resolved: what each quadrant shows, the bar's look, per-item overrides and the custom buttons.
/// <see cref="Resolve"/> is the only reader: it never throws, falls back per field (noting each fix in
/// <see cref="Warnings"/>) and clamps everything, so the renderer and Settings only ever see a valid model.
/// Equality ignores <see cref="Warnings"/>.
/// </summary>
public sealed partial record ToolbarModel(
    IReadOnlyDictionary<Quadrant, IReadOnlyList<string>> Placed,
    ButtonStyle Style,
    IReadOnlyDictionary<string, ButtonStyle> Overrides,
    IReadOnlyList<CustomButton> Buttons,
    IReadOnlyList<ConfigWarning> Warnings)
{
    public const int CurrentVersion = 3;
    /// <summary>A picker is this many button widths wide, at least 1 and at most 8 (see <see cref="EffectiveSpan"/>).</summary>
    public const int MinSpan = 1, MaxSpan = 8;
    /// <summary>The glyph of a custom button whose icon is missing or invalid (Segoe Fluent Icons "FavoriteStar").</summary>
    public const string DefaultIcon = "E734";
    /// <summary>At most this many custom buttons, and items per quadrant (the rest of a longer list is ignored).</summary>
    public const int MaxButtons = 24, MaxItems = 40;
    /// <summary>A custom button id's longest length.</summary>
    public const int MaxId = 32;
    private const int MaxLabel = 40, MaxText = 2000, MaxActionName = 64;

    /// <summary>The widths in cells a button can have (toolbar.json "width"); a cell is <see cref="ToolbarPlan.BaseWidth"/> wide.</summary>
    public static readonly IReadOnlyList<double> CellChoices = [0.5, 1, 2, 3, 4];

    /// <summary>Whether <paramref name="cells"/> is one of <see cref="CellChoices"/>.</summary>
    public static bool IsCells(double cells) => CellChoices.Contains(cells);

    /// <summary>A warning: its resource key (<c>nameof(Strings.X)</c>) and values; the text is made when it is shown, in that moment's language.</summary>
    private static ConfigWarning W(string resourceKey, params object?[] args) => ConfigWarning.Of(resourceKey, args);

    public static readonly IReadOnlyList<string> BuiltIn =
        ["pin", "captureWindow", "captureScreen", "captureRegion", "effort", "model", "provider", "prompt", "recent", "continueIn", "newChat", "settings", "more", "copyLastAnswer", "context", "readAnswer", "usage"];

    /// <summary>The optional menu button the user places and fills (toolbar.json "menu"); the row's automatic overflow merges into it.</summary>
    public const string MoreId = "more";

    /// <summary>The three pickers. Each is an item like a button: it sits where it is listed, in any area and between any buttons.</summary>
    internal static readonly string[] Pickers = ["effort", "model", "provider"];

    private static readonly Quadrant[] Order = Enum.GetValues<Quadrant>();

    /// <summary>Each picker's width in button widths when the file doesn't say.</summary>
    private static int DefaultSpan(string id) => EmbeddedDefaults.Tree["overrides"]?[id.ToLowerInvariant()]?["span"]?.GetValue<int>()
        ?? (id.ToLowerInvariant() switch { "effort" => 3, "model" => 4, "provider" => 4, _ => 1 });

    /// <summary>The pickers' own widths, in button widths, for the ones that differ from the default (lower-case id to
    /// <see cref="MinSpan"/>-<see cref="MaxSpan"/>). Kept for a picker that is hidden, too.</summary>
    public IReadOnlyDictionary<string, int> PickerSpans { get; init; } = new Dictionary<string, int>();

    /// <summary>The buttons in the <see cref="MoreId"/> button's menu, in order (toolbar.json "menu"): not on the bar, buttons only (never a
    /// picker or the more button), each once. Empty unless a more button is placed (<see cref="Resolve"/> drops the entries otherwise).</summary>
    public IReadOnlyList<string> Menu { get; init; } = [];

    /// <summary>Raw explicit built-in overrides, including invalid values and unknown ids. Null means the key was absent.</summary>
    public JsonObject? Shortcuts { get; init; }
    private IReadOnlyList<ConfigWarning> ShortcutWarnings { get; init; } = [];

    public string ShortcutText(string id) => Shortcuts?.LastOrDefault(p => p.Key.Equals(id, StringComparison.OrdinalIgnoreCase)).Value
        is JsonValue v && v.TryGetValue<string>(out var text) ? text : PanelShortcuts.Defaults.GetValueOrDefault(id, "");

    public Dictionary<string, string> EffectiveShortcuts(Action<ConfigWarning>? warn = null) =>
        PanelShortcuts.Normalize(Shortcuts?.Select(p => new KeyValuePair<string, string>(p.Key,
            p.Value is null ? null! : p.Value is JsonValue v && v.TryGetValue<string>(out var text) ? text : "\0")), warn, CustomKeys());

    /// <summary>The keys the custom buttons ask for (see <see cref="PanelShortcuts.Normalize"/>).</summary>
    private HashSet<Hotkey> CustomKeys() => Buttons
        .Select(b => Hotkey.TryParseToolbarShortcut(b.RequestedShortcut ?? b.Shortcut, out var key) ? key : (Hotkey?)null)
        .OfType<Hotkey>().ToHashSet();

    internal static JsonObject DefaultTree()
        => (JsonObject)EmbeddedDefaults.Tree.DeepClone();

    private static class EmbeddedDefaults
    {
        internal static readonly JsonObject Tree = Read();
        private static JsonObject Read()
        {
            using var stream = typeof(ToolbarModel).Assembly.GetManifestResourceStream("Hotline.Core.Defaults.toolbar.json")!;
            return JsonNode.Parse(stream)!.AsObject();
        }
    }

    /// <summary>The embedded default layout and style.</summary>
    public static ToolbarModel Defaults { get; } = Read(DefaultTree(), []) with { Shortcuts = null };

    /// <summary>"Reset the bar": the default layout and style. Panel shortcuts (also in toolbar.json) are kept.</summary>
    public static ToolbarModel ResetLayout(ToolbarModel? current) => Defaults with { Shortcuts = current?.Shortcuts };

    private static IReadOnlyDictionary<Quadrant, IReadOnlyList<string>> Layout(Func<Quadrant, IReadOnlyList<string>> items) =>
        Order.ToDictionary(q => q, items);

    public IReadOnlyList<string> Items(Quadrant quadrant) => Placed.TryGetValue(quadrant, out var items) ? items : [];

    /// <summary>The style of one item, per field: its override, else the bar's style, else the defaults (the width: override, else
    /// bar, else 1 cell). A picker gets the look only, its width is null (a picker's width is its span).</summary>
    public ButtonStyle EffectiveStyle(string id)
    {
        var o = Overrides.GetValueOrDefault(id);
        var picker = Pickers.Contains(id, StringComparer.OrdinalIgnoreCase);
        return new ButtonStyle(
            picker ? null : o?.Width ?? Style.Width ?? Defaults.Style.Width,
            o?.Outline ?? Style.Outline ?? Defaults.Style.Outline,
            o?.Filled ?? Style.Filled ?? Defaults.Style.Filled,
            o?.OutlineColor ?? Style.OutlineColor);
    }

    /// <summary>How many button widths a picker is wide: its span, else its embedded default (effort 3, model 4, provider 5), clamped to
    /// 1-8. 1 for anything that is not a picker.</summary>
    public int EffectiveSpan(string? id)
    {
        if (id is null || !Pickers.Contains(id, StringComparer.OrdinalIgnoreCase)) return MinSpan;
        var key = id.ToLowerInvariant();
        return Math.Clamp(PickerSpans.TryGetValue(key, out var span) ? span : DefaultSpan(key), MinSpan, MaxSpan);
    }

    public bool Equals(ToolbarModel? other) =>
        other is not null
        && Order.All(q => Items(q).SequenceEqual(other.Items(q)))
        && Style == other.Style
        && Overrides.Count == other.Overrides.Count
        && Overrides.All(o => other.Overrides.TryGetValue(o.Key, out var s) && s == o.Value)
        && Buttons.SequenceEqual(other.Buttons)
        && PickerSpans.Count == other.PickerSpans.Count
        && PickerSpans.All(p => other.PickerSpans.TryGetValue(p.Key, out var n) && n == p.Value)
        && Menu.SequenceEqual(other.Menu)
        && JsonNode.DeepEquals(Shortcuts ?? new JsonObject(), other.Shortcuts ?? new JsonObject());

    public override int GetHashCode() =>
        HashCode.Combine(Style, Overrides.Count, Buttons.Count, string.Join(",", Order.SelectMany(Items)));
}
