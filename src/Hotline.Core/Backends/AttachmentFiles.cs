using System.Text;
using System.Text.RegularExpressions;
using Hotline.Core.Chat;

namespace Hotline.Core.Backends;

/// <summary>
/// Attachments a CLI reads from disk (agy's images and PDFs, Codex's PDFs): saved under safe, unique names in a folder the
/// caller owns and cleans up, and named in the prompt.
/// </summary>
public static partial class AttachmentFiles
{
    /// <summary>The prompt line before the saved PDFs' paths (CliTranscripts reads it back as "[attached: name]").</summary>
    public const string DocumentsHeader = "Attached PDF files (saved on this PC; open them with your file tools):";

    /// <summary>Writes each attachment into <paramref name="dir"/> (created) and returns the full paths, in order.</summary>
    public static IReadOnlyList<string> Save(string dir, IReadOnlyList<Attachment> attachments)
    {
        if (attachments.Count == 0) return [];
        Directory.CreateDirectory(dir);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();
        foreach (var attachment in attachments)
        {
            var name = SafeName(attachment);
            var unique = name;
            for (var i = 2; !used.Add(unique); i++)
                unique = $"{Path.GetFileNameWithoutExtension(name)}-{i}{Path.GetExtension(name)}";
            var path = Path.Combine(dir, unique);
            File.WriteAllBytes(path, attachment.Data);
            paths.Add(path);
        }
        return paths;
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

    [GeneratedRegex(@"^(con|prn|aux|nul|com[0-9]|lpt[0-9])(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();
}
