using Hotline.Core.Text.Localization;

namespace Hotline.Core.Chat;

/// <summary>Tracks the composer draft and checks whether a prepared send can use it.</summary>
public sealed class DraftPolicy
{
    public enum PreparationResult { Ready, DestinationChanged, Stopped, Busy }

    /// <summary>A send's attachments are being prepared (PDF pages, OCR).</summary>
    public bool Preparing => _preparation is not null;
    public string? EditTarget { get; set; }
    public bool IsEditing => EditTarget is not null;
    private string _editText = "";
    private string[] _editFiles = [];
    private Preparation? _preparation;

    /// <summary>One send's preparation: its own cancellation, so a new chat, another connection or Stop can end it, and an
    /// abandoned one finishing late can't end the next.</summary>
    public sealed class Preparation
    {
        internal readonly CancellationTokenSource Source = new();
        public CancellationToken Token => Source.Token;
    }

    /// <summary>Starts preparing a send; any preparation still running is cancelled.</summary>
    public Preparation BeginPreparation()
    {
        CancelPreparation();
        return _preparation = new Preparation();
    }

    /// <summary>Ends <paramref name="preparation"/>; Preparing stays set when a newer one has begun since.</summary>
    public void EndPreparation(Preparation preparation)
    {
        if (ReferenceEquals(_preparation, preparation)) _preparation = null;
        preparation.Source.Dispose();
    }

    /// <summary>Cancels the running preparation (new chat, another connection, Stop); a send right after is not swallowed.</summary>
    public void CancelPreparation()
    {
        var running = _preparation;
        _preparation = null;
        try { running?.Source.Cancel(); }
        catch (ObjectDisposedException) { } // it just ended
    }

    /// <summary>Starts editing <paramref name="target"/> with the box showing <paramref name="text"/> and the files <paramref name="fileIds"/>.</summary>
    public void BeginEdit(string target, string text, IEnumerable<string> fileIds)
    {
        EditTarget = target;
        _editText = text;
        _editFiles = [.. fileIds];
    }

    /// <summary>The edit has changes that replacing or discarding it would lose: other text, or other files (by ID, in order:
    /// a replaced file keeps the count).</summary>
    public bool IsEditDirty(string text, IEnumerable<string> fileIds) => IsEditing && (text != _editText || !fileIds.SequenceEqual(_editFiles));

    public bool HasDraft(string text, bool hasAttachments, bool voiceActive) =>
        AppActionRouting.HasDraft(text, hasAttachments, voiceActive, Preparing, IsEditing);

    public bool CanChangeTurns(bool busy, bool transcriptRestored) => !busy && !Preparing && transcriptRestored;

    public string? EditTargetForSend(bool fromBox) => fromBox ? EditTarget : null;

    public bool HasSameEditTarget(bool fromBox, string? sentEditTarget) => !fromBox || EditTarget == sentEditTarget;

    // Keep anything typed while OCR ran.
    public static bool ShouldClearText(bool fromBox, string sentText, string currentText) => fromBox && sentText == currentText;

    public static bool TakesImages(BackendCapabilities? capabilities) => capabilities?.Images ?? true;

    internal static bool CanAccept(IReadOnlyList<Attachment> attachments, IChatBackend? backend, out string? reason)
    {
        reason = null;
        if (backend is null) return true; // SendAsync reports the missing backend
        if (!backend.Capabilities.Images && attachments.Any(a => a.Kind == AttachmentKind.Image))
            reason = L.F(Strings.Chat_NoImages, backend.DisplayName);
        else if (!backend.Capabilities.Documents && attachments.Any(a => a.Kind == AttachmentKind.Document && !HasUsablePages(a, backend.Capabilities)))
            reason = L.F(Strings.Chat_NoDocuments, backend.DisplayName);
        else if (!backend.Capabilities.TextFiles && attachments.Any(a => a.Kind == AttachmentKind.Text))
            reason = L.F(Strings.Chat_NoFiles, backend.DisplayName);
        return reason is null;
    }

    /// <summary>A PDF that was turned into pages, each of which this connection takes (its image, or its OCR text): a page it
    /// can't take would otherwise be left out without a word (a regenerate on another connection).</summary>
    internal static bool HasUsablePages(Attachment document, BackendCapabilities capabilities)
    {
        if (document.Pages is not { Count: > 0 } pages) return false;
        // A page is its image; OCR text points to it (and stands alone when the image wasn't kept).
        return pages.GroupBy(p => p.Kind == AttachmentKind.Image ? p.Id : p.OcrSourceImageId ?? p.Id)
            .All(page => page.Any(p => p.Kind == AttachmentKind.Image ? capabilities.Images : capabilities.TextFiles));
    }

    public static PreparationResult CheckPreparation(long destination, long currentDestination, bool prepared, bool busy)
    {
        if (destination != currentDestination) return PreparationResult.DestinationChanged;
        if (!prepared) return PreparationResult.Stopped;
        return busy ? PreparationResult.Busy : PreparationResult.Ready;
    }
}
