using System.Text;
using Hotline.Core.Usage;

namespace Hotline.Core.Chat;

public enum ChatRole { User, Assistant }

/// <summary>Document: a PDF sent whole (API backends read it natively; CLIs get it on disk).</summary>
public enum AttachmentKind { Image, Text, Document }

public sealed record Attachment(string Id, string Name, AttachmentKind Kind, string MimeType, byte[] Data)
{
    public string? OcrSourceImageId { get; init; }
    /// <summary>A PDF's pages for a connection that can't read PDFs: page images and/or their OCR text, made when it is sent
    /// (<see cref="PdfPagePlan"/>). Only the outgoing request uses them; the chat shows and history keeps the PDF alone.</summary>
    public IReadOnlyList<Attachment>? Pages { get; init; }
    public string AsText() => Encoding.UTF8.GetString(Data);
}

public sealed record ChatMessage(
    string Id, ChatRole Role, string Text, IReadOnlyList<Attachment> Attachments, DateTimeOffset At, string? BackendId = null)
{
    public bool? Completed { get; init; }
    /// <summary>What the user typed (null: <see cref="Text"/>). A reopened message's text also names files whose bytes weren't kept.</summary>
    public string? Typed { get; init; }
    /// <summary>Files this message had that weren't kept (reopened from history): it can't be sent again as it was.</summary>
    public IReadOnlyList<string> MissingAttachments { get; init; } = [];
}

/// <summary>
/// A streamed piece of an answer. <paramref name="ResetBefore"/>: discard what was shown so far (the backend restarted
/// its answer). <paramref name="Status"/>: a passing note for the panel (e.g. "retrying in 4 s"), not part of the answer.
/// <paramref name="Session"/>: the CLI conversation this chat now lives in (no text). <paramref name="Usage"/>: how much of
/// the context the turn used, as the backend counts it (no text; the last one in a turn counts). <paramref name="Limits"/>:
/// the plan's or key's limits as the answer reported them (no text; the last one in a turn counts).
/// <paramref name="CutOff"/>: the answer so far is incomplete (the stream ended without a finish marker).
/// </summary>
public readonly record struct ChatDelta(string Text, bool ResetBefore = false, string? Status = null, CliSession? Session = null,
    TokenUsage? Usage = null, UsageReading? Limits = null, bool CutOff = false)
{
    public static ChatDelta StatusNote(string message) => new("", Status: message);
    /// <summary>The stream ended without the server confirming the answer was complete; <see cref="Status"/> says so for the panel.</summary>
    public static ChatDelta CutOffNote(string message) => new("", Status: message, CutOff: true);
}

public enum BackendErrorKind { NotConfigured, NotInstalled, NotLoggedIn, Unauthorized, RateLimited, ServerDown, Unsupported, Failed }

public sealed class BackendException(BackendErrorKind kind, string message, Exception? inner = null) : Exception(message, inner)
{
    public BackendErrorKind Kind { get; } = kind;
}

/// <param name="Documents">Reads PDF attachments (off unless a backend says so).</param>
public sealed record BackendCapabilities(bool Images, bool TextFiles, bool Documents = false);

public interface IChatBackend : IAsyncDisposable
{
    string Id { get; }
    string DisplayName { get; }
    BackendCapabilities Capabilities { get; }

    /// <summary>Streams the reply to the last message of <paramref name="conversation"/> (always a user message).</summary>
    IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken ct);
}

/// <summary>A conversation in a CLI's own history (its ID and the folder it runs in), so it can be resumed there.</summary>
public sealed record CliSession(string Id, string WorkingDirectory)
{
    /// <summary>IDs come from CLI output and go back on a command line: letters, digits and dashes only.</summary>
    public static bool IsValidId(string? id) =>
        id is { Length: >= 8 and <= 64 } && char.IsAsciiLetterOrDigit(id[0]) // never a flag
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

/// <summary>A backend whose chats live in a CLI's own history and can be resumed (Antigravity, Claude Code, Codex).</summary>
public interface ICliSessionBackend
{
    /// <summary>Set by the controller before each turn: the conversation to continue, or null to start a new one.</summary>
    CliSession? Resume { get; set; }
}

public static class Ids
{
    public static string New() => Guid.NewGuid().ToString("N")[..12];
}
