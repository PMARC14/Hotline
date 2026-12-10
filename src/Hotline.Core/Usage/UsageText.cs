using System.Globalization;
using System.Text;

namespace Hotline.Core.Usage;

/// <summary>Text from a CLI's or server's usage report: shown on one line, so it is cleaned and cut.</summary>
public static partial class UsageText
{
    public const int MaxLabel = 40;

    /// <summary>One plain line: control characters, direction marks and line breaks removed, runs of spaces made one,
    /// cut to <paramref name="max"/> characters without splitting a character.</summary>
    public static string Plain(string? text, int max = MaxLabel)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, max * 2));
        foreach (var c in text)
        {
            var cat = char.GetUnicodeCategory(c);
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
            else if (cat == UnicodeCategory.Format && !char.IsSurrogate(c)) continue; // direction marks, zero-width characters
            else sb.Append(c);
        }
        var plain = sb.ToString().Trim();
        if (plain.Length <= max) return plain;
        var cut = new StringBuilder();
        var e = StringInfo.GetTextElementEnumerator(plain);
        while (e.MoveNext() && cut.Length + e.GetTextElement().Length <= max) cut.Append(e.GetTextElement());
        return cut.ToString().TrimEnd();
    }
}
