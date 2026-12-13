using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Chat;

/// <summary>The first pages of a PDF as PNG images, and how many pages it has in all.</summary>
public sealed record PdfPages(IReadOnlyList<byte[]> Pages, int TotalPages);

/// <summary>Renders PDF pages to PNG (the app and <c>hotline ask</c> use Windows' built-in PDF renderer).</summary>
public interface IPdfPageRenderer
{
    /// <summary>Renders the first <paramref name="maxPages"/> pages, each fit within <paramref name="maxPixels"/> on its longest
    /// edge. Throws <see cref="PdfUnreadableException"/> for an encrypted, damaged or otherwise unrenderable PDF.</summary>
    Task<PdfPages> RenderAsync(byte[] pdf, int maxPages, int maxPixels, CancellationToken ct);
}

public sealed class PdfUnreadableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reads the text in an image (OCR). Null: this image couldn't be read.</summary>
public interface IImageTextReader
{
    Task<string?> ReadAsync(byte[] image, CancellationToken ct);
}

/// <summary>
/// A PDF for a connection that can't read PDFs: its first pages as images, or their OCR text, following
/// <see cref="OcrPlan.Decide"/> as screenshots do. The pages ride on the PDF (<see cref="Attachment.Pages"/>), so the PDF stays
/// the attachment the chat, edits and history show; only the outgoing request swaps it for its pages.
/// </summary>
public static class PdfPagePlan
{
    public const int MaxPages = 10;
    /// <summary>Legible text before the image size setting caps it.</summary>
    public const double RenderDpi = 150;

    public readonly record struct Notice(string Text, bool Warning);

    /// <param name="Attachments">What to send; null refuses the send (the notices say why).</param>
    /// <param name="Notices">Warnings to show now; the others (pages left out) only once the send goes ahead.</param>
    /// <param name="OcrMissing">Page text was wanted but Windows has no OCR engine (the caller says so, as for screenshots).</param>
    public sealed record Result(IReadOnlyList<Attachment>? Attachments, IReadOnlyList<Notice> Notices, bool OcrMissing = false);

    /// <summary>A PDF is turned into pages for a connection that can't read PDFs but takes images, or text when OCR runs.</summary>
    public static bool Renders(BackendCapabilities? capabilities, OcrMode mode) =>
        capabilities is { Documents: false } c && (c.Images || (c.TextFiles && OcrPlan.Decide(mode, backendTakesImages: false).Run));

    /// <summary>The pixel size to render a page of <paramref name="widthDips"/> × <paramref name="heightDips"/> (1/96 in).</summary>
    public static (int Width, int Height) RenderSize(double widthDips, double heightDips, int maxPixels) =>
        ImageMath.FitWithin(Pixels(widthDips), Pixels(heightDips), maxPixels);

    private static int Pixels(double dips) => Math.Max(1, (int)Math.Round(dips * RenderDpi / 96));

    /// <summary>What goes out for <paramref name="attachment"/>: a PDF's pages for a connection that can't read PDFs, when it was
    /// sent with them; otherwise the attachment itself.</summary>
    public static IEnumerable<Attachment> AsSent(Attachment attachment, BackendCapabilities capabilities) =>
        attachment is { Kind: AttachmentKind.Document, Pages: { } pages } && !capabilities.Documents ? pages : [attachment];

    public static async Task<Result> PrepareAsync(IReadOnlyList<Attachment> snapshot, BackendCapabilities? capabilities, OcrMode mode,
        IPdfPageRenderer renderer, Func<IImageTextReader?> ocr, int maxPixels, AttachmentLimits limits, CancellationToken ct)
    {
        if (capabilities is not { Documents: false } c || !snapshot.Any(a => a.Kind == AttachmentKind.Document)) return new(snapshot, []);
        if (!Renders(c, mode))
            // Pages from an earlier send (a retry) must not reach a connection they weren't made for: refused as a PDF.
            return new(snapshot.Select(a => a.Pages is null ? a : a with { Pages = null }).ToArray(), []);

        var (runOcr, keepImages) = OcrPlan.Decide(mode, c.Images);
        var notices = new List<Notice>();
        var ocrMissing = false;
        IImageTextReader? reader = null;
        var readerMade = false;
        Result Refuse(string? notice = null)
        {
            if (notice is not null) notices.Add(new(notice, Warning: true));
            return new(null, notices.Where(n => n.Warning).ToArray(), ocrMissing); // nothing was sent

        }

        var prepared = new List<Attachment>(snapshot.Count);
        foreach (var attachment in snapshot)
        {
            if (attachment.Kind != AttachmentKind.Document) { prepared.Add(attachment); continue; }
            PdfPages rendered;
            try { rendered = await renderer.RenderAsync(attachment.Data, MaxPages, maxPixels, ct); }
            catch (PdfUnreadableException) { return Refuse(L.F(Strings.Attach_Unreadable, attachment.Name)); }
            if (rendered.Pages.Count == 0) return Refuse(L.F(Strings.Attach_Unreadable, attachment.Name));

            var stem = Path.GetFileNameWithoutExtension(attachment.Name) is { Length: > 0 } s ? s : attachment.Name;
            var pages = new List<Attachment>();
            for (var i = 0; i < rendered.Pages.Count; i++)
            {
                var png = rendered.Pages[i];
                var image = new Attachment(Ids.New(), $"{stem} p{i + 1}.png", AttachmentKind.Image, "image/png", png);
                if (png.LongLength > limits.MaxImageBytes)
                    return Refuse(L.F(Strings.Attach_LargerMb, image.Name, limits.MaxImageBytes / (1024 * 1024)));
                if (keepImages) pages.Add(image);
                if (!runOcr) continue;
                if (!readerMade) { reader = ocr(); readerMade = true; }
                if (reader is null)
                {
                    ocrMissing = true;
                    if (!c.Images) return Refuse();
                    continue;
                }
                var text = await reader.ReadAsync(png, ct);
                if (text is null)
                {
                    notices.Add(new(L.F(Strings.Attach_OcrFailed, image.Name), Warning: true));
                    if (!c.Images) return Refuse();
                    continue;
                }
                pages.Add(OcrPlan.TextAttachment(image, text, $"page {i + 1} of {attachment.Name}"));
            }
            if (rendered.TotalPages > rendered.Pages.Count)
                notices.Add(new(L.F(Strings.Attach_PdfFirstPages, rendered.Pages.Count, rendered.TotalPages, attachment.Name), Warning: false));
            prepared.Add(attachment with { Pages = pages });
        }
        return new(prepared, notices, ocrMissing);
    }
}
