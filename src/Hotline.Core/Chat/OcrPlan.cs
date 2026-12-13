using System.Text;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Chat;

/// <summary>Screenshot text (OCR, done by the app with Windows' built-in engine) for models that can't read images.</summary>
public static class OcrPlan
{
    /// <summary>
    /// Auto: read the text only when the model can't take images, and send it instead of them. Always: also for image
    /// models, alongside the image. Off: never (an image for a text-only model is refused as before).
    /// </summary>
    public static (bool Run, bool KeepImages) Decide(OcrMode mode, bool backendTakesImages) => mode switch
    {
        OcrMode.Off => (false, true),
        OcrMode.Always => (true, backendTakesImages),
        _ => (!backendTakesImages, backendTakesImages),
    };

    /// <param name="source">What the text was read from, for the model (not localized): a screenshot or a PDF page.</param>
    public static Attachment TextAttachment(Attachment image, string? text, string source = "screenshot")
    {
        var body = string.IsNullOrWhiteSpace(text) ? "(no text found)" : text.Trim();
        return new Attachment(Ids.New(), L.F(Strings.Attach_TextIn, image.Name), AttachmentKind.Text, "text/plain",
            Encoding.UTF8.GetBytes($"Text in {source}:\n" + body)) { OcrSourceImageId = image.Id };
    }

    /// <summary>A message's attachments for editing: screenshot text is dropped only when its picture is there to read it
    /// from again on send (a text-only connection kept the text alone, and that text must stay). A PDF comes back without its
    /// pages: they are made again for the connection the edit goes to.</summary>
    public static IEnumerable<Attachment> AttachmentsForEdit(IReadOnlyList<Attachment> attachments) =>
        attachments.Where(a => a.OcrSourceImageId is not { } source || !attachments.Any(i => i.Id == source))
            .Select(a => a.Pages is null ? a : a with { Pages = null });
}
