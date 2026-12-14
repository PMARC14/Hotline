using Hotline.Core.Text.Localization;

namespace Hotline.Core.Diagnostics;

/// <summary>
/// How a hand-edited file's problems reach the user (a notice in the panel, a line in Settings): short, one line each,
/// cleaned like a log line, and only announced again when the set of problems changes.
/// </summary>
public static class ConfigProblems
{
    private const int MaxShown = 3;
    private const int MaxLength = 160;

    /// <summary>The first problems as one sentence part: "a; b; c (and 2 more)".</summary>
    public static string Summary(IReadOnlyList<string> problems)
    {
        var shown = string.Join("; ", problems.Take(MaxShown).Select(One));
        return problems.Count > MaxShown ? $"{shown} (and {problems.Count - MaxShown} more)" : shown;
    }

    /// <summary>
    /// The first <paramref name="maxShown"/> problems, then <paramref name="more"/> (a translated "(and {0} more)") for the rest.
    /// </summary>
    public static string Summary(IReadOnlyList<string> problems, int maxShown, string more)
    {
        var shown = string.Join("; ", problems.Take(maxShown).Select(One));
        return problems.Count > maxShown ? $"{shown} {string.Format(System.Globalization.CultureInfo.CurrentCulture, more, problems.Count - maxShown)}" : shown;
    }

    /// <summary>The first warnings, as <see cref="Summary(IReadOnlyList{string})"/>, in the current interface language.</summary>
    public static string Summary(IReadOnlyList<ConfigWarning> problems) =>
        Summary(problems.Select(p => p.Text()).ToList(), MaxShown, Strings.Settings_AndMore);

    /// <summary>Changes when the problems change; empty when there are none (so the notice can be taken away).</summary>
    public static string Key(string? error, IReadOnlyList<string> problems) =>
        error is null && problems.Count == 0 ? "" : Encode(error) + string.Concat(problems.Select(Encode));

    /// <summary>The same for warnings, by code and values: a change of interface language changes nothing.</summary>
    public static string Key(string? error, IReadOnlyList<ConfigWarning> problems) =>
        Key(error, problems.Select(p => p.Key).ToList());

    /// <summary>Length-prefixed, so no text can pass for a separator or for the next part.</summary>
    internal static string Encode(string? part) => part is null ? "~;" : $"{part.Length}:{part};";

    private static string One(string problem)
    {
        var text = LogText.Clean(problem).Replace("\n    ", " ").Replace('\n', ' ');
        return text.Length > MaxLength ? text[..(MaxLength - 1)] + "…" : text;
    }
}
