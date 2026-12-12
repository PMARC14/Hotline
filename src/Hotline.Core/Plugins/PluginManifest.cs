using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hotline.Core.Platform;
using Hotline.Core.Processes;

namespace Hotline.Core.Plugins;

/// <summary>
/// A plugin's <c>plugin.json</c>: what it is called, the program Hotline starts for each request (run in the plugin's folder)
/// and what it provides. Read leniently: a broken file gives a problem to show, never an exception.
/// </summary>
public sealed record PluginManifest(string Name, string Command, IReadOnlyList<string> Args, IReadOnlyList<string> ProvidesList, int RefreshSeconds)
{
    public const int CurrentVersion = 1;
    public const int MinRefreshSeconds = 60, DefaultRefreshSeconds = 120;
    public const int MaxArgs = 32, MaxArgLength = 1024;
    internal const string MetersCapability = "meters", TextCapability = "text";

    public bool Provides(string what) => ProvidesList.Contains(what, StringComparer.OrdinalIgnoreCase);
    public string CommandLine => DisplayCommandLine(Command);

    internal string DisplayCommandLine(string program) => CommandLineForDisplay(WindowsCommandLine.Build(program, Args));

    internal bool SameCommandAndCapabilities(PluginManifest other) =>
        Command == other.Command && Args.SequenceEqual(other.Args, StringComparer.Ordinal) &&
        ProvidesList.Count == other.ProvidesList.Count && ProvidesList.All(other.Provides);

    private static string CommandLineForDisplay(string line) => string.Concat(line.Select(c =>
        char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            ? $"\\u{(int)c:X4}" : c.ToString()));

    public static (PluginManifest? Manifest, string? Problem) Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "plugin.json is not an object");
            var version = root.TryGetProperty("version", out var v) && v.TryGetInt32(out var n) ? n : 0;
            if (version != CurrentVersion) return (null, $"plugin.json version {version} is not {CurrentVersion}");
            var command = Text(root, "command")?.Trim();
            if (string.IsNullOrEmpty(command)) return (null, "plugin.json has no command");
            // One program, as written: no quotes to break out of, no line breaks or NUL to cut the command line, never a share.
            if (command.IndexOfAny(['"', '\0', '\r', '\n']) >= 0) return (null, "plugin.json's command has quotes or line breaks");
            if (SafeDirectory.IsShareOrDevice(command)) return (null, "plugin.json's command is on a network share or device");
            var args = Strings(root, "args");
            if (args.Count > MaxArgs || args.Any(a => a.Length > MaxArgLength || a.IndexOfAny(['\0', '\r', '\n']) >= 0))
                return (null, $"plugin.json's args: at most {MaxArgs}, each one line of {MaxArgLength} characters");
            var provides = new List<string>();
            if (root.TryGetProperty("provides", out var list))
            {
                if (list.ValueKind != JsonValueKind.Array) return (null, "plugin.json's provides must be an array");
                foreach (var item in list.EnumerateArray())
                {
                    var capability = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                    if (capability is null || (!capability.Equals(MetersCapability, StringComparison.OrdinalIgnoreCase) &&
                        !capability.Equals(TextCapability, StringComparison.OrdinalIgnoreCase)))
                        return (null, "plugin.json's provides only supports meters and text");
                    if (!provides.Contains(capability, StringComparer.OrdinalIgnoreCase)) provides.Add(capability);
                }
            }
            var name = PluginText.Clean(Text(root, "name") ?? "", 64) is { Length: > 0 } given ? given : PluginText.Clean(Path.GetFileName(command), 64);
            var refresh = root.TryGetProperty("refreshSeconds", out var r) && r.TryGetInt32(out var seconds) ? seconds : DefaultRefreshSeconds;
            return (new PluginManifest(name, command, args, provides,
                Math.Clamp(refresh, MinRefreshSeconds, 24 * 3600)), null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (null, $"plugin.json can't be read: {PluginText.Clean(ex.Message, 200)}");
        }
    }

    private static string? Text(JsonElement o, string key) =>
        o.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static List<string> Strings(JsonElement o, string key) =>
        o.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];
}

/// <summary>A plugin's folder: its manifest, or why it can't be used.</summary>
public sealed record PluginEntry(string Id, string Folder, PluginManifest? Manifest, string? Problem);

