using System.Text.RegularExpressions;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Chat;

/// <summary>Renders PDF pages to PNG (the app and <c>hotline ask</c> use Windows' built-in PDF renderer), one page at a time.</summary>
public interface IPdfPageRenderer
{
    /// <summary>Opens a PDF. Throws <see cref="PdfUnreadableException"/> for an encrypted, damaged or otherwise unrenderable one.</summary>
    Task<IPdfDocument> OpenAsync(byte[] pdf, CancellationToken ct);
}

/// <summary>An open PDF whose pages are rendered on demand.</summary>
public interface IPdfDocument : IDisposable
{
    int PageCount { get; }

    /// <summary>Renders page <paramref name="index"/> (from 0) fit within <paramref name="maxPixels"/> on its longest edge. A PNG
    /// over <paramref name="maxBytes"/> comes back measured but not copied (<see cref="RenderedPage.Png"/> null). Throws
    /// <see cref="PdfUnreadableException"/> when the page can't be rendered.</summary>
    Task<RenderedPage> RenderPageAsync(int index, int maxPixels, long maxBytes, CancellationToken ct);
}

/// <summary>A rendered page: its PNG, or null when <paramref name="Size"/> was over the limit asked for.</summary>
public readonly record struct RenderedPage(byte[]? Png, long Size);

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
public static partial class PdfPagePlan
{
    public const int MaxPages = 10;
    /// <summary>Legible text before the image size setting caps it.</summary>
    public const double RenderDpi = 150;
    /// <summary>The most pixels one page is rendered at (16 MP, 64 MiB as BGRA): a large page at the largest image setting is
    /// scaled down to it, so the renderer never allocates a huge raster.</summary>
    public const long MaxPagePixels = 16L * 1024 * 1024;
    /// <summary>The page images one message may carry, all its PDFs together (the default image size limit): past it the rest
    /// of the pages are left out, as past <see cref="MaxPages"/>. Images read only for their OCR text don't count.</summary>
    public const long MaxPageBytesPerMessage = 20L * 1024 * 1024;
    /// <summary>The page images the chat keeps (and replays to a connection that gets the whole chat each turn): past it the
    /// oldest messages' page images are let go; their OCR text stays.</summary>
    public const long MaxRetainedPageBytes = 40L * 1024 * 1024;

    public readonly record struct Notice(string Text, bool Warning);

    /// <param name="Attachments">What to send; null refuses the send (the notices say why).</param>
    /// <param name="Notices">Warnings to show now; the others (pages left out) only once the send goes ahead.</param>
    /// <param name="OcrMissing">Page text was wanted but Windows has no OCR engine (the caller says so, as for screenshots).</param>
    public sealed record Result(IReadOnlyList<Attachment>? Attachments, IReadOnlyList<Notice> Notices, bool OcrMissing = false);

    /// <summary>A PDF is turned into pages for a connection that can't read PDFs but takes images, or text when OCR runs.</summary>
    public static bool Renders(BackendCapabilities? capabilities, OcrMode mode) =>
        capabilities is { Documents: false } c && (c.Images || (c.TextFiles && OcrPlan.Decide(mode, backendTakesImages: false).Run));

    /// <summary>The pixel size to render a page of <paramref name="widthDips"/> × <paramref name="heightDips"/> (1/96 in): about
    /// 150 DPI, fit within <paramref name="maxPixels"/> on its longest edge and <see cref="MaxPagePixels"/> in all.</summary>
    public static (int Width, int Height) RenderSize(double widthDips, double heightDips, int maxPixels)
    {
        var (width, height) = ImageMath.FitWithin(Pixels(widthDips), Pixels(heightDips), maxPixels);
        if ((long)width * height <= MaxPagePixels) return (width, height);
        var shrink = Math.Sqrt((double)MaxPagePixels / ((long)width * height));
        return (Math.Max(1, (int)(width * shrink)), Math.Max(1, (int)(height * shrink)));
    }

    private static int Pixels(double dips) => double.IsFinite(dips) ? Math.Max(1, (int)Math.Min(int.MaxValue / 2, Math.Round(dips * RenderDpi / 96))) : 1;

