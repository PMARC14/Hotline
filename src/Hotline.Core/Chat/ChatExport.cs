using System.Globalization;
using System.Text;
using Hotline.Core.Backends;

namespace Hotline.Core.Chat;

/// <summary>
/// A chat as Markdown (attachments by name only): the "Continue in" handoff a CLI reads, and the file "Export this chat"
/// saves, which also names who wrote each message and when.
/// </summary>
public static class ChatExport
{
    /// <summary>Headings for an export: the user's label, a connection id → its name, the time zone for the times.</summary>
    public sealed record Labels(string You, Func<string?, string> Connection, TimeZoneInfo Zone);

    /// <summary>The longest file name <see cref="FileName"/> makes, before ".md".</summary>
    public const int MaxFileNameLength = 80;

    public static string Markdown(string title, IReadOnlyList<ChatMessage> messages, Labels? labels = null)
    {
        var sb = new StringBuilder().Append("# ").AppendLine(title.Length > 0 ? title : "Hotline chat").AppendLine();
        foreach (var m in messages)
        {
            sb.Append("## ").AppendLine(labels is null ? (m.Role == ChatRole.User ? "User" : "Assistant") : Heading(m, labels)).AppendLine();
            sb.AppendLine((m.Typed ?? m.Text).TrimEnd());
            foreach (var a in m.Attachments) AppendAttachment(sb, a.Name);
            foreach (var name in m.MissingAttachments) AppendAttachment(sb, name);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static void AppendAttachment(StringBuilder sb, string name)
    {
        // An inline code span keeps even raw URLs, HTML and Markdown punctuation literal.
        var fence = new string('`', AttachedFileText.LongestBacktickRun(name) + 1);
        sb.Append(fence).Append("[attached: ").Append(name.ReplaceLineEndings(" ")).Append(']').AppendLine(fence);
    }

    private static string Heading(ChatMessage m, Labels labels)
    {
        var who = m.Role == ChatRole.User ? labels.You : labels.Connection(m.BackendId);
        var at = TimeZoneInfo.ConvertTime(m.At, labels.Zone);
        return $"{who} · {at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// A file name for the chat titled <paramref name="title"/>: characters Windows refuses become spaces, reserved device
    /// names (CON, NUL.txt…) get a suffix, trailing dots and spaces go, and it is at most <see cref="MaxFileNameLength"/>.
    /// </summary>
    public static string FileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Join(' ', new string(title.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > MaxFileNameLength) name = name[..(char.IsHighSurrogate(name[MaxFileNameLength - 1]) ? MaxFileNameLength - 1 : MaxFileNameLength)];
        name = name.TrimEnd('.', ' ', '…');
        if (name.Trim('.').Length == 0) name = "Hotline chat";
        var stem = name.Split('.')[0].Trim().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
            || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '0' and <= '9'))
        {
            var dot = name.IndexOf('.'); // Windows reads the name up to its first dot: the suffix goes before it
            name = dot < 0 ? name + " chat" : name[..dot].TrimEnd() + " chat" + name[dot..];
        }
        return name + ".md";
    }
}
