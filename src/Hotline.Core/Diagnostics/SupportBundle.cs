using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Diagnostics;

/// <summary>
/// A zip to attach to a bug report: <c>report.txt</c> (versions, Windows, settings problems, connection types, the bar's
/// size, settings from a fixed list of harmless ones) and the end of <c>hotline.log</c>. It reads no other file: never chats,
/// memory, prompts, actions, MCP servers, connection files or pictures. Everything in it is scrubbed: secret-shaped text,
/// emails, the profile folder (as %USERPROFILE%), the user and machine names; the log also loses MCP servers' output, agy's
/// command line and the names of attached files.
/// </summary>
public static partial class SupportBundle
{
    public const int MaxLogBytes = 1_000_000;

    /// <summary>What the app knows about itself (the bar summary is counts only, never a button's text).</summary>
    public sealed record Facts(string AppVersion, string Windows, string Runtime, bool Packaged, IReadOnlyList<string> Problems, string Toolbar);

    /// <summary>What must never appear in the bundle: the profile folder, the user name, the machine name.</summary>
    public sealed record Identity(string UserProfile, string UserName, string MachineName)
    {
        public static Identity Current => new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);
    }

    public static string FileName(DateTimeOffset now) => $"hotline-support-{now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.zip";

    /// <param name="logPath">The log; its rotated file (<c>.1</c>) is read before it. Missing: an empty log in the bundle.</param>
    public static void Write(Stream output, string logPath, Facts facts, HotlineSettings settings, Identity identity) =>
        Write(output, logPath, Report(facts, settings), identity);

    /// <param name="report">From <see cref="Report"/>, made where the settings are safe to read (the app's UI thread).</param>
    public static void Write(Stream output, string logPath, string report, Identity identity)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Add(zip, "report.txt", Scrub(report, identity));
        Add(zip, "hotline.log", Scrub(LogForBundle(LogTail(logPath)), identity));
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    public const int MaxProblems = 50;

    /// <summary>The report's text before scrubbing (<see cref="Write(Stream, string, string, Identity)"/> scrubs it).</summary>
    public static string Report(Facts facts, HotlineSettings s)
    {
        var sb = new StringBuilder();
        sb.Append("Hotline ").Append(facts.AppVersion).Append(facts.Packaged ? " (packaged)" : " (not packaged)").Append('\n');
        sb.Append("Windows: ").Append(facts.Windows).Append('\n');
        sb.Append("Runtime: ").Append(facts.Runtime).Append('\n');
        sb.Append("Language: ").Append(CultureInfo.CurrentUICulture.Name).Append('\n');
        sb.Append("Created: ").Append(DateTimeOffset.UtcNow.ToString("u", CultureInfo.InvariantCulture)).Append("\n\n");

        sb.Append("Settings problems:\n");
        if (facts.Problems.Count == 0) sb.Append("  none\n");
        foreach (var p in facts.Problems.Take(MaxProblems)) sb.Append("  ").Append(ProblemLine(p)).Append('\n');
        if (facts.Problems.Count > MaxProblems) sb.Append("  … and ").Append(facts.Problems.Count - MaxProblems).Append(" more\n");

        sb.Append("\nConnections (types only):\n");
        if (s.Chat.Connections.Count == 0) sb.Append("  none\n");
        foreach (var c in s.Chat.Connections)
        {
            sb.Append("  ").Append(c.Type);
            if (string.Equals(c.Id, s.Chat.DefaultBackend, StringComparison.OrdinalIgnoreCase)) sb.Append(" (default)");
            sb.Append(": tools ").Append(c.Tools).Append(", keepCliSessions ").Append(Bool(c.KeepCliSessions))
              .Append(", keepInHotline ").Append(Bool(c.KeepInHotline)).Append(", model ").Append(c.Model is { Length: > 0 } ? "set" : "default")
              .Append(", endpoint ").Append(c.Endpoint is { Length: > 0 } ? "set" : "default").Append('\n');
        }

        sb.Append("\nToolbar: ").Append(facts.Toolbar).Append("\n\nSettings:\n");
        foreach (var (key, value) in Allowed(s)) sb.Append("  ").Append(key).Append(" = ").Append(value).Append('\n');
        return sb.ToString();
    }

    /// <summary>Settings that say how Hotline behaves and never hold text, paths or names.</summary>
    private static IEnumerable<(string, string)> Allowed(HotlineSettings s)
    {
        yield return ("general.language", Languages.Resolve(s.General.Language)?.Name
            ?? (string.IsNullOrWhiteSpace(s.General.Language) || s.General.Language.Trim().Equals(Languages.System, StringComparison.OrdinalIgnoreCase) ? Languages.System : "other"));
        yield return ("activation.tap", s.Activation.Tap.ToString());
        yield return ("activation.hold", s.Activation.Hold.ToString());
        yield return ("activation.fallbackHotkey", s.Activation.FallbackHotkey is { Length: > 0 } ? "set" : "none");
        yield return ("window.width", s.Window.Width.ToString());
        yield return ("window.chatWidth", s.Window.ChatWidth?.ToString() ?? "default");
        yield return ("window.minWidth", Int(s.Window.MinWidth));
        yield return ("window.maxWidth", Int(s.Window.MaxWidth));
        yield return ("window.minHeight", Int(s.Window.MinHeight));
        yield return ("window.maxHeightPercent", s.Window.MaxHeightPercent.ToString(CultureInfo.InvariantCulture));
        yield return ("window.growMode", s.Window.GrowMode.ToString());
        yield return ("window.growDirection", s.Window.GrowDirection.ToString());
        yield return ("window.hideOnBlur", Bool(s.Window.HideOnBlur));
        yield return ("window.alwaysOnTop", Bool(s.Window.AlwaysOnTop));
        yield return ("window.theme", s.Window.Theme.ToString());
        yield return ("window.backdrop", s.Window.Backdrop.ToString());
        yield return ("window.scrollbar", s.Window.Scrollbar.ToString());
        yield return ("window.fontSize", s.Window.FontSize is { } size ? Int(size) : "default");
        yield return ("chat.saveHistory", Bool(s.Chat.SaveHistory));
        yield return ("chat.historyRetentionDays", Int(s.Chat.HistoryRetentionDays));
        yield return ("chat.cliTranscripts", Bool(s.Chat.CliTranscripts));
        yield return ("chat.notifyWhenDone", Bool(s.Chat.NotifyWhenDone));
        yield return ("chat.thinkingIndicator", Bool(s.Chat.ThinkingIndicator));
        yield return ("chat.attachSelection", s.Chat.AttachSelection.ToString());
        yield return ("chat.ocr", s.Chat.Ocr.ToString());
        yield return ("chat.maxImagePixels", Int(s.Chat.MaxImagePixels));
        yield return ("chat.memory", Bool(s.Chat.Memory));
        yield return ("chat.memoryTool", s.Chat.MemoryTool.ToString());
        yield return ("diagnostics.verboseLogging", Bool(s.Diagnostics.VerboseLogging));
        yield return ("diagnostics.testLinks", Bool(s.Diagnostics.TestLinks));
    }

    /// <summary>
    /// A problem keeps its shape (which setting, what is wrong) but never a value someone typed, a connection file's name, an
    /// MCP server or tool, or a custom button's id: quoted text becomes "…", the others a placeholder.
    /// </summary>
    public static string ProblemLine(string problem)
    {
        var text = Quoted().Replace(LogText.Redact(problem).ReplaceLineEndings(" "), "\"…\"");
        text = JsonFile().Replace(text, m => KnownFiles.Contains(m.Value, StringComparer.OrdinalIgnoreCase) ? m.Value : "[file].json");
        return Named().Replace(text, "$1[name]");
    }

    private static readonly string[] KnownFiles = ["settings.json", "toolbar.json", "mcp.json", "state.json"];

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_.\-])[\p{L}\p{N}_.\-]+\.json\b")]
    private static partial Regex JsonFile();

    [GeneratedRegex(@"\b(tools\.approvals\.|buttons\.|connections[/\\])[^\s.,:;)]+")]
    private static partial Regex Named();

    private static string Bool(bool b) => b ? "true" : "false";
    private static string Int(int i) => i.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Log records with user data keep only their shape, including older entries that logged Continue in arguments.
    /// </summary>
    public static string LogForBundle(string log)
    {
        log = OrphanedContinuation().Replace(log, "");
        log = McpRecord().Replace(log, "${head}mcp [server output]");
        log = ContinuedIn().Replace(log, "${head}continued in [target]");
        log = AgyStarted().Replace(log, "${head}agy started: [command line]");
        log = CliErrorText().Replace(log, "${head}${what}: [CLI output removed]");
        log = OcrDone().Replace(log, "${head}OCR: ${n} chars from [file] (${how} the image)");
        return OcrFailed().Replace(log, "${head}OCR of [file] failed");
    }

    // FileLog indents continuation lines. A size cut can leave them at the start of the tail.
    private const string RecordContinuations = @"(?:\r?\n[ \t][^\r\n]*)*";

    [GeneratedRegex(@"\A(?:[ \t][^\r\n]*(?:\r?\n|\z))+")]
    private static partial Regex OrphanedContinuation();

    [GeneratedRegex(@"^(?<head>\S+ [A-Z]+ )(?:mcp |tool (?=[^\r\n]*" + RecordContinuations + @" failed:))[^\r\n]*" + RecordContinuations,
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex McpRecord();

    [GeneratedRegex(@"^(?<head>\S+ [A-Z]+ )continued in [^\r\n]*" + RecordContinuations, RegexOptions.Multiline)]
    private static partial Regex ContinuedIn();

    // Older logs kept a CLI's raw error text after these; current ones keep a category and a length only.
    [GeneratedRegex(@"^(?<head>\S+ [A-Z]+ )(?<what>\w+ turn failed|codex resume failed, starting a new session): (?!\w+ \(\d+ chars of (?:provider|CLI) output not logged\))[^\r\n]*" + RecordContinuations,
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CliErrorText();

    [GeneratedRegex(@"^(?<head>\S+ [A-Z]+ )agy started: [^\r\n]*", RegexOptions.Multiline)]
    private static partial Regex AgyStarted();

    [GeneratedRegex(@"^(?<head>\S+ [A-Z]+ )OCR: (?<n>\d+) chars from [^\r\n]*? \((?<how>with|instead of) the image\)", RegexOptions.Multiline)]
    private static partial Regex OcrDone();

    [GeneratedRegex(@"^(?<head>\S+ [A-Z]+ )OCR of [^\r\n]* failed", RegexOptions.Multiline)]
    private static partial Regex OcrFailed();

    /// <summary>The last <see cref="MaxLogBytes"/> of the rotated log then the current one, from a whole line on.</summary>
    private static string LogTail(string logPath)
    {
        var bytes = new List<byte>();
        var cut = false;
        foreach (var file in new[] { logPath + ".1", logPath })
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // Hotline may be writing it
                var length = stream.Length; // read once: the file may grow or be rotated meanwhile
                var skip = Math.Max(0, length - MaxLogBytes);
                if (skip > 0) { bytes.Clear(); cut = true; } // this file alone fills the limit
                stream.Seek(skip, SeekOrigin.Begin);
                var data = new byte[length - skip];
                var read = 0;
                while (read < data.Length && stream.Read(data, read, data.Length - read) is var n and > 0) read += n;
                bytes.AddRange(data.AsSpan(0, read).ToArray());
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException) { }
        }
        var start = Math.Max(0, bytes.Count - MaxLogBytes);
        if (start > 0 || cut)
        {
            var newline = bytes.IndexOf((byte)'\n', start);
            start = newline < 0 ? bytes.Count : newline + 1; // a whole line: never half a line or half a character
        }
        return Encoding.UTF8.GetString(bytes.GetRange(start, bytes.Count - start).ToArray());
    }

    /// <summary>
    /// Secret-shaped text (as the log does), emails, the profile folder in any spelling (back or forward slashes, doubled in
    /// JSON, any case) and the user and machine names as whole words.
    /// </summary>
    public static string Scrub(string text, Identity me)
    {
        text = LogText.Redact(text);
        text = Email().Replace(text, "[email]");
        if (me.UserProfile.Length > 3)
        {
            var profile = me.UserProfile.TrimEnd('\\', '/');
            foreach (var spelling in new[] { profile.Replace("\\", "\\\\"), profile, profile.Replace('\\', '/'), profile.Replace('\\', '/').Replace(" ", "%20") }.Distinct())
                text = Regex.Replace(text, Regex.Escape(spelling) + @"(?![A-Za-z0-9])", "%USERPROFILE%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        text = Word(text, me.UserName, "[user]");
        return Word(text, me.MachineName, "[machine]");
    }

    private static string Word(string text, string name, string replacement) => name.Trim().Length < 2 ? text
        : Regex.Replace(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(name.Trim()) + @"(?![\p{L}\p{N}])", replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();
}