public static partial class PluginCatalog
{
    public const int MaxManifestBytes = 64 * 1024;

    public static IReadOnlyList<PluginEntry> Installed(string pluginsDir)
    {
        if (!SafeDirectory.IsUnlinkedLocalPath(pluginsDir, directory: true)) return [];
        return Find(pluginsDir, Directory.EnumerateDirectories(pluginsDir).Select(Path.GetFileName).OfType<string>()
            .Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The plugins listed in <c>plugins.enabled</c> that have a folder under <paramref name="pluginsDir"/>. An id is a plain
    /// folder name (letters, digits, '-' and '_'); the folder must really be there (no junction or link to elsewhere).
    /// Nothing else in the plugins folder runs.
    /// </summary>
    public static IReadOnlyList<PluginEntry> Find(string pluginsDir, IEnumerable<string>? enabled)
    {
        var found = new List<PluginEntry>();
        if (!SafeDirectory.IsUnlinkedLocalPath(pluginsDir, directory: true)) return found;
        var root = Path.GetFullPath(pluginsDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        foreach (var id in (enabled ?? []).Where(IsId).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.GetFullPath(Path.Combine(root, id));
            if (!folder.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var file = Path.Combine(folder, "plugin.json");
            try
            {
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists) continue;
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) { found.Add(new(id, folder, null, "the plugin folder is a link to another place")); continue; }
                var info = new FileInfo(file);
                if (!info.Exists) continue;
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > MaxManifestBytes)
                { found.Add(new(id, folder, null, "plugin.json is a link or larger than 64 KB")); continue; }
                var (manifest, problem) = PluginManifest.Parse(File.ReadAllText(file));
                found.Add(new(id, folder, manifest, problem));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                found.Add(new(id, folder, null, $"plugin.json can't be read: {PluginText.Clean(ex.Message, 200)}"));
            }
        }
        return found;
    }

    private static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    public static bool IsId(string? id) => id is not null && Id().IsMatch(id) && !Reserved.Contains(id, StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")]
    private static partial Regex Id();
}

/// <summary>Plain text from a plugin with control characters, format characters and terminal escapes removed.</summary>
public static partial class PluginText
{
    private const string Ellipsis = "…";

    public static string Clean(string? text, int max)
    {
        var s = Space().Replace(RemoveUnsafe(text ?? "", multiline: false), " ").Trim();
        if (s.Length <= max) return s;
        if (max <= 0) return "";
        var cut = max - Ellipsis.Length;
        if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
        return s[..cut] + Ellipsis;
    }

    internal static string CleanMultiline(string text, int maxBytes)
    {
        var s = RemoveUnsafe(text.Replace("\r\n", "\n").Replace('\r', '\n'), multiline: true);
        if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
        var remaining = maxBytes - Encoding.UTF8.GetByteCount(Ellipsis);
        if (remaining < 0) return "";
        var cut = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            remaining -= rune.Utf8SequenceLength;
            if (remaining < 0) break;
            cut += rune.Utf16SequenceLength;
        }
        return s[..cut] + Ellipsis;
    }

    private static string RemoveUnsafe(string text, bool multiline)
    {
        var s = Escape().Replace(text, "");
        var clean = new StringBuilder(s.Length);
        Span<char> chars = stackalloc char[2];
        foreach (var rune in s.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var separator = category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            if (multiline && (rune.Value is '\n' or '\u0085' || separator)) clean.Append('\n');
            else if (separator || category is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                if (!multiline) clean.Append(' ');
            }
            else clean.Append(chars[..rune.EncodeToUtf16(chars)]);
        }
        return clean.ToString();
    }

    // CSI, OSC, other terminal control strings, and short ESC sequences. Terminal commands can use ESC or C1 controls.
    [GeneratedRegex(@"(?:\x1B\[|\x9B)[0-?]*[ -/]*[@-~]?|" +
        @"(?:\x1B\]|\x9D)[^\x07\x1B\x9C]*(?:\x07|\x1B\\|\x9C)?|" +
        @"(?:\x1B[P^_X]|[\x90\x98\x9E\x9F])[^\x1B\x9C]*(?:\x1B\\|\x9C)?|" +
        @"\x1B[ -/]*[0-~]?")]
    private static partial Regex Escape();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
