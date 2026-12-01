using System.Text;
using System.Text.RegularExpressions;

namespace Hotline.Core.Text;

/// <summary>A short plain-text preview of an answer for a Windows notification (no Markdown, code or formulas).</summary>
public static partial class NotificationText
{
    public static string Snippet(string markdown, int max = 140)
    {
        var s = CodeBlock().Replace(markdown ?? "", " ");
        s = MathBlock().Replace(s, " ");
        s = Link().Replace(s, "$1");
        s = Marks().Replace(s, "");
        s = Control().Replace(s, " ");
        s = Space().Replace(s, " ").Trim();
        if (s.Length <= max) return s;
        var cut = char.IsHighSurrogate(s[max - 1]) ? max - 1 : max; // don't split an emoji (the XML would be invalid)
        return s[..cut].TrimEnd() + "…";
    }

    /// <summary>
    /// A finished answer as a screen reader should hear it: the words and code without Markdown marks, link text without the
    /// address, cut at about <paramref name="max"/> characters (at a word) with <paramref name="more"/> after it.
    /// </summary>
    public static string Spoken(string markdown, int max, string more)
    {
        if (max <= 0) return "";
        // One pass over the lines (no pattern spans lines, so nothing backtracks over a long answer): code inside a fence
        // (``` or ~~~) stays as written, table divider rows and drawings go, the rest loses its Markdown.
        var lines = new List<string>();
        string? fence = null;
        var inDrawing = false;
        foreach (var raw in (markdown ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var start = line.TrimStart(' ', '\t');
            var marker = start.StartsWith("```", StringComparison.Ordinal) ? "```" : start.StartsWith("~~~", StringComparison.Ordinal) ? "~~~" : null;
            if (marker is not null && (fence is null || marker == fence)) { fence = fence is null ? marker : null; continue; }
            if (fence is not null) { lines.Add(line); continue; }
            if (inDrawing || start.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            {
                inDrawing = !line.Contains("</svg>", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (TableDivider().IsMatch(line)) continue;
            lines.Add(ProseLine(line));
        }
        // A pause (". ") between lines that don't end a sentence themselves, so headings and list items don't run together.
        var sb = new StringBuilder();
        foreach (var l in lines)
        {
            var text = Space().Replace(Control().Replace(l, " "), " ").Trim();
            if (text.Length == 0) continue;
            if (sb.Length > 0) sb.Append(".!?:;,".Contains(sb[^1]) ? " " : ". ");
            sb.Append(text);
        }
        var s = sb.ToString();
        if (s.Length <= max) return s;
        var cut = s.LastIndexOf(' ', max);
        if (cut < max / 2) cut = char.IsHighSurrogate(s[max - 1]) ? max - 1 : max;
        return s[..cut].TrimEnd() + " " + more;
    }

    /// <summary>A prose line: inline code as written; elsewhere links keep their text and Markdown marks go.</summary>
    private static string ProseLine(string line)
    {
        var sb = new StringBuilder();
        var pos = 0;
        foreach (Match m in InlineCode().Matches(line))
        {
            sb.Append(Plain(line[pos..m.Index], atLineStart: pos == 0)).Append(m.Groups[1].Value);
            pos = m.Index + m.Length;
        }
        return sb.Append(Plain(line[pos..], atLineStart: pos == 0)).ToString();
    }

    private static string Plain(string text, bool atLineStart) =>
        (atLineStart ? Marks() : InlineMarks()).Replace(Link().Replace(text, "$1"), "");

    [GeneratedRegex(@"```.*?(```|$)", RegexOptions.Singleline)] private static partial Regex CodeBlock();
    [GeneratedRegex(@"`([^`]+)`")] private static partial Regex InlineCode();
    [GeneratedRegex(@"^[ \t]*\|?[ \t]*:?-{3,}:?[ \t]*(\|[ \t]*:?-{3,}:?[ \t]*)*\|?[ \t]*$")] private static partial Regex TableDivider();
    [GeneratedRegex(@"[*`~|]|(?<!\w)_+|_+(?!\w)")] private static partial Regex InlineMarks();
    [GeneratedRegex(@"\$\$.*?(\$\$|$)", RegexOptions.Singleline)] private static partial Regex MathBlock();
    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")] private static partial Regex Link();
    // Emphasis underscores only at word edges, so snake_case names survive.
    [GeneratedRegex(@"(?m)^\s{0,3}(#{1,6}\s+|>\s?|[-*+]\s+|\d+[.)]\s+|\|)|[*`~|]|(?<!\w)_+|_+(?!\w)")] private static partial Regex Marks();
    // Not allowed in XML (toast content), and terminal escapes from CLI errors: ESC [ ... letter.
    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]|[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]")] private static partial Regex Control();
    [GeneratedRegex(@"\s+")] private static partial Regex Space();
}
