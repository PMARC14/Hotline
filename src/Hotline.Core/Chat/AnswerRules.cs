namespace Hotline.Core.Chat;

/// <summary>Which answers count, moved out of the App unchanged.</summary>
public static class AnswerRules
{
    /// <summary>A real answer, not the self-test's ("st-") or the demo's ("demo-"): only real ones notify.</summary>
    public static bool IsReal(string answerId) =>
        !answerId.StartsWith("st-", StringComparison.Ordinal) && !answerId.StartsWith("demo-", StringComparison.Ordinal);

    /// <summary>Copy last answer: the text of the latest answer that finished, has text and wasn't replaced (a retry); null when none.</summary>
    public static string? LastCopyable(IEnumerable<(bool Superseded, bool Completed, string Text)> answers) =>
        answers.LastOrDefault(a => !a.Superseded && a.Completed && a.Text.Length > 0) is { Text.Length: > 0 } hit ? hit.Text : null;
}
