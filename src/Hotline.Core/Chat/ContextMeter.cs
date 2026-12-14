namespace Hotline.Core.Chat;

/// <summary>
/// What a backend says the last turn used: <paramref name="Tokens"/> in the model's context (the prompt with the whole chat,
/// plus the answer), and the window when it says (Claude Code does).
/// </summary>
public sealed record TokenUsage(int Tokens, int? Window);

/// <summary>
/// The context meter: how full the model's context window is. A backend's own count (the last turn's usage) is used while
/// the chat is as it was then; otherwise, and for backends that report nothing, an estimate from the messages
/// (about four characters a token, a fixed cost per image, a PDF by its size) that leaves out the backend's own instructions and tools.
/// The window: what the backend reports, else the connection's <c>contextWindow</c>, else a guess from the model name.
/// </summary>
public static class ContextMeter
{
    /// <summary>The estimate's cost of one image (a large picture on Claude is about 1,600 tokens).</summary>
    public const int ImageTokens = 1_600;

    /// <summary>
    /// The most one PDF adds to the estimate. A PDF counts a token per three bytes up to this: a text page is about 1,500–3,000
    /// tokens on Claude, and a large file is mostly pictures and fonts, so its size alone overstates it badly. A page count
    /// would be closer but needs parsing the file; the backend's own count replaces the estimate after the answer anyway.
    /// </summary>
    public const int MaxDocumentTokens = 100_000;

    public enum Level { Ok, High, Full }

    /// <summary>The last reported usage, the connection that reported it, how many messages the chat had then and the model
    /// it ran on (null: the connection's default, or not known).</summary>
    public sealed record Report(TokenUsage Usage, string BackendId, int MessageCount, string? Model = null);

    /// <summary>A reading: <paramref name="Window"/> null when unknown (the meter shows tokens only).</summary>
    public sealed record Reading(int Tokens, int? Window, bool Estimated)
    {
        public double? Fraction => Window is > 0 and var w ? (double)Tokens / w : null;
        public Level LevelOf => Fraction switch { >= 0.95 => Level.Full, >= 0.8 => Level.High, _ => Level.Ok };
    }

    /// <param name="capabilities">The active backend's: the chat is counted as the send path sends it to that backend
    /// (<see cref="PdfPagePlan.Outgoing"/>: a PDF or its pages, without what it can't take). Null counts everything: nothing
    /// is known yet.</param>
    public static int Estimate(IEnumerable<ChatMessage> messages, BackendCapabilities? capabilities = null)
    {
        long chars = 0, images = 0, documents = 0;
        var counted = capabilities is null ? messages : PdfPagePlan.Outgoing(messages.ToArray(), capabilities);
        foreach (var m in counted)
        {
            chars += m.Text.Length;
            foreach (var a in m.Attachments)
                switch (a.Kind)
                {
                    case AttachmentKind.Image: images++; break;
                    case AttachmentKind.Document: documents += Math.Min(a.Data.LongLength / 3, MaxDocumentTokens); break;
                    default: chars += a.Data.Length; break; // UTF-8 bytes: close enough to characters for an estimate
                }
        }
        return (int)Math.Min(int.MaxValue, (chars + 3) / 4 + images * ImageTokens + documents);
    }

    public static int? WindowFor(string? model, int? configured, int? reported)
    {
        if (reported is > 0) return reported;
        if (configured is > 0) return configured;
        if (string.IsNullOrWhiteSpace(model)) return null;
        var m = model.Trim().ToLowerInvariant();
        if (m.Contains("[1m]", StringComparison.Ordinal)) return 1_000_000;
        // A starting point for well-known families; a connection's contextWindow overrides it.
        if (m.StartsWith("claude", StringComparison.Ordinal) || m is "opus" or "sonnet" or "haiku" or "default") return 200_000;
        if (m.StartsWith("gemini", StringComparison.Ordinal)) return 1_048_576;
        if (m.StartsWith("gpt-5", StringComparison.Ordinal)) return 400_000;
        return null;
    }

    /// <param name="capabilities">See <see cref="Estimate"/>.</param>
    /// <param name="last">The controller's <see cref="ChatController.LastUsage"/>.</param>
    /// <param name="window">The window for the chat's connection when nothing was reported (<see cref="WindowFor"/>).</param>
    /// <param name="model">The model chosen now. After a switch, the count stays (the same chat, counted by another model, so
    /// an estimate) but the reported window was the old model's: <paramref name="window"/> is used instead. Picking by name
    /// the model the default already was also counts as a switch (Hotline can't tell); the next answer reports again.</param>
    public static Reading Read(IReadOnlyList<ChatMessage> messages, Report? last, string backendId, int? window, string? model = null, BackendCapabilities? capabilities = null)
    {
        if (last is not null && string.Equals(last.BackendId, backendId, StringComparison.OrdinalIgnoreCase) && last.MessageCount <= messages.Count)
        {
            var added = last.MessageCount == messages.Count ? 0 : Estimate(messages.Skip(last.MessageCount), capabilities);
            var switched = !string.Equals(NoBlank(last.Model), NoBlank(model), StringComparison.OrdinalIgnoreCase);
            var reported = switched ? null : last.Usage.Window;
            return new Reading(last.Usage.Tokens + added, reported is > 0 ? reported : window, Estimated: added > 0 || switched);
        }
        return new Reading(Estimate(messages, capabilities), window, Estimated: true);
    }

    private static string? NoBlank(string? model) => string.IsNullOrWhiteSpace(model) ? null : model.Trim();
}