    /// <summary>
    /// What to ask Windows' renderer for so a <paramref name="width"/> × <paramref name="height"/> page comes out no larger: it
    /// multiplies the size asked for by the display scale (<paramref name="scale"/>, measured from a small test render), so the
    /// request is divided by it. Null for a scale that makes no sense (the page is refused rather than risk a huge raster).
    /// </summary>
    public static (uint Width, uint Height)? RenderRequest(int width, int height, double scale)
    {
        if (!double.IsFinite(scale) || scale is < 0.25 or > 8) return null; // displays scale 100–500 %
        return ((uint)Math.Max(1, Math.Floor(width / scale + 1e-9)), (uint)Math.Max(1, Math.Floor(height / scale + 1e-9)));
    }

    /// <summary>What goes out for <paramref name="attachment"/>: a PDF's pages for a connection that can't read PDFs, when it was
    /// sent with them; otherwise the attachment itself.</summary>
    public static IEnumerable<Attachment> AsSent(Attachment attachment, BackendCapabilities capabilities) =>
        attachment is { Kind: AttachmentKind.Document, Pages: { } pages } && !capabilities.Documents ? pages : [attachment];

    /// <summary>
    /// The chat as a connection gets it, and as the context meter counts it: a PDF becomes its pages for a connection that
    /// can't read PDFs (with a line naming the PDF they came from), and what the connection can't take is left out.
    /// </summary>
    public static IReadOnlyList<ChatMessage> Outgoing(IReadOnlyList<ChatMessage> messages, BackendCapabilities capabilities)
    {
        bool Accepts(Attachment attachment) => attachment.Kind switch
        {
            AttachmentKind.Image => capabilities.Images,
            AttachmentKind.Document => capabilities.Documents,
            _ => capabilities.TextFiles,
        };
        if (capabilities.Images && capabilities.TextFiles && capabilities.Documents) return messages.ToArray();

        return messages.Select(message =>
        {
            if (message.Attachments.All(a => Accepts(a) && (a.Pages is null || capabilities.Documents))) return message;
            var attachments = new List<Attachment>();
            var text = message.Text;
            foreach (var attachment in message.Attachments)
            {
                var sent = AsSent(attachment, capabilities).Where(Accepts).ToArray();
                attachments.AddRange(sent);
                if (attachment.Pages is not null && PageLine(attachment.Name, sent) is { } line)
                    text = text.Length == 0 ? line : text + "\n" + line;
            }
            if (text.Length == 0 && attachments.Count == 0) text = "[attachment omitted]";
            return message with { Text = text, Attachments = attachments };
        }).ToArray();
    }

    // Not localized: for the model, and read back from a CLI's history (CliTranscripts) to show the PDF again.
    private static string? PageLine(string pdfName, IReadOnlyList<Attachment> pages)
    {
        var images = pages.Any(p => p.Kind == AttachmentKind.Image);
        var text = pages.Any(p => p.Kind == AttachmentKind.Text);
        var count = pages.Select(p => p.Kind == AttachmentKind.Image ? p.Id : p.OcrSourceImageId ?? p.Id).Distinct().Count();
        if (count == 0) return null;
        return $"[PDF {pdfName}: {(count == 1 ? "page 1" : $"pages 1-{count}")} attached as {(images && text ? "images and text" : images ? "images" : "text")}]";
    }

