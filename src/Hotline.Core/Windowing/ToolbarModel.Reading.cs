using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;
using Hotline.Core.Settings;

namespace Hotline.Core.Windowing;

/// <summary>Reading toolbar.json: lenient, field by field, with a warning for each fix.</summary>
public sealed partial record ToolbarModel
{
    private static readonly JsonDocumentOptions ParseOptions =
        new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false };
    private static readonly JsonDocumentOptions RepeatedKeys = ParseOptions with { AllowDuplicateProperties = true };

    /// <summary>Reads toolbar.json text. Never throws: unparsable text or a root that isn't an object gives
    /// <see cref="Defaults"/>; anything else is fixed per field. Stop and built-in shortcut conflicts
    /// are checked too. All bindings come from this toolbar's map.</summary>
    public static ToolbarModel Resolve(string json)
    {
        try
        {
            var warnings = new List<ConfigWarning>();
            var root = Parse(json, warnings);
            return root is JsonObject o ? Resolve(o, warnings) : Defaults with { Warnings = [W(nameof(Strings.BarW_NotObject))] };
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or InvalidOperationException)
        {
            return Defaults with { Warnings = [W(nameof(Strings.BarW_CantRead), Clean(ex.Message, 200, false))] };
        }
    }

    internal static ToolbarModel Resolve(JsonObject root, List<ConfigWarning> warnings)
    {
        try
        {
            return Read(root, warnings).ResolveShortcuts();
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or InvalidOperationException)
        {
            return Defaults with { Warnings = [W(nameof(Strings.BarW_CantRead), Clean(ex.Message, 200, false))] };
        }
    }

    /// <summary>Resolves conflicts against the toolbar commands without changing the requested bindings.</summary>
    public ToolbarModel ResolveShortcuts()
    {
        var warnings = Warnings.Except(ShortcutWarnings).ToList();
        var sourceCount = warnings.Count;
        var effective = EffectiveShortcuts(warnings.Add);
        var buttons = PanelShortcuts.NormalizeCustom(Buttons, effective, warnings.Add);
        return this with { Buttons = buttons, Warnings = warnings, ShortcutWarnings = warnings.Skip(sourceCount).ToList() };
    }

    /// <summary>The tolerant read shared by <see cref="Resolve"/> and <see cref="ToolbarFile.Load"/>: strips a BOM, accepts comments and
    /// trailing commas, and lets the last of a repeated key win (noted in <paramref name="warnings"/>). Throws
    /// <see cref="JsonException"/> for unparsable text (including empty text).</summary>
    internal static JsonNode? Parse(string? json, List<ConfigWarning> warnings)
    {
        json ??= "";
        if (json.StartsWith('﻿')) json = json[1..];
        try { return JsonNode.Parse(json, documentOptions: ParseOptions); }
        catch (JsonException strict)
        {
            // Valid apart from a repeated key: read it with the last value winning, a per-field fix like any other.
            using var doc = JsonDocument.Parse(json, RepeatedKeys);
            var root = LastWins(doc.RootElement.Clone());
            warnings.Add(W(nameof(Strings.BarW_Repeated), Clean(strict.Message, 200, false)));
            return root;
        }
    }

    /// <summary>The tree of a document with repeated keys (JsonObject itself rejects them): a later key replaces an earlier one.</summary>
    private static JsonNode? LastWins(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var o = new JsonObject();
                foreach (var p in e.EnumerateObject())
                {
                    o.Remove(p.Name); // The surviving value occupies its last position for shortcut conflict order.
                    o[p.Name] = LastWins(p.Value);
                }
                return o;
            case JsonValueKind.Array:
                return new JsonArray([.. e.EnumerateArray().Select(LastWins)]);
            default:
                return JsonValue.Create(e);
        }
    }

    private static ToolbarModel Read(JsonObject root, List<ConfigWarning> warnings)
    {
        int? version = root["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
        if (version is null || version < CurrentVersion)
            return Defaults with { Warnings = [W(nameof(Strings.Bar_OldVersionUnsupported))] };
        if (version != CurrentVersion)
            warnings.Add(W(nameof(Strings.BarW_Version), Show(root["version"]), CurrentVersion));

        var shortcuts = ReadShortcuts(root, warnings);
        var defaults = DefaultTree();
        var input = (JsonObject)root.DeepClone();
        void Inherit(JsonObject target, JsonObject source, bool ids = false)
        {
            foreach (var (key, value) in source)
            {
                var own = ids ? target.Select(p => p.Key).FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? key : key;
                if (target[own] is null) target[own] = value?.DeepClone();
                else if (target[own] is JsonObject child && value is JsonObject parent) Inherit(child, parent, key is "shortcuts" or "overrides" or "buttons");
            }
        }
        Inherit(input, defaults);
        root = input;
        var buttons = ReadButtons(root["buttons"], warnings);
        var known = BuiltIn.Concat(buttons.Select(b => b.Id)).ToDictionary(id => id, StringComparer.OrdinalIgnoreCase);
        var (placed, explicitlyEmpty) = ReadQuadrants(root, known, warnings);
        var layoutDefaulted = false;
        if (placed.Values.All(l => l.Count == 0) && !explicitlyEmpty)
        {
            warnings.Add(W(nameof(Strings.BarW_NoItems)));
            placed = Order.ToDictionary(q => q, q => Defaults.Items(q).ToList());
            layoutDefaulted = true;
        }

        var menu = ReadMenu(root["menu"], known, placed, warnings);
        var style = ReadStyle(root["style"], "style", warnings);
        var overrides = ReadOverrides(root["overrides"], known.Keys, warnings, out var spans);
        // A defaulted layout also takes the embedded overrides when none were set.
        if (layoutDefaulted && overrides.Count == 0 && spans.Count == 0) (overrides, spans) = (Defaults.Overrides, Defaults.PickerSpans);
        return new ToolbarModel(
            Layout(q => placed[q]),
            style with { Width = style.Width ?? defaults["style"]!["width"]!.GetValue<double>(), Outline = style.Outline ?? defaults["style"]!["outline"]!.GetValue<bool>(), Filled = style.Filled ?? defaults["style"]!["filled"]!.GetValue<bool>(), Fill = style.Fill ?? defaults["style"]!["fill"]!.GetValue<bool>() },
            overrides,
            buttons,
            warnings) { PickerSpans = spans, Menu = menu, Shortcuts = shortcuts };
    }

    private static JsonObject? ReadShortcuts(JsonObject root, List<ConfigWarning> warnings)
    {
        if (root["shortcuts"] is null) return null;
        if (root["shortcuts"] is JsonObject map) return ReadShortcutMap(map, warnings);
        warnings.Add(W(nameof(Strings.BarW_Object), "shortcuts"));
        return new JsonObject();
    }

    internal static JsonObject ReadShortcutMap(JsonObject map, List<ConfigWarning> warnings)
    {
        var result = new JsonObject();
        foreach (var (name, value) in map)
        {
            var id = BuiltIn.Prepend("stop").FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
            var previous = result.Select(p => p.Key).FirstOrDefault(k => k.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (previous is not null)
            {
                warnings.Add(W(nameof(Strings.Shortcuts_Duplicate), id));
                result.Remove(previous);
            }
            result[id] = value?.DeepClone();
        }
        return result;
    }

    private static (Dictionary<Quadrant, List<string>> Placed, bool ExplicitlyEmpty) ReadQuadrants(
        JsonObject root, Dictionary<string, string> known, List<ConfigWarning> warnings)
    {
        var placed = Order.ToDictionary(q => q, _ => new List<string>());
        var seen = new HashSet<string>();
        var explicitlyEmpty = true;
        foreach (var rowName in new[] { "bottom", "top" })
            if (root[rowName] is { } row && row is not JsonObject)
                warnings.Add(W(nameof(Strings.BarW_RowObject), rowName));
        foreach (var q in Order)
        {
            var rowName = q is Quadrant.BottomLeft or Quadrant.BottomCenter or Quadrant.BottomRight ? "bottom" : "top";
            var side = q is Quadrant.BottomLeft or Quadrant.TopLeft ? "left" : q is Quadrant.BottomCenter or Quadrant.TopCenter ? "center" : "right";
            if ((root[rowName] as JsonObject)?[side] is not JsonArray list)
            {
                if (side != "center") explicitlyEmpty = false; // the centre group is optional: a file without one is still an explicit empty bar
                if ((root[rowName] as JsonObject)?[side] is not null) warnings.Add(W(nameof(Strings.BarW_List), rowName + "." + side));
                continue;
            }
            if (list.Count > 0) explicitlyEmpty = false;
            if (list.Count > MaxItems) warnings.Add(W(nameof(Strings.BarW_TooMany), rowName + "." + side, MaxItems));
            foreach (var entry in list.Take(MaxItems))
            {
                if (entry is not JsonValue value || !value.TryGetValue<string>(out var s)) { warnings.Add(W(nameof(Strings.BarW_NotItemId), rowName + "." + side, Show(entry))); continue; }
                if (!known.TryGetValue(s, out var id)) warnings.Add(W(nameof(Strings.BarW_Unknown), Clean(s, MaxLabel, false)));
                else if (seen.Add(id)) placed[q].Add(id); // listed again later: the first place wins
            }
        }

        return (placed, explicitlyEmpty);
    }

    /// <summary>The "menu" list: buttons only, each once, none that is on the bar; all ignored (one warning) when no more button is placed.</summary>
    private static List<string> ReadMenu(JsonNode? node, Dictionary<string, string> known, Dictionary<Quadrant, List<string>> placed, List<ConfigWarning> warnings)
    {
        var menu = new List<string>();
        if (node is null) return menu;
        if (node is not JsonArray list) { warnings.Add(W(nameof(Strings.BarW_List), "menu")); return menu; }
        if (list.Count > MaxItems) warnings.Add(W(nameof(Strings.BarW_TooMany), "menu", MaxItems));
        var onBar = placed.Values.SelectMany(l => l).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in list.Take(MaxItems))
        {
            if (entry is not JsonValue value || !value.TryGetValue<string>(out var s)) { warnings.Add(W(nameof(Strings.BarW_NotItemId), "menu", Show(entry))); continue; }
            if (!known.TryGetValue(s, out var id)) warnings.Add(W(nameof(Strings.BarW_UnknownMenu), Clean(s, MaxLabel, false)));
            else if (Pickers.Contains(id, StringComparer.OrdinalIgnoreCase) || id.Equals(MoreId, StringComparison.OrdinalIgnoreCase))
                warnings.Add(W(nameof(Strings.BarW_MenuButtonsOnly), id));
            else if (onBar.Contains(id)) warnings.Add(W(nameof(Strings.BarW_MenuOnBar), id));
            else if (menu.Contains(id, StringComparer.OrdinalIgnoreCase)) warnings.Add(W(nameof(Strings.BarW_MenuTwice), id));
            else menu.Add(id);
        }
        if (menu.Count > 0 && !onBar.Contains(MoreId))
        {
            warnings.Add(W(nameof(Strings.BarW_MenuNoMore)));
            menu.Clear();
        }
        return menu;
    }

    private static List<CustomButton> ReadButtons(JsonNode? node, List<ConfigWarning> warnings)
    {
        var buttons = new List<CustomButton>();
        if (node is null) return buttons;
        if (node is not JsonObject all) { warnings.Add(W(nameof(Strings.BarW_Object), "buttons")); return buttons; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, def) in all)
        {
            if (buttons.Count == MaxButtons) { warnings.Add(W(nameof(Strings.BarW_TooManyButtons), MaxButtons)); break; }
            var name = Clean(id, MaxLabel, false);
            if (!IsCustomId(id))
                { warnings.Add(W(nameof(Strings.BarW_ButtonId), name, MaxId)); continue; }
            if (BuiltIn.Contains(id, StringComparer.OrdinalIgnoreCase)) { warnings.Add(W(nameof(Strings.BarW_ButtonBuiltIn), name)); continue; }
            if (!seen.Add(id)) { warnings.Add(W(nameof(Strings.Bar_DuplicateButton), name)); continue; }
            if (def is not JsonObject b) { warnings.Add(W(nameof(Strings.BarW_ButtonObject), id)); continue; }

            var label = Clean(String(b, "label", id, warnings) ?? "", MaxLabel, false);
            var quickAction = String(b, "quickAction", id, warnings) is { } qa ? Clean(qa, int.MaxValue, false) : null;
            if (quickAction is not null && !IsActionName(quickAction))
                { warnings.Add(W(nameof(Strings.BarW_ButtonAction), id, MaxActionName)); continue; }
            var text = String(b, "text", id, warnings) is { } t && Clean(t, MaxText, true) is { Length: > 0 } x ? x : null;
            var plugin = String(b, "plugin", id, warnings);
            if (b["plugin"] is not null && !Plugins.PluginCatalog.IsId(plugin))
                { warnings.Add(W(nameof(Strings.Plugin_BadButtonId), id)); continue; }
            // Only the name is checked here (Resolve reads no files): the renderer falls back to the glyph if the picture is gone.
            var iconFile = String(b, "iconFile", id, warnings);
            if (iconFile is not null && !CustomIcons.IsFileName(iconFile, id))
            {
                warnings.Add(W(nameof(Strings.BarW_ButtonIconFile), id, Show(b["iconFile"])));
                iconFile = null;
            }
            var button = new CustomButton(id, label.Length > 0 ? label : id, Icon(b["icon"], id, warnings), quickAction, text,
                text is not null && (Bool(b["send"], $"buttons.{id}.send", warnings) ?? false), iconFile,
                String(b, "shortcut", id, warnings)) { Plugin = plugin };
            if (!button.HasOneAction) { warnings.Add(W(nameof(Strings.BarW_ButtonOneOf), id)); continue; }
            buttons.Add(button);
        }
        return buttons;
    }

    /// <summary>The form of a custom button id: 1-32 ASCII letters, digits or - (built-in collisions are checked apart).
    /// "stop" and "spacer" are reserved.</summary>
    internal static bool IsCustomId(string? id) =>
        id is { Length: > 0 and <= MaxId } && id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-')
        && !id.Equals("spacer", StringComparison.OrdinalIgnoreCase) && !id.Equals("stop", StringComparison.OrdinalIgnoreCase);

    /// <summary>The name of a file in actions\ as QuickActions reads and parses it (never a path), at most 64 characters.</summary>
    internal static bool IsActionName(string name) => name.Length <= MaxActionName && Chat.QuickActions.IsName(name);

    private static string? String(JsonObject o, string key, string id, List<ConfigWarning> warnings)
    {
        if (o[key] is null) return null;
        if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        warnings.Add(W(nameof(Strings.BarW_ButtonText), $"buttons.{id}.{key}"));
        return null;
    }

    /// <summary>One Segoe Fluent Icons code: 4-6 hex digits in the private-use range E000-F8FF.</summary>
    private static string Icon(JsonNode? node, string id, List<ConfigWarning> warnings)
    {
        if (node is null) return DefaultIcon;
        if (node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length is >= 4 and <= 6 && s.All(char.IsAsciiHexDigit)
            && Convert.ToInt32(s, 16) is var code and >= 0xE000 and <= 0xF8FF)
            return code.ToString("X4");
        warnings.Add(W(nameof(Strings.BarW_ButtonIcon), $"buttons.{id}.icon", Show(node)));
        return DefaultIcon;
    }

    private static IReadOnlyDictionary<string, ButtonStyle> ReadOverrides(
        JsonNode? node, IEnumerable<string> knownIds, List<ConfigWarning> warnings, out IReadOnlyDictionary<string, int> spans)
    {
        var overrides = new Dictionary<string, ButtonStyle>(StringComparer.OrdinalIgnoreCase);
        var picked = new Dictionary<string, int>();
        spans = picked;
        if (node is null) return overrides;
        if (node is not JsonObject all) { warnings.Add(W(nameof(Strings.BarW_Object), "overrides")); return overrides; }
        var ids = knownIds.ToDictionary(id => id, StringComparer.OrdinalIgnoreCase);
        var seenPickers = new HashSet<string>();
        foreach (var (key, value) in all)
        {
            // A picker takes "span" (its width in button widths) and the look keys, whether or not it is shown.
            if (Pickers.FirstOrDefault(p => p.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } picker)
            {
                if (!seenPickers.Add(picker)) { warnings.Add(W(nameof(Strings.BarW_OverrideTwice), picker)); continue; }
                if (value is not JsonObject own) { warnings.Add(W(nameof(Strings.BarW_PickerSpanOnly), picker)); continue; }
                if (own.ContainsKey("width")) warnings.Add(W(nameof(Strings.BarW_PickerNoStyles), picker));
                if (own["span"] is not null && Span(own["span"], picker, warnings) is { } span && span != DefaultSpan(picker)) picked[picker] = span;
                var look = new ButtonStyle(null, Bool(own["outline"], $"overrides.{picker}.outline", warnings), Bool(own["filled"], $"overrides.{picker}.filled", warnings),
                    Color(own["outlineColor"], $"overrides.{picker}.outlineColor", warnings));
                if (look != new ButtonStyle()) overrides[picker] = look;
                continue;
            }
            if (!ids.TryGetValue(key, out var id)) { warnings.Add(W(nameof(Strings.BarW_OverrideNotShown), Clean(key, MaxLabel, false))); continue; }
            if (overrides.ContainsKey(id)) { warnings.Add(W(nameof(Strings.BarW_OverrideTwice), id)); continue; }
            if (ReadStyle(value, $"overrides.{id}", warnings) is var style && style != new ButtonStyle()) overrides[id] = style;
        }
        return overrides;
    }

    /// <summary>A picker's span: a whole number 1-8, else a warning and null (the default).</summary>
    private static int? Span(JsonNode? node, string picker, List<ConfigWarning> warnings)
    {
        if (node is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) && d == Math.Floor(d) && d is >= MinSpan and <= MaxSpan)
            return (int)d;
        warnings.Add(W(nameof(Strings.BarW_SpanBad), $"overrides.{picker}.span", Show(node), MinSpan, MaxSpan));
        return null;
    }

    /// <summary>A style object; a bad field is left null (inherit) with a warning. The width is a number: 0.5, 1, 2, 3 or 4.</summary>
    private static ButtonStyle ReadStyle(JsonNode? node, string where, List<ConfigWarning> warnings)
    {
        if (node is null) return new ButtonStyle();
        if (node is not JsonObject o) { warnings.Add(W(nameof(Strings.BarW_Object), where)); return new ButtonStyle(); }
        return new ButtonStyle(ReadWidth(o, where, warnings), Bool(o["outline"], $"{where}.outline", warnings), Bool(o["filled"], $"{where}.filled", warnings),
            Color(o["outlineColor"], $"{where}.outlineColor", warnings), where == "style" ? Bool(o["fill"], "style.fill", warnings) : null);
    }

    private static double? ReadWidth(JsonObject o, string where, List<ConfigWarning> warnings)
    {
        if (o["width"] is null) return null;
        if (o["width"] is JsonValue v && v.TryGetValue<double>(out var width) && IsCells(width)) return width;
        warnings.Add(W(nameof(Strings.Bar_WidthInvalid), where + ".width", Show(o["width"])));
        return null;
    }

    /// <summary>"#RRGGBB" in upper case, or null (the accent colour) for anything else: never a name, markup or a brush.</summary>
    private static string? Color(JsonNode? node, string where, List<ConfigWarning> warnings)
    {
        if (node is null) return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s) && IsColor(s)) return s.ToUpperInvariant();
        warnings.Add(W(nameof(Strings.BarW_ColorBad), where, Show(node)));
        return null;
    }

    /// <summary>Exactly "#" and six hex digits.</summary>
    internal static bool IsColor(string? s) => s is { Length: 7 } && s[0] == '#' && s.Skip(1).All(char.IsAsciiHexDigit);

    private static bool? Bool(JsonNode? node, string where, List<ConfigWarning> warnings)
    {
        if (node is null) return null;
        if (node is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        warnings.Add(W(nameof(Strings.BarW_BoolBad), where, Show(node)));
        return null;
    }

    /// <summary>Drops control characters (except line breaks and tabs in <paramref name="lines"/> text) and unpaired
    /// surrogates, trims single-line text and cuts to <paramref name="max"/> without splitting a surrogate pair.</summary>
    private static string Clean(string s, int max, bool lines)
    {
        s = LogText.Redact(s); // before any cut: a cut can drop the closing quote a secret rule needs
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(c).Append(s[++i]); continue; }
            if (char.IsSurrogate(c) || (char.IsControl(c) && !(lines && c is '\n' or '\r' or '\t'))) continue;
            sb.Append(c);
        }
        var t = lines ? sb.ToString() : sb.ToString().Trim();
        if (t.Length > max) t = t[..(char.IsHighSurrogate(t[max - 1]) ? max - 1 : max)];
        return lines ? t : t.TrimEnd();
    }

    /// <summary>A short, safe rendering of a file value for a warning.</summary>
    private static string Show(JsonNode? node) => node is null ? "null" : Clean(node.ToJsonString(), MaxLabel, false);
}
