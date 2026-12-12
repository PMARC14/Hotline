using Hotline.Core.Chat;

namespace Hotline.Core.Backends.Api;

/// <summary>Shaping a conversation for the chat APIs (see <see cref="ApiCommon"/>).</summary>
public static partial class ApiCommon
{
    /// <summary>
    /// Merges consecutive messages of the same role (e.g. a question whose answer was cancelled, then the next
    /// question): Anthropic and Gemini require alternating turns.
    /// </summary>
    public static IReadOnlyList<ChatMessage> Alternating(IReadOnlyList<ChatMessage> conversation)
    {
        var result = new List<ChatMessage>();
        foreach (var original in conversation)
        {
            var m = original.Role == ChatRole.Assistant ? original with { Text = ToolLoop.StripNotes(original.Text) } : original;
            if (result.Count > 0 && result[^1].Role == m.Role)
            {
                var last = result[^1];
                var text = string.Join("\n\n", new[] { last.Text, m.Text }.Where(t => t.Length > 0));
                result[^1] = last with { Text = text, Attachments = [.. last.Attachments, .. m.Attachments] };
            }
            else result.Add(m);
        }
        return result;
    }

    public static string WithTextFiles(ChatMessage m) => ApiRequestPolicy.WithTextFiles(m);
}
