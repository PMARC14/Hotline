using System.Globalization;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Diagnostics;

/// <summary>
/// One problem found in a hand-edited file (toolbar.json, mcp.json, settings tool rules): a resource key and the values
/// for its {0}… placeholders, turned into text only when shown. <see cref="Text()"/> follows the current interface
/// language, <see cref="English"/> is for logs and support bundles. <see cref="Code"/> is the stable, machine-readable
/// name ("toolbar.noItems", "shortcuts.duplicate"), derived one-to-one from the key. Two warnings are equal when key and
/// values are; the text never takes part.
/// </summary>
public sealed record ConfigWarning(string ResourceKey, IReadOnlyList<object?> Args)
{
    /// <summary>A warning from a key of <see cref="Strings"/> (pass <c>nameof(Strings.X)</c>) and its placeholder values.</summary>
    public static ConfigWarning Of(string resourceKey, params object?[] args) => new(resourceKey, args);

    /// <summary>The stable code: <see cref="CodeFor"/> of <see cref="ResourceKey"/>.</summary>
    public string Code => CodeFor(ResourceKey);

    /// <summary>The text in the current interface language, numbers in the current formats (as <see cref="L.F"/>).</summary>
    public string Text() => Render(CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);

    /// <summary>The text in <paramref name="culture"/>, which also formats the numbers.</summary>
    public string Text(CultureInfo culture) => Render(culture, culture);

    /// <summary>The English text (the neutral resources, invariant formats): for logs and support bundles.</summary>
    public string English => Text(CultureInfo.InvariantCulture);

    /// <summary>"code: English text", the form logs and support bundles record.</summary>
    public string LogText => $"{Code}: {English}";

    /// <summary>Code and values, language-free: what deduplication compares.</summary>
    public string Key => ConfigProblems.Encode(Code) + string.Concat(Args.Select(a => ConfigProblems.Encode(a is null ? null : Convert.ToString(a, CultureInfo.InvariantCulture))));

    public override string ToString() => LogText;

    public bool Equals(ConfigWarning? other) =>
        other is not null && ResourceKey == other.ResourceKey && Args.SequenceEqual(other.Args);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ResourceKey);
        foreach (var a in Args) hash.Add(a);
        return hash.ToHashCode();
    }

    private string Render(CultureInfo language, CultureInfo formats)
    {
        var format = Strings.ResourceManager.GetString(ResourceKey, language) ?? ResourceKey;
        return Args.Count == 0 ? format : string.Format(formats, format, [.. Args]);
    }

    private static readonly (string Prefix, string Family)[] Families =
        [("BarW_", "toolbar."), ("Bar_", "toolbar."), ("Shortcuts_", "shortcuts."), ("Mcp_", "mcp."), ("Plugin_", "plugin.")];

    /// <summary>The code for a resource key: its family ("BarW_"/"Bar_" → "toolbar.", "Shortcuts_" → "shortcuts.",
    /// "Mcp_" → "mcp.", "Plugin_" → "plugin.") and the rest with a lower-case first letter ("BarW_NoItems" → "toolbar.noItems").</summary>
    public static string CodeFor(string resourceKey)
    {
        foreach (var (prefix, family) in Families)
            if (resourceKey.StartsWith(prefix, StringComparison.Ordinal) && resourceKey.Length > prefix.Length)
                return family + LowerFirst(resourceKey[prefix.Length..]);
        return LowerFirst(resourceKey);
    }

    private static string LowerFirst(string s) => char.ToLowerInvariant(s[0]) + s[1..];
}
