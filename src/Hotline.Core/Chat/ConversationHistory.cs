using Hotline.Core.Diagnostics;

namespace Hotline.Core.Chat;

/// <summary>Loads saved conversations and keeps their transcripts and records up to date.</summary>
internal sealed class ConversationHistory(HistoryStore? history, Func<string, IChatBackend?> resolveBackend, TimeProvider clock, FileLog log)
{
    internal sealed record RestoredConversation(ChatMessage[] Messages, string Title, CliSession? Session, string? SessionBackendId);

    public Func<string, string, CancellationToken, Task<IReadOnlyList<HistoryStore.Entry>?>>? CliTranscript { get; set; }

    public async Task<RestoredConversation?> LoadAsync(string conversationId, CancellationToken ct)
    {
        (ChatMessage[] Messages, string Title) transcript;
        HistoryStore.Meta? meta;
        try
        {
            (transcript, meta) = await Task.Run(() =>
            {
                var entries = history?.Load(conversationId, ct) ?? [];
                ct.ThrowIfCancellationRequested();
                var record = history?.LoadMeta(conversationId);
                return (PrepareTranscript(entries, record?.Title, ct), record);
            }, ct).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ct.ThrowIfCancellationRequested();
            log.Error($"could not read conversation {conversationId}", ex);
            return null;
        }

        ct.ThrowIfCancellationRequested();
        var session = meta is { SessionId: { } sid, BackendId: { } owner } && resolveBackend(owner) is not null
            ? new CliSession(sid, meta.WorkingDirectory ?? "") : null;
        // A record-only chat can show the messages from the CLI's own history.
        if (transcript.Messages.Length == 0 && session is not null && CliTranscript is { } load)
        {
            var fromCli = await load(meta!.BackendId!, session.Id, ct);
            ct.ThrowIfCancellationRequested();
            if (fromCli is { Count: > 0 })
                transcript = await Task.Run(() => PrepareTranscript(fromCli, meta.Title, ct), ct);
        }

        ct.ThrowIfCancellationRequested();
        var (messages, title) = transcript;
        return messages.Length == 0 && session is null
            ? null : new RestoredConversation(messages, title, session, session is null ? null : meta!.BackendId);
    }

    private static (ChatMessage[] Messages, string Title) PrepareTranscript(IReadOnlyList<HistoryStore.Entry> entries,
        string? title, CancellationToken ct)
    {
        var messages = new ChatMessage[entries.Count];
        string? firstUserText = null;
        for (var i = 0; i < entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var e = entries[i];
            if (e.Role == ChatRole.User) firstUserText ??= e.Text;
            messages[i] = e.ToMessage();
        }
        ct.ThrowIfCancellationRequested();
        return (messages, title is { Length: > 0 } ? title : HistoryStore.TitleOf(firstUserText ?? ""));
    }

    public async Task<bool> RewindHistoryAsync(string conversationId, string fromMessageId, IReadOnlyList<ChatMessage> messages, int keptCount)
    {
        if (history is null) return true;
        try
        {
            await history.TruncateFromAsync(conversationId, fromMessageId, messages.Take(keptCount).Select(m => m.Id).ToHashSet())
                .ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.ContinueOnCapturedContext); // the record update below runs on the chat's thread
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("history rewind failed");
            return false;
        }

        var hasTranscript = File.Exists(history.PathFor(conversationId));
        try
        {
            // A record-only chat keeps the old CLI session until the replacement turn names its own.
            if (history.LoadMeta(conversationId) is { } meta)
                history.SaveMeta(conversationId, meta with
                {
                    Title = keptCount == 0 ? "" : meta.Title,
                    MessageCount = keptCount,
                    SessionId = hasTranscript ? null : meta.SessionId,
                    WorkingDirectory = hasTranscript ? null : meta.WorkingDirectory,
                });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("history record rewind failed");
            return hasTranscript; // the transcript is already rewound
        }
        return true;
    }

    public int Keep(string conversationId, ChatMessage user, string assistantId, IChatBackend backend, string text, bool completed,
        bool transcript, bool hasWholeTranscript, List<ChatMessage> messages)
    {
        var keepReply = completed || text.Length > 0;
        // The chat moved here from a connection Hotline kept only the record for: save the earlier turns first, or the
        // reopened chat would start at this one.
        if (transcript && hasWholeTranscript && history is not null && !File.Exists(history.PathFor(conversationId)))
            foreach (var earlier in messages.TakeWhile(m => !ReferenceEquals(m, user))) TryHistory(conversationId, earlier);
        if (transcript) TryHistory(conversationId, user);
        if (keepReply)
        {
            var assistant = new ChatMessage(assistantId, ChatRole.Assistant, text, [], clock.GetUtcNow(), backend.Id) { Completed = completed };
            messages.Add(assistant);
            if (transcript) TryHistory(conversationId, assistant);
        }
        return keepReply ? 2 : 1;
    }

    /// <summary>The chat's record: what Recent chats lists and what resuming its CLI conversation needs.</summary>
    public void TryMeta(string conversationId, IReadOnlyList<ChatMessage> messages, CliSession? session, string backendId, int added)
    {
        if (history is null) return;
        try
        {
            var previous = history.LoadMeta(conversationId);
            var first = messages.FirstOrDefault(m => m.Role == ChatRole.User && m.Text.Trim().Length > 0)?.Text;
            var title = previous?.Title is { Length: > 0 } kept ? kept : HistoryStore.TitleOf(first ?? "");
            var count = Math.Max(messages.Count, (previous?.MessageCount ?? 0) + added); // the panel may hold only this session's part
            history.SaveMeta(conversationId, new HistoryStore.Meta(title, clock.GetUtcNow(), backendId, session?.Id, session?.WorkingDirectory, count,
                previous?.Pinned == true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            log.Error("history record write failed", ex);
        }
    }

    private void TryHistory(string conversationId, ChatMessage m)
    {
        try { history?.Append(conversationId, m); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error("history write failed", ex); }
    }
}
