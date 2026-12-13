using System.Text;
using Hotline.Core.Chat;
using Hotline.Core.Platform;

namespace Hotline.Core.Cli;

internal static class AskAttachments
{
    private static readonly AttachmentLimits Limits = new();

    public static async Task<IReadOnlyList<Attachment>> ReadAsync(IReadOnlyList<string> paths, TextReader? stdin,
        AskOutput output, CancellationToken ct)
    {
        if (paths.Count > Limits.MaxCount)
            throw new AttachmentRejectedException($"Ask allows up to {Limits.MaxCount} attachments.");

        var tray = new AttachmentTray(Limits);
        foreach (var path in paths)
            tray.Add(await ReadFileAsync(path, ct));
        if (stdin is not null && await ReadStdinAsync(stdin, output, ct) is { } piped)
            tray.Add(piped);
        return tray.Items;
    }

    private static async Task<Attachment> ReadFileAsync(string path, CancellationToken ct)
    {
        if (SafeDirectory.IsShareOrDevice(path))
            throw new AttachmentRejectedException("Use a local path for --file.");
        var fullPath = Path.GetFullPath(path);
        ct.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows())
        {
            var check = SafeDirectory.CheckLocalPath(fullPath, directory: false);
            if (check == SafeDirectory.PathCheck.NotFound)
                throw new AttachmentRejectedException($"File not found: {path}");
            if (check != SafeDirectory.PathCheck.Unlinked)
                throw new AttachmentRejectedException("Use an existing, unlinked local path for --file.");
        }
        var name = Path.GetFileName(fullPath);
        if (AttachmentFactory.IsImage(name, mimeType: null))
            throw new AttachmentRejectedException("Ask accepts UTF-8 text and PDF files. Image attachments require the Hotline app.");

        ct.ThrowIfCancellationRequested();
        // A PDF goes whole (up to the document limit); anything else is read as text. One byte past a limit lets it say so.
        var pdf = AttachmentFactory.IsDocument(name, mimeType: null);
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var limit = pdf ? Limits.MaxDocumentBytes : Limits.MaxTextBytes;
        var data = new byte[(int)Math.Min(stream.Length, limit) + 1];
        var count = await stream.ReadAtLeastAsync(data, data.Length, false, ct);
        Array.Resize(ref data, count);
        return AttachmentFactory.FromBytes(name, pdf ? AttachmentFactory.PdfMime : "text/plain", data, Limits);
    }

    private static async Task<Attachment?> ReadStdinAsync(TextReader stdin, AskOutput output, CancellationToken ct)
    {
        var maxBytes = (int)Limits.MaxTextBytes;
        // UTF-8 needs at least as many bytes as UTF-16 code units. One extra unit detects truncation at the cap.
        var chars = new char[maxBytes + 1];
        var count = await stdin.ReadBlockAsync(chars.AsMemory(), ct);
        if (count == 0) return null;

        var bytes = new byte[maxBytes];
        Encoding.UTF8.GetEncoder().Convert(chars.AsSpan(0, count), bytes, flush: true,
            out _, out var used, out var complete);
        if (!complete)
            await output.WriteErrorAsync($"Warning: stdin was truncated at the {maxBytes}-byte UTF-8 limit.", newline: true, ct);
        Array.Resize(ref bytes, used);
        return AttachmentFactory.FromBytes("stdin.txt", "text/plain", bytes, Limits);
    }
}
