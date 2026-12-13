using Hotline.Core.Text.Localization;

namespace Hotline.Core.Chat;

/// <summary>Tracks the composer draft and checks whether a prepared send can use it.</summary>
public sealed class DraftPolicy
{
    public enum PreparationResult { Ready, DestinationChanged, Stopped, Busy }

    public bool Preparing { get; set; }
    public string? EditTarget { get; set; }
    public bool IsEditing => EditTarget is not null;
    private string _editText = "";
    private int _editFiles;

    /// <summary>Starts editing <paramref name="target"/> with the box showing <paramref name="text"/> and <paramref name="files"/> files.</summary>
    public void BeginEdit(string target, string text, int files)
    {
        EditTarget = target;
        _editText = text;
        _editFiles = files;
    }

    /// <summary>The edit has changes that replacing or discarding it would lose.</summary>
    public bool IsEditDirty(string text, int files) => IsEditing && (text != _editText || files != _editFiles);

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

    /// <summary>A PDF that was turned into pages this connection takes (images, or their OCR text).</summary>
    internal static bool HasUsablePages(Attachment document, BackendCapabilities capabilities) =>
        document.Pages is { } pages && pages.Any(p => p.Kind == AttachmentKind.Image ? capabilities.Images : capabilities.TextFiles);

    public static PreparationResult CheckPreparation(long destination, long currentDestination, bool prepared, bool busy)
    {
        if (destination != currentDestination) return PreparationResult.DestinationChanged;
        if (!prepared) return PreparationResult.Stopped;
        return busy ? PreparationResult.Busy : PreparationResult.Ready;
    }
}
