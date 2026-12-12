using Hotline.Core.Diagnostics;

namespace Hotline.Core.Chat;

/// <summary>
/// Owns the current conversation and streams replies from the selected backend. Single-threaded by
/// design: call from the UI thread; events are raised on the caller's synchronization context.
/// A CLI connection reports the conversation it keeps in its own history (<see cref="CliSession"/>): the controller
/// remembers it per chat (history record), hands it back so the chat resumes there, and drops it on New chat.
/// </summary>
public sealed class ChatController
{
    private readonly ConversationHistory _history;
    private readonly TurnCoordinator _turns;
    private readonly FileLog _log;

    /// <param name="keepTranscript">Whether Hotline also keeps a connection's messages (default: yes).</param>
    public ChatController(Func<string, IChatBackend?> resolveBackend, HistoryStore? history, TimeProvider clock, FileLog log,
        Func<string, bool>? keepTranscript = null)
    {
        _log = log;
        _history = new ConversationHistory(history, resolveBackend, clock, log);
        _turns = new TurnCoordinator(resolveBackend, _history, clock, log, keepTranscript, Emit);
    }

    /// <summary>The question that can still be retried, with the same id the panel shows for it.</summary>
    public ChatMessage? FailedQuestion => _turns.FailedQuestion;

    /// <summary>The last finished turn's usage as its backend counted it (null: none since the chat began, reopened or rewound).</summary>
    public ContextMeter.Report? LastUsage => _turns.LastUsage;

    /// <summary>The model a connection uses now (null: its default), noted with each reported usage (the context meter).</summary>
    public Func<string, string?>? ModelOf { get => _turns.ModelOf; init => _turns.ModelOf = value; }
    /// <summary>Gets the limits each answer reported (null: no usage meter).</summary>
    public Usage.UsageMeter? UsageMeter { get => _turns.UsageMeter; init => _turns.UsageMeter = value; }

    public event Action<ChatEvent>? Event;

    public string ConversationId => _turns.ConversationId;
    public long DestinationVersion => _turns.DestinationVersion;
    public string BackendId { get => _turns.BackendId; set => _turns.BackendId = value; }
    public IReadOnlyList<ChatMessage> Messages => _turns.Messages;
    public bool IsRewinding => _turns.IsRewinding;
    public bool IsBusy => _turns.IsBusy;
    /// <summary>The CLI conversation this chat lives in, and its connection (null: none yet, or not a CLI chat).</summary>
    public (CliSession Session, string BackendId)? CurrentSession => _turns.CurrentSession;
    /// <summary>False when the chat was reopened from a record only (its earlier messages are in the CLI's history).</summary>
    public bool HasWholeTranscript => _turns.HasWholeTranscript;
    /// <summary>What the selected connection accepts (null when it isn't available).</summary>
    public BackendCapabilities? CurrentCapabilities => _turns.CurrentCapabilities;

    public bool CanAccept(IReadOnlyList<Attachment> attachments, out string? reason) => _turns.CanAccept(attachments, out reason);

    public Task SendAsync(string text, IReadOnlyList<Attachment> attachments) => _turns.SendAsync(text, attachments);

    public Task RetryAsync(string questionId, IReadOnlyList<Attachment>? prepared = null) => _turns.RetryAsync(questionId, prepared);

    /// <summary>
    /// Edit and resend: whether the user message <paramref name="userMessageId"/> can be replaced (never while answering
    /// or opening a chat; never in a chat reopened from a record only, whose earlier turns live in the CLI).
    /// </summary>
    public bool CanRewind(string userMessageId, out string? reason) => _turns.CanRewind(userMessageId, out reason);

    /// <summary>
    /// Regenerate: whether the question before the answer <paramref name="answerId"/> (null: the last answer) can be sent
    /// again as it was. A failed last turn is Retry's.
    /// </summary>
    public bool CanRegenerate(string? answerId, out string? reason) => _turns.CanRegenerate(answerId, out reason);

    /// <summary>Drops the answer (null: the last one) and everything after it, and asks its question again with the same attachments.</summary>
    public Task<bool> RegenerateAsync(string? answerId = null, Action? commitDraft = null) => _turns.RegenerateAsync(answerId, commitDraft);

    /// <summary>
    /// Edit and resend, regenerate: drops the user message <paramref name="userMessageId"/> and everything after it (from
    /// the panel and the saved transcript), then sends <paramref name="text"/> in its place. A CLI chat continues in a new
    /// CLI conversation that gets the kept turns replayed: its old one still holds the dropped turns.
    /// </summary>
    /// <returns>False when nothing was rewound (see <see cref="CanRewind"/>).</returns>
    public Task<bool> RewindAndSendAsync(string userMessageId, string text, IReadOnlyList<Attachment> attachments, Action? commitDraft = null) =>
        _turns.RewindAndSendAsync(userMessageId, text, attachments, commitDraft);

    public void Cancel() => _turns.Cancel();

    public void CancelResume() => _turns.CancelResume();

    public void NewChat() => _turns.NewChat();

    /// <summary>
    /// (connection id, CLI session id) → that conversation's messages from the CLI's own history, or null (set by the
    /// app; see CliTranscripts and chat.cliTranscripts). Used when reopening a chat Hotline kept only a record of.
    /// </summary>
    public Func<string, string, CancellationToken, Task<IReadOnlyList<HistoryStore.Entry>?>>? CliTranscript
    {
        get => _history.CliTranscript;
        set => _history.CliTranscript = value;
    }

    /// <summary>
    /// Continues a saved conversation: its messages come back (attachments as "[attached: name]" — their bytes are
    /// never saved) and new turns are appended to the same history. A chat kept in a CLI's history switches back to
    /// that connection and resumes its CLI conversation; others are replayed as context. A chat with only a record
    /// loads from the CLI's history when available, and continues in the CLI's conversation.
    /// </summary>
    public Task<bool> ResumeAsync(string conversationId) => _turns.ResumeAsync(conversationId);

    private void Emit(ChatEvent e)
    {
        try { Event?.Invoke(e); }
        catch (Exception ex) { _log.Error($"chat event handler failed for {e.GetType().Name}", ex); }
    }
}
