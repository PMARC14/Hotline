namespace Hotline.Core.Chat;

public abstract record ChatEvent;
public sealed record UserMessageAdded(ChatMessage Message) : ChatEvent;
public sealed record AssistantStarted(string Id, string BackendName, string? BackendId = null) : ChatEvent;
/// <summary>Replace = the text replaces what was shown for this answer (backend restarted it).</summary>
public sealed record AssistantDelta(string Id, string Text, bool Replace) : ChatEvent;
public sealed record AssistantCompleted(string Id) : ChatEvent;
/// <summary>A passing note while answering (rate-limit retries); shown in the panel, not saved.</summary>
public sealed record AssistantStatus(string Id, string Message) : ChatEvent;
public sealed record AssistantCancelled(string Id) : ChatEvent;
public sealed record AssistantFailed(string Id, BackendErrorKind Kind, string Message) : ChatEvent;
public sealed record ConversationReset : ChatEvent;
/// <summary>Edit and resend, regenerate: the message <see cref="FromMessageId"/> and everything after it are gone.</summary>
public sealed record ConversationRewound(string FromMessageId) : ChatEvent;
/// <summary>
/// A saved chat was reopened with its messages in order. <see cref="HasTranscript"/> false: Hotline kept
/// only its record; the earlier messages are in the CLI's own history.
/// </summary>
public sealed record ConversationResumed(string ConversationId, string Title, string? BackendId, IReadOnlyList<ChatMessage> Messages) : ChatEvent
{
    public bool HasTranscript => Messages.Count > 0;
}
