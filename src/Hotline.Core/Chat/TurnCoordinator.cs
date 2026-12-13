using System.Text;
using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Chat;

/// <summary>Owns the live conversation and the turn that may change it.</summary>
internal sealed class TurnCoordinator(Func<string, IChatBackend?> resolveBackend, ConversationHistory history, TimeProvider clock, FileLog log,
    Func<string, bool>? keepTranscript, Action<ChatEvent> emit)
{
    private readonly List<ChatMessage> _messages = [];
    private CliSession? _session;
    private string? _sessionBackendId;
    private bool _partial; // reopened from a record only: the earlier messages are in the CLI, not here
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _resumeCts;
    public ChatMessage? FailedQuestion { get; private set; }

    public ContextMeter.Report? LastUsage { get; private set; }

    public Func<string, string?>? ModelOf { get; set; }
    public Usage.UsageMeter? UsageMeter { get; set; }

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
    public (CliSession Session, string BackendId)? CurrentSession => _session is { } s && _sessionBackendId is { } b ? (s, b) : null;
    public bool HasWholeTranscript => !_partial;
    public BackendCapabilities? CurrentCapabilities => resolveBackend(BackendId)?.Capabilities;

    public bool CanAccept(IReadOnlyList<Attachment> attachments, out string? reason) =>
        DraftPolicy.CanAccept(attachments, resolveBackend(BackendId), out reason);

    public Task SendAsync(string text, IReadOnlyList<Attachment> attachments) => SendCoreAsync(text.Trim(), attachments, announce: true);

    public Task RetryAsync(string questionId, IReadOnlyList<Attachment>? prepared = null) =>
        FailedQuestion is { } question && question.Id == questionId
            ? SendCoreAsync(question.Text, prepared ?? question.Attachments, announce: false, question.Id)
            : Task.CompletedTask;

    public bool CanRewind(string userMessageId, out string? reason)
    {
        reason = null;
        if (IsBusy || _resumeCts is not null) { reason = Strings.Recent_Busy; return false; }
        if (_partial) { reason = Strings.Chat_RewindRecordOnly; return false; }
        return _messages.Any(m => m.Id == userMessageId && m.Role == ChatRole.User);
    }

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

    public Task<bool> RegenerateAsync(string? answerId = null, Action? commitDraft = null) => CanRegenerate(answerId, out _) && QuestionFor(answerId) is { } question
        ? RewindAndSendAsync(question.Id, question.Typed ?? question.Text, question.Attachments, commitDraft)
        : Task.FromResult(false);

    public async Task<bool> RewindAndSendAsync(string userMessageId, string text, IReadOnlyList<Attachment> attachments, Action? commitDraft = null)
    {
        text = text.Trim();
        if (!CanRewind(userMessageId, out _) || (text.Length == 0 && attachments.Count == 0) || !CanAccept(attachments, out _)) return false;
        var backendId = BackendId;
        var index = _messages.FindIndex(m => m.Id == userMessageId);
        IsRewinding = true;
        try
        {
            if (!await history.RewindHistoryAsync(ConversationId, userMessageId, _messages, index)) return false;
            _messages.RemoveRange(index, _messages.Count - index);
            FailedQuestion = null;
            LastUsage = null;
            _session = null;
            _sessionBackendId = null;
            DestinationVersion++;
            commitDraft?.Invoke();
            emit(new ConversationRewound(userMessageId));
        }
        finally { IsRewinding = false; }
        await SendCoreAsync(text, attachments, announce: true, backendId: backendId);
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
        emit(new ConversationReset());
    }

    public async Task<bool> ResumeAsync(string conversationId)
    {
        CancelResume();
        if (IsBusy || conversationId == ConversationId) return false; // never while answering, never into itself
        using var cts = new CancellationTokenSource();
        _resumeCts = cts;
        var ct = cts.Token;
        try
        {
            var restored = await history.LoadAsync(conversationId, ct);
            ct.ThrowIfCancellationRequested();
            if (restored is null) return false;
            var (messages, title, session, sessionBackendId) = restored;
            _resumeCts = null; // switching to the CLI's connection below must not cancel this open
            _messages.Clear();
            _messages.AddRange(messages);
            FailedQuestion = null;
            LastUsage = null;
            DestinationVersion++;
            ConversationId = conversationId;
            _session = session;
            _sessionBackendId = sessionBackendId;
            _partial = messages.Length == 0;
            if (_sessionBackendId is not null) BackendId = _sessionBackendId;
            emit(new ConversationReset());
            emit(new ConversationResumed(conversationId, title, BackendId, Array.AsReadOnly(messages)));
            log.Info($"resumed conversation {conversationId} ({messages.Length} messages{(session is null ? "" : $", {_sessionBackendId} session")})");
            return true;
        }
        finally
        {
            if (ReferenceEquals(_resumeCts, cts)) _resumeCts = null;
        }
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
        void Current(ChatEvent e) { if (OwnsTurn()) emit(e); }
        var reply = new StringBuilder();
        var cutOff = false; // the backend flagged the answer as incomplete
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
            if (!DraftPolicy.CanAccept(attachments, backend, out var reason))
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
                    cutOff |= d.CutOff;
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
                if (d.ResetBefore) { reply.Clear(); cutOff = false; }
                cutOff |= d.CutOff;
                reply.Append(d.Text);
                Current(new AssistantDelta(assistantId, d.Text, d.ResetBefore));
            }
            if (OwnsTurn())
            {
                // A cut-off answer keeps its text for the transcript but is not a finished answer (no copy, no "ready" notice).
                KeepAnswer(conversationId, user, assistantId, backend, reply.ToString(), completed: !cutOff);
                if (usage is not null) LastUsage = new ContextMeter.Report(usage, backend.Id, _messages.Count, model);
                UsageMeter?.OnAnswer(backend.Id, limits);
            }
            Current(cutOff ? new AssistantCancelled(assistantId) : new AssistantCompleted(assistantId));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && backend is not null)
        {
            // Keep the question in context even with no reply, so a follow-up ("shorter please") still makes sense.
            if (OwnsTurn()) KeepAnswer(conversationId, user, assistantId, backend, reply.ToString(), completed: false);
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

    private void KeepAnswer(string conversationId, ChatMessage user, string assistantId, IChatBackend backend, string text, bool completed)
    {
        var transcript = keepTranscript?.Invoke(backend.Id) ?? true;
        var added = history.Keep(conversationId, user, assistantId, backend, text, completed, transcript, HasWholeTranscript, _messages);
        if (HasWholeTranscript || string.Equals(_sessionBackendId, backend.Id, StringComparison.OrdinalIgnoreCase))
            history.TryMeta(conversationId, _messages, _session, _sessionBackendId ?? backend.Id, added);
    }

    private IReadOnlyList<ChatMessage> OutgoingConversation(BackendCapabilities capabilities)
    {
        bool Accepts(Attachment attachment) => attachment.Kind switch
        {
            AttachmentKind.Image => capabilities.Images,
            AttachmentKind.Document => capabilities.Documents,
            _ => capabilities.TextFiles,
        };
        if (capabilities.Images && capabilities.TextFiles && capabilities.Documents) return _messages.ToArray();

        return _messages.Select(message =>
        {
            if (message.Attachments.All(a => Accepts(a) && (a.Pages is null || capabilities.Documents))) return message;
            var attachments = message.Attachments.SelectMany(a => PdfPagePlan.AsSent(a, capabilities)).Where(Accepts).ToArray();
            var text = message.Text.Length == 0 && attachments.Length == 0 ? "[attachment omitted]" : message.Text;
            return message with { Text = text, Attachments = attachments };
        }).ToArray();
    }

    private void Fail(ChatMessage user)
    {
        _messages.Remove(user);
        FailedQuestion = user;
    }
}