    /// <summary>A line <see cref="Outgoing"/> added for a PDF sent as pages: its name, page count and what each page went as.</summary>
    public static bool TryReadPageLine(string line, out string pdfName, out int pages, out bool images, out bool text)
    {
        var m = PageLineRegex().Match(line.Trim());
        pdfName = m.Success ? m.Groups[1].Value : "";
        pages = !m.Success ? 0 : m.Groups[2].Success ? int.Parse(m.Groups[2].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : 1;
        images = m.Success && m.Groups[3].Value.StartsWith("images", StringComparison.Ordinal);
        text = m.Success && m.Groups[3].Value.EndsWith("text", StringComparison.Ordinal);
        return m.Success;
    }

    [GeneratedRegex(@"^\[PDF (.+): (?:page 1|pages 1-(\d{1,3})) attached as (images and text|images|text)\]$")]
    private static partial Regex PageLineRegex();

    /// <summary>
    /// Lets go of the oldest messages' page images past <see cref="MaxRetainedPageBytes"/> (their OCR text stays): the chat
    /// keeps them for follow-ups and replays them to a connection that gets the whole chat each turn. A message that loses a
    /// page can't be regenerated on a connection that needs it (<see cref="DraftPolicy.CanAccept"/>).
    /// </summary>
    public static void TrimRetained(List<ChatMessage> messages)
    {
        long kept = 0;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var message = messages[i];
            if (!message.Attachments.Any(a => a.Pages is not null)) continue;
            var changed = false;
            var attachments = message.Attachments.Select(a =>
            {
                if (a.Pages is not { } pages) return a;
                var imageBytes = pages.Where(p => p.Kind == AttachmentKind.Image).Sum(p => p.Data.LongLength);
                if (imageBytes == 0 || (kept + imageBytes) <= MaxRetainedPageBytes) { kept += imageBytes; return a; }
                // A PDF keeps all its page images or none: a half-trimmed one would regenerate with pages missing.
                changed = true;
                var text = pages.Where(p => p.Kind != AttachmentKind.Image).ToList();
                static string Key(Attachment p) => p.Kind == AttachmentKind.Image ? p.Id : p.OcrSourceImageId ?? p.Id;
                // OCR text stands in for the images only when it covers every page; otherwise nothing is left to send.
                var covered = text.Select(Key).Distinct().Count() == pages.Select(Key).Distinct().Count();
                return a with { Pages = covered ? text : [] };
            }).ToArray();
            if (changed) messages[i] = message with { Attachments = attachments };
        }
    }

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
        var budget = MaxPageBytesPerMessage;
        Result Refuse(string? notice = null)
        {
            if (notice is not null) notices.Add(new(notice, Warning: true));
            return new(null, notices.Where(n => n.Warning).ToArray(), ocrMissing); // nothing was sent
        }

        var prepared = new List<Attachment>(snapshot.Count);
        foreach (var attachment in snapshot)
        {
            if (attachment.Kind != AttachmentKind.Document) { prepared.Add(attachment); continue; }
            IPdfDocument document;
            try { document = await renderer.OpenAsync(attachment.Data, ct); }
            catch (PdfUnreadableException) { return Refuse(L.F(Strings.Attach_Unreadable, attachment.Name)); }
            using (document)
            {
                var total = document.PageCount;
                if (total <= 0) return Refuse(L.F(Strings.Attach_Unreadable, attachment.Name));

                var stem = Path.GetFileNameWithoutExtension(attachment.Name) is { Length: > 0 } s ? s : attachment.Name;
                var pages = new List<Attachment>();
                var rendered = 0;
                for (var i = 0; i < Math.Min(total, MaxPages); i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = $"{stem} p{i + 1}.png";
                    // One page at a time, measured before it is copied: a kept image must fit what's left of the message's budget.
                    RenderedPage page;
                    try { page = await document.RenderPageAsync(i, maxPixels, keepImages ? Math.Min(limits.MaxImageBytes, budget) : limits.MaxImageBytes, ct); }
                    catch (PdfUnreadableException) { return Refuse(L.F(Strings.Attach_Unreadable, attachment.Name)); }
                    if (page.Size > limits.MaxImageBytes)
                        return Refuse(L.F(Strings.Attach_LargerMb, name, limits.MaxImageBytes / (1024 * 1024)));
                    if (page.Png is not { } png)
                    {
                        if (rendered > 0) break; // over the message's budget: the rest of the pages are left out, and the notice says so
                        return Refuse(L.F(Strings.Attach_PdfBudgetSpent, attachment.Name, MaxPageBytesPerMessage / (1024 * 1024)));
                    }
                    rendered++;
                    var image = new Attachment(Ids.New(), name, AttachmentKind.Image, "image/png", png);
                    if (keepImages)
                    {
                        pages.Add(image);
                        budget -= png.LongLength;
                    }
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
                    pages.Add(OcrPlan.TextAttachment(image, text, $"page {i + 1} of {attachment.Name}")); // an image not kept is let go here
                }
                if (total > rendered)
                    notices.Add(new(L.F(Strings.Attach_PdfFirstPages, rendered, total, attachment.Name), Warning: false));
                prepared.Add(attachment with { Pages = pages });
            }
        }
        return new(prepared, notices, ocrMissing);
    }
}
