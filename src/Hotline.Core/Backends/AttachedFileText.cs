using System.Text.RegularExpressions;

namespace Hotline.Core.Backends;

/// <summary>
/// How an attached text file is sent to every backend: a header line, then the content in a code fence. The fence is
/// longer than any run of backticks in the content (the markdown rule), so a file holding its own ``` can't close it.
/// <see cref="CliTranscripts"/> strips it again when a chat is reopened.
/// </summary>
public static partial class AttachedFileText
{
    public static string Wrap(string name, string content)
    {
        var fence = new string('`', Math.Max(3, LongestBacktickRun(content) + 1));
        return $"Attached file {name}:\n{fence}\n{content}\n{fence}\n\n";
    }

    /// <summary>Removes every wrapped file from <paramref name="text"/> (line endings already "\n"), handing each name on.</summary>
    public static string Strip(string text, Action<string> name) => Wrapped().Replace(text, m => { name(m.Groups[1].Value); return ""; });

    /// <summary>Looks for a transcript marker outside wrapped files and returns its offset in the original text.</summary>
    internal static int LastIndexOutsideFiles(string text, string marker)
    {
        var last = text.LastIndexOf(marker, StringComparison.Ordinal);
        if (last < 0) return -1;

        var outside = -1;
        var start = 0;
        foreach (Match file in Wrapped().Matches(text))
        {
            if (last < file.Index) break;
            var beforeFile = text.AsSpan(start, file.Index - start).LastIndexOf(marker, StringComparison.Ordinal);
            if (beforeFile >= 0) outside = start + beforeFile;
            start = file.Groups["separator"].Index;
        }
        return last >= start ? last : outside;
    }

    internal static int LongestBacktickRun(string s)
    {
        int longest = 0, run = 0;
        foreach (var c in s)
        {
            run = c == '`' ? run + 1 : 0;
            if (run > longest) longest = run;
        }
        return longest;
    }

    // The closing fence is the opening one (backreference), on its own line.
    [GeneratedRegex(@"Attached file ([^\n]+):\n(`{3,})\n[\s\S]*?\n\2(?<separator>\n\n?)")]
    private static partial Regex Wrapped();
}
