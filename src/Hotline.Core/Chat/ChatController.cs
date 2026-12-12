using System.Text;
using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Chat;

/// <summary>
/// Owns the current conversation and streams replies from the selected backend. Single-threaded by
/// design: call from the UI thread; events are raised on the caller's synchronization context.
/// A CLI connection reports the conversation it keeps in its own history (<see cref="CliSession"/>): the controller
/// remembers it per chat (history record), hands it back so the chat resumes there, and drops it on New chat.
/// <paramref name="keepTranscript"/> decides per connection whether Hotline also keeps the messages (default: yes).
/// </summary>
public sealed class ChatController(Func<string, IChatBackend?> resolveBackend, HistoryStore? history, TimeProvider clock, FileLog log,
    Func<string, bool>? keepTranscript = null)
{
    private readonly List<ChatMessage> _messages = [];
    private CliSession? _session;
    private string? _sessionBackendId;
    private bool _partial; // reopened from a record only: the earlier messages are in the CLI, not here
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _resumeCts;
    /// <summary>The question that can still be retried, with the same id the panel shows for it.</summary>
    public ChatMessage? FailedQuestion { get; private set; }

    /// <summary>The last finished turn's usage as its backend counted it (null: none since the chat began, reopened or rewound).</summary>
    public ContextMeter.Report? LastUsage { get; private set; }

    /// <summary>The model a connection uses now (null: its default), noted with each reported usage (the context meter).</summary>
    public Func<string, string?>? ModelOf { get; init; }
    /// <summary>Gets the limits each answer reported (null: no usage meter).</summary>
    public Usage.UsageMeter? UsageMeter { get; init; }

    public event Action<ChatEvent>? Event;
    public string ConversationId { get; private set; } = Ids.New();
    private string _backendId = "";
    public long DestinationVersion { get; private set; }
    public string BackendId
    {
        get => _backendId;
        set
        {
            if (string.Equals(_backendId, value, StringComparison.OrdinalIgnoreCase)) return;
            CancelResume();
            _backendId = value;
            DestinationVersion++;
        }
    }
    public IReadOnlyList<ChatMessage> Messages => _messages;
    public bool IsRewinding { get; private set; }
    public bool IsBusy => _cts is not null || IsRewinding;
    /// <summary>The CLI conversation this chat lives in, and its connection (null: none yet, or not a CLI chat).</summary>
    public (CliSession Session, string BackendId)? CurrentSession => _session is { } s && _sessionBackendId is { } b ? (s, b) : null;
    /// <summary>False when the chat was reopened from a record only (its earlier messages are in the CLI's history).</summary>
    public bool HasWholeTranscript => !_partial;
    /// <summary>What the selected connection accepts (null when it isn't available).</summary>
    public BackendCapabilities? CurrentCapabilities => resolveBackend(BackendId)?.Capabilities;

    public bool CanAccept(IReadOnlyList<Attachment> attachments, out string? reason) =>
        CanAccept(attachments, resolveBackend(BackendId), out reason);

    private static bool CanAccept(IReadOnlyList<Attachment> attachments, IChatBackend? backend, out string? reason)
    {
        reason = null;
        if (backend is null) return true; // SendAsync reports the missing backend
        if (!backend.Capabilities.Images && attachments.Any(a => a.Kind == AttachmentKind.Image))
            reason = L.F(Strings.Chat_NoImages, backend.DisplayName);
        else if (!backend.Capabilities.TextFiles && attachments.Any(a => a.Kind == AttachmentKind.Text))
            reason = L.F(Strings.Chat_NoFiles, backend.DisplayName);
        return reason is null;
    }

    public Task SendAsync(string text, IReadOnlyList<Attachment> attachments) => SendCoreAsync(text.Trim(), attachments, announce: true);

    public Task RetryAsync(string questionId, IReadOnlyList<Attachment>? prepared = null) =>
        FailedQuestion is { } question && question.Id == questionId
            ? SendCoreAsync(question.Text, prepared ?? question.Attachments, announce: false, question.Id)
            : Task.CompletedTask;

    /// <summary>
    /// Edit and resend: whether the user message <paramref name="userMessageId"/> can be replaced (never while answering
    /// or opening a chat; never in a chat reopened from a record only, whose earlier turns live in the CLI).
    /// </summary>
    public bool CanRewind(string userMessageId, out string? reason)
    {
        reason = null;
        if (IsBusy || _resumeCts is not null) { reason = Strings.Recent_Busy; return false; }
        if (_partial) { reason = Strings.Chat_RewindRecordOnly; return false; }
        return _messages.Any(m => m.Id == userMessageId && m.Role == ChatRole.User);
    }

    /// <summary>
    /// Regenerate: whether the question before the answer <paramref name="answerId"/> (null: the last answer) can be sent
    /// again as it was. A failed last turn is Retry's.
    /// </summary>
    public bool CanRegenerate(string? answerId, out string? reason)
    {
        reason = null;
        if (_partial) { reason = Strings.Chat_RewindRecordOnly; return false; }
        if (QuestionFor(answerId) is not { } question || !CanRewind(question.Id, out reason)) return false;
        if (question.MissingAttachments.Count > 0)
        {
            reason = L.F(Strings.Chat_RegenerateMissingFiles, string.Join(", ", question.MissingAttachments));
            return false;
        }
        // Checked before the rewind: the connection may have changed since, and a refusal must not cost the old answer.
        return CanAccept(question.Attachments, out reason);
    }

    private ChatMessage? QuestionFor(string? answerId)
    {
        if (answerId is null)
            return FailedQuestion is null ? _messages.LastOrDefault(m => m.Role == ChatRole.User) : null;
        var index = _messages.FindIndex(m => m.Id == answerId && m.Role == ChatRole.Assistant);
        return index > 0 && _messages[index - 1].Role == ChatRole.User ? _messages[index - 1] : null;
    }

    /// <summary>Drops the answer (null: the last one) and everything after it, and asks its question again with the same attachments.</summary>
    public Task<bool> RegenerateAsync(string? answerId = null, Action? commitDraft = null) => CanRegenerate(answerId, out _) && QuestionFor(answerId) is { } question
        ? RewindAndSendAsync(question.Id, question.Typed ?? question.Text, question.Attachments, commitDraft)
        : Task.FromResult(false);

    /// <summary>
    /// Edit and resend, regenerate: drops the user message <paramref name="userMessageId"/> and everything after it (from
    /// the panel and the saved transcript), then sends <paramref name="text"/> in its place. A CLI chat continues in a new
    /// CLI conversation that gets the kept turns replayed: its old one still holds the dropped turns.
    /// </summary>
    /// <returns>False when nothing was rewound (see <see cref="CanRewind"/>).</returns>
    public async Task<bool> RewindAndSendAsync(string userMessageId, string text, IReadOnlyList<Attachment> attachments, Action? commitDraft = null)
    {
        text = text.Trim();
        if (!CanRewind(userMessageId, out _) || (text.Length == 0 && attachments.Count == 0) || !CanAccept(attachments, out _)) return false;
        var backendId = BackendId;
        var index = _messages.FindIndex(m => m.Id == userMessageId);
        IsRewinding = true;
        try
        {
            if (!await RewindHistoryAsync(ConversationId, userMessageId, index)) return false;
            _messages.RemoveRange(index, _messages.Count - index);
            FailedQuestion = null;
            LastUsage = null;
            _session = null;
            _sessionBackendId = null;
            DestinationVersion++;
            commitDraft?.Invoke();
            Emit(new ConversationRewound(userMessageId));
        }
        finally { IsRewinding = false; }
        await SendCoreAsync(text, attachments, announce: true, backendId: backendId);
        return true;
    }

    private async Task<bool> RewindHistoryAsync(string conversationId, string fromMessageId, int keptCount)
    {
        if (history is null) return true;
        try
        {
            await history.TruncateFromAsync(conversationId, fromMessageId, _messages.Take(keptCount).Select(m => m.Id).ToHashSet())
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

    public void Cancel() => _cts?.Cancel();

    public void CancelResume() => _resumeCts?.Cancel();

    public void NewChat()
    {
        if (IsRewinding) return;
        DestinationVersion++;
        CancelResume();
        var oldTurn = _cts;
        _cts = null; // supersede the old turn now: a send right after must not be swallowed while it unwinds
        oldTurn?.Cancel();
        _messages.Clear();
        FailedQuestion = null;
        LastUsage = null;
        _session = null; // a new chat is a new conversation for every connection, CLIs included
        _sessionBackendId = null;
        _partial = false;
        ConversationId = Ids.New();
        Emit(new ConversationReset());
    }

    /// <summary>
    /// (connection id, CLI session id) → that conversation's messages from the CLI's own history, or null (set by the
    /// app; see CliTranscripts and chat.cliTranscripts). Used when reopening a chat Hotline kept only a record of.
    /// </summary>
    public Func<string, string, CancellationToken, Task<IReadOnlyList<HistoryStore.Entry>?>>? CliTranscript { get; set; }

    /// <summary>
    /// Continues a saved conversation: its messages come back (attachments as "[attached: name]" — their bytes are
    /// never saved) and new turns are appended to the same history. A chat kept in a CLI's history switches back to
    /// that connection and resumes its CLI conversation; others are replayed as context. A chat with only a record
    /// loads from the CLI's history when available, and continues in the CLI's conversation.
    /// </summary>
    public async Task<bool> ResumeAsync(string conversationId)
    {
        CancelResume();
        if (IsBusy || conversationId == ConversationId) return false; // never while answering, never into itself
        using var cts = new CancellationTokenSource();
        _resumeCts = cts;
        var ct = cts.Token;
        try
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
                return false;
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
            if (messages.Length == 0 && session is null) return false; // nothing to show and nothing to resume
            _resumeCts = null; // switching to the CLI's connection below must not cancel this open
            _messages.Clear();
            _messages.AddRange(messages);
            FailedQuestion = null;
            LastUsage = null;
            DestinationVersion++;
            ConversationId = conversationId;
            _session = session;
            _sessionBackendId = session is null ? null : meta!.BackendId;
            _partial = messages.Length == 0;
            if (_sessionBackendId is not null) BackendId = _sessionBackendId;
            Emit(new ConversationReset());
            Emit(new ConversationResumed(conversationId, title, BackendId, Array.AsReadOnly(messages)));
            log.Info($"resumed conversation {conversationId} ({messages.Length} messages{(session is null ? "" : $", {_sessionBackendId} session")})");
            return true;
        }
        finally
        {
            if (ReferenceEquals(_resumeCts, cts)) _resumeCts = null;
        }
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

    private async Task SendCoreAsync(string text, IReadOnlyList<Attachment> attachments, bool announce, string? userId = null, string? backendId = null)
    {
        if (IsBusy || (text.Length == 0 && attachments.Count == 0)) return;
        backendId ??= BackendId;
        CancelResume();

        var conversationId = ConversationId;
        var assistantId = Ids.New();
        var user = new ChatMessage(userId ?? Ids.New(), ChatRole.User, text, attachments, clock.GetUtcNow());
        using var cts = new CancellationTokenSource();
        _cts = cts;
        // A reopened chat has the same conversation ID. Only the current turn may change it.
        bool OwnsTurn() => ReferenceEquals(_cts, cts);
        void Current(ChatEvent e) { if (OwnsTurn()) Emit(e); }
        var reply = new StringBuilder();
        TokenUsage? usage = null;
        Usage.UsageReading? limits = null;
        IChatBackend? backend = null;
        var model = ModelOf?.Invoke(backendId); // the model this turn runs on
        try
        {
            if (announce)
            {
                FailedQuestion = null;
                Current(new UserMessageAdded(user));
            }
            if (!OwnsTurn()) return;
            backend = resolveBackend(backendId);
            if (!OwnsTurn()) return;
            if (!CanAccept(attachments, backend, out var reason))
            {
                if (!announce) return; // the same question is still available to retry
                throw new BackendException(BackendErrorKind.Unsupported, reason!);
            }
            if (backend is null)
            {
                FailedQuestion = user;
                Current(new AssistantFailed(assistantId, BackendErrorKind.NotConfigured, L.F(Strings.Chat_NoBackend, backendId)));
                return;
            }

            _messages.Add(user);
            FailedQuestion = null;
            // A different connection's turns aren't in the old CLI session: replay the whole chat on returning.
            // A record-only chat must keep resuming: its earlier turns live only in that CLI, but detour turns
            // won't be in the CLI's context when it resumes.
            if (HasWholeTranscript && !string.Equals(_sessionBackendId, backend.Id, StringComparison.OrdinalIgnoreCase))
            {
                _session = null;
                _sessionBackendId = null;
            }
            // Resume this chat's CLI conversation; null (new chat, other connection) starts a new one.
            if (backend is ICliSessionBackend cli) cli.Resume = string.Equals(_sessionBackendId, backend.Id, StringComparison.OrdinalIgnoreCase) ? _session : null;
            Current(new AssistantStarted(assistantId, backend.DisplayName, backendId));
            if (!OwnsTurn()) return;
            await foreach (var d in backend.StreamAsync(OutgoingConversation(backend.Capabilities), cts.Token).WithCancellation(cts.Token))
            {
                if (!OwnsTurn()) return;
                if (d.Status is { } status)
                {
                    Current(new AssistantStatus(assistantId, status));
                    continue;
                }
                if (d.Usage is { } counted)
                {
                    usage = counted;
                    continue;
                }
                if (d.Limits is { } reported)
                {
                    limits = reported;
                    continue;
                }
                if (d.Session is { } session)
                {
                    if (CliSession.IsValidId(session.Id))
                    {
                        _session = session;
                        _sessionBackendId = backend.Id;
                    }
                    continue;
                }
                if (d.ResetBefore) reply.Clear();
                reply.Append(d.Text);
                Current(new AssistantDelta(assistantId, d.Text, d.ResetBefore));
            }
            if (OwnsTurn())
            {
                Keep(conversationId, user, assistantId, backend, reply.ToString(), completed: true);
                if (usage is not null) LastUsage = new ContextMeter.Report(usage, backend.Id, _messages.Count, model);
                UsageMeter?.OnAnswer(backend.Id, limits);
            }
            Current(new AssistantCompleted(assistantId));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && backend is not null)
        {
            // Keep the question in context even with no reply, so a follow-up ("shorter please") still makes sense.
            if (OwnsTurn()) Keep(conversationId, user, assistantId, backend, reply.ToString(), completed: false);
            if (limits is not null) UsageMeter?.OnLimits(backend.Id, limits);
            Current(new AssistantCancelled(assistantId));
        }
        catch (Exception ex) when (!OwnsTurn())
        {
            log.Error($"superseded chat turn failed (ignored): {ex.GetType().Name}");
        }
        catch (BackendException ex)
        {
            if (backend is not null && limits is not null) UsageMeter?.OnLimits(backend.Id, limits); // e.g. the turn its limit refused
            Fail(user);
            Current(new AssistantFailed(assistantId, ex.Kind, ex.Message));
        }
        catch (Exception ex)
        {
            log.Error($"chat send failed: {ex.GetType().Name}");
            Fail(user);
            Current(new AssistantFailed(assistantId, BackendErrorKind.Failed, ex.Message));
        }
        finally
        {
            if (OwnsTurn()) _cts = null;
        }
    }

    private void Keep(string conversationId, ChatMessage user, string assistantId, IChatBackend backend, string text, bool completed)
    {
        var keepReply = completed || text.Length > 0;
        var transcript = keepTranscript?.Invoke(backend.Id) ?? true;
        // The chat moved here from a connection Hotline kept only the record for: save the earlier turns first, or the
        // reopened chat would start at this one.
        if (transcript && !_partial && history is not null && !File.Exists(history.PathFor(conversationId)))
            foreach (var earlier in _messages.TakeWhile(m => !ReferenceEquals(m, user))) TryHistory(conversationId, earlier);
        if (transcript) TryHistory(conversationId, user);
        if (keepReply)
        {
            var assistant = new ChatMessage(assistantId, ChatRole.Assistant, text, [], clock.GetUtcNow(), backend.Id) { Completed = completed };
            _messages.Add(assistant);
            if (transcript) TryHistory(conversationId, assistant);
        }
        if (HasWholeTranscript || string.Equals(_sessionBackendId, backend.Id, StringComparison.OrdinalIgnoreCase))
            TryMeta(conversationId, _session, _sessionBackendId ?? backend.Id, added: keepReply ? 2 : 1);
    }

    /// <summary>The chat's record: what Recent chats lists and what resuming its CLI conversation needs.</summary>
    private void TryMeta(string conversationId, CliSession? session, string backendId, int added)
    {
        if (history is null) return;
        try
        {
            var previous = history.LoadMeta(conversationId);
            var first = _messages.FirstOrDefault(m => m.Role == ChatRole.User && m.Text.Trim().Length > 0)?.Text;
            var title = previous?.Title is { Length: > 0 } kept ? kept : HistoryStore.TitleOf(first ?? "");
            var count = Math.Max(_messages.Count, (previous?.MessageCount ?? 0) + added); // the panel may hold only this session's part
            history.SaveMeta(conversationId, new HistoryStore.Meta(title, clock.GetUtcNow(), backendId, session?.Id, session?.WorkingDirectory, count,
                previous?.Pinned == true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            log.Error("history record write failed", ex);
        }
    }

    private IReadOnlyList<ChatMessage> OutgoingConversation(BackendCapabilities capabilities)
    {
        bool Accepts(Attachment attachment) => attachment.Kind == AttachmentKind.Image ? capabilities.Images : capabilities.TextFiles;
        if (capabilities.Images && capabilities.TextFiles) return _messages.ToArray();

        return _messages.Select(message =>
        {
            if (message.Attachments.All(Accepts)) return message;
            var attachments = message.Attachments.Where(Accepts).ToArray();
            var text = message.Text.Length == 0 && attachments.Length == 0 ? "[attachment omitted]" : message.Text;
            return message with { Text = text, Attachments = attachments };
        }).ToArray();
    }

    private void Fail(ChatMessage user)
    {
        _messages.Remove(user);
        FailedQuestion = user;
    }

    private void TryHistory(string conversationId, ChatMessage m)
    {
        try { history?.Append(conversationId, m); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error("history write failed", ex); }
    }

    private void Emit(ChatEvent e)
    {
        try { Event?.Invoke(e); }
        catch (Exception ex) { log.Error($"chat event handler failed for {e.GetType().Name}", ex); }
    }
}
