using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Text.Localization;
using Hotline.Core.Settings;

namespace Hotline.Core.Windowing;

/// <summary>Writing the model as a v3 toolbar.json (what Settings saves).</summary>
public sealed partial record ToolbarModel
{
    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Str(string s) => JsonSerializer.Serialize(s, WriteOptions);

    /// <summary>The style fields, with numeric widths; invalid widths are left out.</summary>
    private static IEnumerable<string> StyleParts(ButtonStyle s)
    {
        if (s.Width is { } w && IsCells(w))
            yield return "\"width\": " + w.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        if (s.Fill is { } fill) yield return $"\"fill\": {(fill ? "true" : "false")}";
        if (s.Outline is { } outline) yield return $"\"outline\": {(outline ? "true" : "false")}";
        if (s.Filled is { } filled) yield return $"\"filled\": {(filled ? "true" : "false")}";
        if (s.OutlineColor is { } c) yield return $"\"outlineColor\": {Str(c)}";
    }

    private static string StyleText(ButtonStyle s) => "{ " + string.Join(", ", StyleParts(s)) + " }";

    private static string ButtonText(CustomButton b) =>
        $"{{ \"label\": {Str(b.Label)}, \"icon\": {Str(b.Icon)}, " + (b.IconFile is { } file ? $"\"iconFile\": {Str(file)}, " : "")
        + ((b.RequestedShortcut ?? b.Shortcut) is { Length: > 0 } shortcut ? $"\"shortcut\": {Str(shortcut)}, " : "")
        + (b.Plugin is { } plugin ? $"\"plugin\": {Str(plugin)} }}" : b.QuickAction is { } qa ? $"\"quickAction\": {Str(qa)} }}"
            : $"\"text\": {Str(b.Text!)}, \"send\": {(b.Send ? "true" : "false")} }}");

    private static string Entries<T>(IEnumerable<(string Key, T Value)> entries, Func<T, string> text) =>
        entries.Any() ? "{\n" + string.Join(",\n", entries.Select(e => $"    {Str(e.Key)}: {text(e.Value)}")) + "\n  }" : "{}";

    /// <summary>The "overrides" entries as written: the buttons' styles, then the pickers' span and look (no width).</summary>
    private IEnumerable<(string Key, string Value)> OverrideTexts() =>
        Overrides.Where(o => !Pickers.Contains(o.Key, StringComparer.OrdinalIgnoreCase)).Select(o => (o.Key, StyleText(o.Value)))
            .Concat(Pickers.Select(p => (Key: p, Parts: PickerParts(p))).Where(p => p.Parts.Count > 0).Select(p => (p.Key, "{ " + string.Join(", ", p.Parts) + " }")));

    private List<string> PickerParts(string picker) =>
    [
        .. PickerSpans.TryGetValue(picker, out var n) && n != DefaultSpan(picker) ? [$"\"span\": {n}"] : Array.Empty<string>(),
        .. Overrides.TryGetValue(picker, out var look) ? StyleParts(look with { Width = null }) : [],
    ];

    /// <summary>The model as a v3 file (what Settings saves; the renderer never writes).</summary>
    public string ToJson()
    {
        string Row(Quadrant left, Quadrant center, Quadrant right) =>
            $"{{ \"left\": [{string.Join(", ", Items(left).Select(Str))}], \"center\": [{string.Join(", ", Items(center).Select(Str))}], "
            + $"\"right\": [{string.Join(", ", Items(right).Select(Str))}] }}";
        return $$"""
            {
              "version": {{CurrentVersion}},
              "shortcuts": {{Shortcuts?.ToJsonString(WriteOptions) ?? "{}"}},
              "top": {{Row(Quadrant.TopLeft, Quadrant.TopCenter, Quadrant.TopRight)}},
              "bottom": {{Row(Quadrant.BottomLeft, Quadrant.BottomCenter, Quadrant.BottomRight)}},
              "menu": [{{string.Join(", ", Menu.Select(Str))}}],
              "style": {{StyleText(Style)}},
              "overrides": {{Entries(OverrideTexts(), text => text)}},
              "buttons": {{Entries(Buttons.Select(b => (b.Id, b)), ButtonText)}}
            }
            """;
    }
}
