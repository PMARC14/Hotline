using System.Text;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Chat;

/// <param name="MaxDocumentBytes">The largest PDF sent whole (APIs cap a request near 20–32 MB, base64 included).</param>
public sealed record AttachmentLimits(int MaxCount = 10, long MaxImageBytes = 20 * 1024 * 1024, long MaxTextBytes = 200 * 1024,
    long MaxDocumentBytes = 20 * 1024 * 1024);

public sealed class AttachmentRejectedException(string reason) : Exception(reason);

public static class AttachmentFactory
{
    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif", [".webp"] = "image/webp", [".bmp"] = "image/bmp",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".jsonc", ".xml", ".yaml", ".yml", ".toml", ".ini", ".csv", ".tsv", ".log",
        ".cs", ".csproj", ".sln", ".slnx", ".py", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".html", ".htm", ".css", ".scss",
        ".sql", ".ps1", ".psm1", ".sh", ".bat", ".cmd", ".c", ".h", ".cpp", ".hpp", ".java", ".kt", ".go", ".rs", ".rb",
        ".php", ".swift", ".lua", ".r", ".tex",
    };

    public const ulong MaxBitmapInputBytes = 256UL * 1024 * 1024;

    public const string PdfMime = "application/pdf";

    /// <summary>The largest file read from disk for an attachment, checked before reading it: an image may be large (it is
    /// shrunk to the limit afterwards), a PDF at most the document limit, anything else at most the image limit.</summary>
    public static ulong MaxInputBytes(string name, string? mime, AttachmentLimits limits) =>
        IsImage(name, mime) ? MaxBitmapInputBytes : IsDocument(name, mime) ? (ulong)limits.MaxDocumentBytes : (ulong)limits.MaxImageBytes;

    /// <summary>A PDF by its extension or mime type (its bytes are checked when it is attached).</summary>
    public static bool IsDocument(string name, string? mimeType) =>
        Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mimeType, PdfMime, StringComparison.OrdinalIgnoreCase);

    public static void RequireBitmapSize(ulong size)
    {
        if (size > MaxBitmapInputBytes)
            throw new AttachmentRejectedException(L.F(Strings.Attach_LargerMb, "Bitmap", MaxBitmapInputBytes / (1024 * 1024)));
    }

    public static bool IsImage(string name, string? mimeType)
    {
        var ext = Path.GetExtension(name);
        return !OfficeText.Supports(ext) && !OfficeText.IsLegacy(ext) && !IsDocument(name, mimeType)
            && (ImageTypes.ContainsKey(ext) || (mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false));
    }

    public static async Task<Attachment> FromImageAsync(string name, byte[] data, AttachmentLimits limits,
        Func<byte[], Task<byte[]>> normalize)
    {
        RequireBitmapSize((ulong)data.LongLength);
        var png = await normalize(data);
        return FromBytes(Path.ChangeExtension(name, ".png"), "image/png", png, limits);
    }

    public static Attachment FromBytes(string name, string? mimeType, byte[] data, AttachmentLimits limits,
        CancellationToken cancellationToken = default)
    {
        var ext = Path.GetExtension(name);
        if (OfficeText.Supports(ext))
        {
            using var stream = new MemoryStream(data, writable: false);
            var result = OfficeText.Extract(stream, ext, limits.MaxTextBytes, cancellationToken);
            if (result.Text is { } text) return CreateText(name, Encoding.UTF8.GetBytes(text));
            throw new AttachmentRejectedException(L.F(result.Failure == OfficeTextFailure.LimitExceeded
                ? Strings.Attach_OfficeLimits : Strings.Attach_Unreadable, name));
        }
        if (OfficeText.IsLegacy(ext)) throw new AttachmentRejectedException(L.F(Strings.Attach_Unsupported, name));

        if (IsDocument(name, mimeType))
        {
            if (data.LongLength > limits.MaxDocumentBytes)
                throw new AttachmentRejectedException(L.F(Strings.Attach_LargerMb, name, limits.MaxDocumentBytes / (1024 * 1024)));
            // Sent whole, so it must really be a PDF: a renamed file would only fail at the model.
            if (!data.AsSpan().StartsWith("%PDF-"u8))
                throw new AttachmentRejectedException(L.F(Strings.Attach_Unreadable, name));
            return new Attachment(Ids.New(), name, AttachmentKind.Document, PdfMime, data);
        }

        var isImageMime = mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false;
        if (ImageTypes.TryGetValue(ext, out var imageMime) || isImageMime)
        {
            if (data.LongLength > limits.MaxImageBytes)
                throw new AttachmentRejectedException(L.F(Strings.Attach_LargerMb, name, limits.MaxImageBytes / (1024 * 1024)));
            return new Attachment(Ids.New(), name, AttachmentKind.Image, imageMime ?? mimeType!, data);
        }

        var isTextMime = mimeType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ?? false;
        if (TextExtensions.Contains(ext) || isTextMime)
        {
            if (data.LongLength > limits.MaxTextBytes)
                throw new AttachmentRejectedException(L.F(Strings.Attach_LargerKb, name, limits.MaxTextBytes / 1024));
            if (!IsUtf8(data))
                throw new AttachmentRejectedException($"{name} isn't UTF-8 text.");
            return CreateText(name, data);
        }

        throw new AttachmentRejectedException(L.F(Strings.Attach_Unsupported, name));
    }

    private static Attachment CreateText(string name, byte[] data)
        => new(Ids.New(), name, AttachmentKind.Text, "text/plain", data);

    private static bool IsUtf8(byte[] data)
    {
        try { new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data); return true; }
        catch (DecoderFallbackException) { return false; }
    }
}

