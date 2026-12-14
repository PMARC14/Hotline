using System.Text;
using System.Text.RegularExpressions;
using Hotline.Core.Chat;

namespace Hotline.Core.Backends;

/// <summary>
/// Attachments a CLI reads from disk (agy's images and PDFs): saved under safe, unique names in a folder the
/// caller owns and cleans up, and named in the prompt.
/// </summary>
public static partial class AttachmentFiles
{
    /// <summary>The prompt line before the saved PDFs' paths (CliTranscripts reads it back as "[attached: name]").</summary>
    public const string DocumentsHeader = "Attached PDF files (saved on this PC; open them with your file tools):";

    /// <summary>Writes each attachment into <paramref name="dir"/> (created) and returns the full paths, in order.</summary>
    public static IReadOnlyList<string> Save(string dir, IReadOnlyList<Attachment> attachments) => Save(dir, attachments, null);

    /// <summary>Most names tried for one attachment before giving up.</summary>
    internal const int MaxNameAttempts = 1000;

    /// <param name="create">Creates a new file or fails with an IOException if it exists (tests replace it).</param>
    internal static IReadOnlyList<string> Save(string dir, IReadOnlyList<Attachment> attachments, Func<string, Stream>? create)
    {
        create ??= p => new FileStream(p, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (attachments.Count == 0) return [];
        Directory.CreateDirectory(dir);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();
        foreach (var attachment in attachments)
        {
            var name = SafeName(attachment);
            var stem = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            if (ext.Length > 16) ext = ext[..16]; // a pathological extension still leaves room for a stem
            for (var i = 1; ; i++)
            {
                if (i > MaxNameAttempts) throw new IOException($"No free file name for {name} in the attachments folder.");
                var unique = Fit(stem, i == 1 ? "" : $"-{i}", ext);
                if (!used.Add(unique)) continue;
                var path = Path.Combine(dir, unique);
                Stream stream;
                try
                {
                    // CreateNew: never overwrite a file that is already there (an NTFS 8.3 short-name alias can collide
                    // with a different long name); a taken name moves on to the next suffix. Only creation counts as a
                    // collision: a failed write (disk full, quota) must surface, not look like a taken name.
                    stream = create(path);
                }
                catch (IOException) when (File.Exists(path)) { continue; }
                try
                {
                    using (stream) stream.Write(attachment.Data);
                }
                catch
                {
                    try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    throw;
                }
                paths.Add(path);
                break;
            }
        }
        return paths;
    }

    /// <summary>Longest saved file name (characters), suffix and extension included.</summary>
    public const int MaxNameLength = 120;

    private static string Fit(string stem, string suffix, string ext)
    {
        var room = Math.Max(1, MaxNameLength - suffix.Length - ext.Length);
        if (stem.Length > room)
        {
            var cut = char.IsHighSurrogate(stem[room - 1]) ? room - 1 : room;
            stem = stem[..Math.Max(cut, 1)];
        }
        return stem + suffix + ext;
    }

    /// <summary>Deletes the sub-folders of <paramref name="dir"/> last written before now minus <paramref name="olderThan"/>;
    /// returns how many went. A folder still open stays for the next prune.</summary>
    public static int PruneFolders(string dir, TimeSpan olderThan, DateTime nowUtc) =>
        PruneFolders(dir, olderThan, nowUtc, Directory.EnumerateDirectories, Directory.GetLastWriteTimeUtc);

    /// <summary>Pruning is housekeeping: a folder that can't be listed, dated or deleted (access denied, in use) stays.</summary>
    internal static int PruneFolders(string dir, TimeSpan olderThan, DateTime nowUtc,
        Func<string, IEnumerable<string>> enumerate, Func<string, DateTime> lastWrite)
    {
        var cutoff = nowUtc - olderThan;
        var removed = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            foreach (var sub in enumerate(dir).ToList())
            {
                try
                {
                    if (lastWrite(sub) >= cutoff) continue;
                    Directory.Delete(sub, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                removed++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return removed;
    }

    /// <summary>Deletes the files directly in <paramref name="dir"/> last written before now minus <paramref name="olderThan"/>
    /// (image copies a crashed turn left behind); returns how many went. A locked file stays for the next prune.</summary>
    public static int PruneFiles(string dir, TimeSpan olderThan, DateTime nowUtc)
    {
        var cutoff = nowUtc - olderThan;
        var removed = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            foreach (var file in Directory.EnumerateFiles(dir).ToList())
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                removed++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return removed;
    }

    /// <summary>The attachment's own file name made safe for Windows; a PDF always ends in .pdf (CLIs tell files by it).</summary>
    public static string SafeName(Attachment attachment)
    {
        var name = SafeFileName(Path.GetFileName(attachment.Name.Replace('\\', '/').Split('/')[^1]));
        if (attachment.Kind == AttachmentKind.Document)
        {
            if (name.Length == 0) name = "document";
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name = SafeFileName(name + ".pdf");
            return name;
        }
        return name.Length == 0 ? "image.png" : name;
    }

    /// <summary>The prompt block naming saved PDFs (empty when there are none).</summary>
    public static string DocumentsBlock(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return "";
        var sb = new StringBuilder().Append(DocumentsHeader).Append('\n');
        foreach (var p in paths) sb.Append("- ").Append(p).Append('\n');
        return sb.Append('\n').ToString();
    }

    /// <summary>A name with no path parts, reserved characters or Windows device names (may be empty).</summary>
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c == ':' ? '_' : c).ToArray()).Trim('.', ' ');
        cleaned = cleaned.Replace("..", "_");
        // CON.png, NUL.pdf, COM1.png… are devices to Windows whatever the extension: writing one fails (or goes to the device).
        return DeviceName().IsMatch(cleaned) ? "_" + cleaned : cleaned;
    }

    [GeneratedRegex(@"^(con|prn|aux|nul|(com|lpt)[0-9\u00B9\u00B2\u00B3])(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();
}