/// <summary>Selected text from the app you came from, as a removable text attachment.</summary>
public static class SelectionAttachment
{
    /// <summary>Longest selection attached (characters); longer ones are cut with <see cref="TruncatedNote"/>.</summary>
    public const int MaxChars = 50_000;
    public const string TruncatedNote = "\n[… selection cut here]";

    public static Attachment? Create(string? text, string? appName)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > MaxChars)
        {
            var cut = char.IsHighSurrogate(text[MaxChars - 1]) ? MaxChars - 1 : MaxChars;
            text = text[..cut] + TruncatedNote;
        }
        var name = string.IsNullOrWhiteSpace(appName) ? Strings.Attach_Selection : L.F(Strings.Attach_SelectionFrom, appName.Trim());
        return new Attachment(Ids.New(), name, AttachmentKind.Text, "text/plain", Encoding.UTF8.GetBytes(text));
    }
}

public sealed class AttachmentTray(AttachmentLimits limits)
{
    private readonly List<Attachment> _items = [];
    private string? _selectionId;
    private CancellationTokenSource? _intake;

    /// <summary>
    /// The selection from the app the panel opened over, as one chip: the same text again changes nothing (false); other text
    /// replaces the previous selection chip (true). Throws <see cref="AttachmentRejectedException"/> when the tray is full of
    /// other attachments (replacing a chip frees its place, so then nothing was removed).
    /// </summary>
    public bool SetSelection(Attachment selection)
    {
        if (_selectionId is { } old)
        {
            if (_items.FirstOrDefault(a => a.Id == old) is { } previous && previous.Data.AsSpan().SequenceEqual(selection.Data)) return false;
            Remove(old);
            _selectionId = null;
        }
        Add(selection);
        _selectionId = selection.Id;
        return true;
    }

    public IReadOnlyList<Attachment> Items => _items;

    public CancellationToken IntakeToken => (_intake ??= new()).Token;

    public void CancelPendingIntake()
    {
        if (_intake is not { } pending) return;
        _intake = null;
        pending.Cancel();
        pending.Dispose();
    }

    public bool TryAdd(Attachment attachment, CancellationToken intakeToken)
    {
        if (intakeToken.IsCancellationRequested) return false;
        Add(attachment);
        return true;
    }

    public void Add(Attachment attachment)
    {
        if (_items.Count >= limits.MaxCount)
            throw new AttachmentRejectedException(L.F(Strings.Attach_TooMany, limits.MaxCount));
        if (attachment.Kind == AttachmentKind.Document)
        {
            var used = _items.Where(a => a.Kind == AttachmentKind.Document).Sum(a => a.Data.LongLength);
            if (used + attachment.Data.LongLength > limits.MaxDocumentBytes)
                // The room left for this PDF, in MB (the limit is for the draft's PDFs together).
                throw new AttachmentRejectedException(L.F(Strings.Attach_LargerMb, attachment.Name,
                    Math.Max(0, limits.MaxDocumentBytes - used) / (1024 * 1024)));
        }
        _items.Add(attachment);
    }

    public bool Remove(string id) => _items.RemoveAll(a => a.Id == id) > 0;

    /// <summary>Commit only the original snapshot; attachments added while preparing remain in the tray.</summary>
    public void Consume(IReadOnlyList<Attachment> snapshot)
    {
        var ids = snapshot.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        _items.RemoveAll(a => ids.Contains(a.Id));
    }

    public IReadOnlyList<Attachment> TakeAll()
    {
        var all = _items.ToList();
        _items.Clear();
        CancelPendingIntake();
        return all;
    }
}
