using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends;

/// <summary>
/// A CLI chat's messages from the CLI's own history, for reopening a chat whose messages Hotline didn't keep
/// (keepInHotline off, the default): Claude Code's session file, Codex's rollout file, agy's conversation database.
/// Read-only; missing, unreadable, unsupported or oversized history gives null, and the chat opens as before
/// (empty, still resumable). Hotline's own wrapping of what it sent (earlier turns, instructions, attached files) is
/// removed so the messages read as typed (chat.cliTranscripts).
/// </summary>
public static partial class CliTranscripts
{
    private const int MaxSearchEntries = 50_000;
    private const int MaxReadBytes = 16 * 1024 * 1024;
    private const int MaxMessages = 512;
    private const int MaxTextChars = 512 * 1024;

    public static Task<IReadOnlyList<HistoryStore.Entry>?> ReadAsync(BackendType type, string sessionId, string home, string backendId,
        CancellationToken ct) => Task.Run(() => Read(type, sessionId, home, backendId, ct), ct);

    public static IReadOnlyList<HistoryStore.Entry>? Read(BackendType type, string sessionId, string home, string backendId)
        => Read(type, sessionId, home, backendId, CancellationToken.None);

    private static IReadOnlyList<HistoryStore.Entry>? Read(BackendType type, string sessionId, string home, string backendId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!SafeId().IsMatch(sessionId)) return null; // an id is only ever a file name, never a path
        try
        {
            var transcript = new Transcript(backendId);
            switch (type)
            {
                case BackendType.ClaudeCode when FirstFile(Path.Combine(home, ".claude", "projects"), sessionId + ".jsonl", ct) is { } claude:
                    ReadClaude(claude, transcript, ct);
                    break;
                case BackendType.Codex when FirstFile(Path.Combine(home, ".codex", "sessions"), "rollout-*-" + sessionId + ".jsonl", ct) is { } codex:
                    ReadCodex(codex, transcript, ct);
                    break;
                case BackendType.Antigravity:
                    ReadAgy(Path.Combine(home, ".gemini", "antigravity-cli", "conversations", sessionId + ".db"), transcript, ct);
                    break;
            }
            ct.ThrowIfCancellationRequested();
            return transcript.Finish();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return null;
        }
    }

    private static string? FirstFile(string root, string pattern, CancellationToken ct)
    {
        if (!Directory.Exists(root)) return null;
        const FileAttributes skipped = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
        var options = new EnumerationOptions
        {
            AttributesToSkip = 0, RecurseSubdirectories = true, MaxRecursionDepth = 16, IgnoreInaccessible = true,
        };
        var files = new FileSystemEnumerable<string?>(root, (ref FileSystemEntry entry) =>
            !entry.IsDirectory && (entry.Attributes & skipped) == 0
            && FileSystemName.MatchesSimpleExpression(pattern, entry.FileName, OperatingSystem.IsWindows())
                ? entry.ToFullPath() : null, options)
        {
            ShouldRecursePredicate = (ref FileSystemEntry entry) => (entry.Attributes & skipped) == 0,
        };
        // Count directories and nonmatching files too, so a missing session still has a search limit.
        foreach (var file in files.Take(MaxSearchEntries))
        {
            ct.ThrowIfCancellationRequested();
            if (file is not null) return file;
        }
        return null;
    }

    // ---- common -------------------------------------------------------------------------------------------------

    /// <summary>Collects messages within the display budget and merges consecutive answer records.</summary>
    private sealed class Transcript(string backendId)
    {
        private readonly List<HistoryStore.Entry> _entries = [];
        private readonly StringBuilder _answer = new();
        private int _textChars;

        public void Add(ChatRole role, string raw, DateTimeOffset at)
        {
            // A session Hotline started with earlier turns replayed (after a rewind or a connection switch): show them too.
            if (role == ChatRole.User && _entries.Count == 0 && _answer.Length == 0)
                foreach (var (replayedRole, replayed) in Replayed(raw)) Add(replayedRole, replayed, at, unwrap: false);
            Add(role, raw, at, unwrap: true);
        }

        private void Add(ChatRole role, string raw, DateTimeOffset at, bool unwrap)
        {
            var text = role == ChatRole.User && unwrap ? Unwrap(raw) : raw.Trim();
            if (text.Length == 0 && role == ChatRole.User && raw.Trim().Length > 0) text = "[attachment]";
            if (text.Length == 0) return;
            IReadOnlyList<HistoryStore.AttachmentInfo> files = [];
            if (role == ChatRole.User) (text, files) = RestorePdfs(SplitAttached(text));
            var continuing = role == ChatRole.Assistant && _answer.Length > 0;
            _textChars += text.Length + (continuing ? 2 : 0);
            if (_textChars > MaxTextChars || (!continuing && _entries.Count >= MaxMessages))
                throw new InvalidDataException("CLI transcript exceeds the display budget.");
            if (continuing)
            {
                _answer.Append("\n\n").Append(text);
                return;
            }
            FlushAnswer();
            _entries.Add(new HistoryStore.Entry($"cli-{_entries.Count}", role, role == ChatRole.User ? text : "", at, backendId, files));
            if (role == ChatRole.Assistant) _answer.Append(text);
        }

        private void FlushAnswer()
        {
            if (_answer.Length == 0) return;
            _entries[^1] = _entries[^1] with { Text = _answer.ToString() };
            _answer.Clear();
        }

        public IReadOnlyList<HistoryStore.Entry>? Finish()
        {
            FlushAnswer();
            return _entries.Count > 0 ? _entries : null;
        }
    }

    /// <summary>
    /// What the user typed, from what Hotline sent: earlier turns and instructions (on a fresh session) are dropped,
    /// attached files and images become "[attached: name]" lines, and the "look at the attachment" stand-in is empty.
    /// </summary>
    public static string Unwrap(string sent)
    {
        var text = sent.ReplaceLineEndings("\n");
        const string marker = "\nNew message:\n";
        var newMessage = AttachedFileText.LastIndexOutsideFiles(text, marker);
        if (newMessage >= 0) text = text[(newMessage + marker.Length)..];
        else if (text.StartsWith("Instructions for this conversation:\n", StringComparison.Ordinal))
        {
            var end = text.IndexOf("\n\n", StringComparison.Ordinal);
            text = end < 0 ? "" : text[(end + 2)..];
        }
        var files = new List<string>();
        text = AttachedFileText.Strip(text, files.Add);
        var attached = new List<string>();
        foreach (Match m in AttachedImages().Matches(text))
            attached.AddRange(m.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Path.GetFileName(l.TrimStart('-', ' ').Trim())));
        text = AttachedImages().Replace(text, "");
        attached.AddRange(files);
        // Hotline's stand-in for "attachments only" isn't something the user typed.
        text = string.Join("\n", text.Split('\n').Where(l => l.Trim() is not ("Please look at the attached file(s)." or "Please look at the attachment(s)."))).Trim();
        return string.Join("\n", new[] { text }.Concat(attached.Select(a => $"[attached: {a}]")).Where(s => s.Length > 0));
    }

    /// <summary>
    /// "[attached: name]" lines at the end of a user message become its files (by name; their bytes aren't kept), so a
    /// reopened chat knows which files Regenerate would miss, as for a chat Hotline kept itself.
    /// </summary>
    private static (string Text, IReadOnlyList<HistoryStore.AttachmentInfo> Files) SplitAttached(string text)
    {
        var lines = text.Split('\n').ToList();
        var files = new List<HistoryStore.AttachmentInfo>();
        while (lines.Count > 0 && AttachedLine().Match(lines[^1]) is { Success: true } m)
        {
            var name = m.Groups[1].Value;
            var kind = name == "image" ? AttachmentKind.Image
                : name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? AttachmentKind.Document : AttachmentKind.Text;
            files.Insert(0, new HistoryStore.AttachmentInfo(name, kind, ""));
            lines.RemoveAt(lines.Count - 1);
        }
        return files.Count == 0 ? (text, []) : (string.Join("\n", lines).Trim(), files);
    }

    /// <summary>
    /// A PDF Hotline sent as pages (to a connection that can't read PDFs) comes back as the PDF: the line naming it is
    /// dropped, and its page images and page text become one PDF file again, as the chat showed it.
    /// </summary>
    private static (string Text, IReadOnlyList<HistoryStore.AttachmentInfo> Files) RestorePdfs((string Text, IReadOnlyList<HistoryStore.AttachmentInfo> Files) message)
    {
        var lines = message.Text.Split('\n').ToList();
        if (!lines.Any(l => PdfPagePlan.TryReadPageLine(l, out _, out _, out _, out _))) return message;
        var files = message.Files.ToList();
        var kept = new List<string>();
        foreach (var line in lines)
        {
            if (!PdfPagePlan.TryReadPageLine(line, out var pdf, out var pages, out var images, out var text)) { kept.Add(line); continue; }
            var at = -1;
            void Take(int index)
            {
                if (index < 0) return;
                at = at < 0 ? index : Math.Min(at, index);
                files[index] = null!; // removed below; indexes stay put meanwhile
            }
            for (var i = 0; images && i < pages; i++)
                Take(files.FindIndex(f => f is { Kind: AttachmentKind.Image, Name: "image" }));
            var stem = Path.GetFileNameWithoutExtension(pdf) is { Length: > 0 } s ? s : pdf;
            for (var i = 1; text && i <= Math.Min(pages, PdfPagePlan.MaxPages); i++)
            {
                var name = L.F(Strings.Attach_TextIn, $"{stem} p{i}.png");
                Take(files.FindIndex(f => f is { Kind: AttachmentKind.Text } && f.Name == name));
            }
            var restored = new HistoryStore.AttachmentInfo(pdf, AttachmentKind.Document, "application/pdf");
            if (at < 0) files.Add(restored);
            else files[at] = restored;
            files.RemoveAll(f => f is null);
        }
        return (string.Join("\n", kept).Trim(), files);
    }

    /// <summary>The earlier turns Hotline replayed at the start of a fresh CLI session (Claude Code and Codex, or agy's wording).</summary>
    public static IReadOnlyList<(ChatRole Role, string Text)> Replayed(string sent)
    {
        var text = sent.ReplaceLineEndings("\n");
        var turns = new List<(ChatRole, string)>();
        const string claudeStart = "<previous_conversation>\n", claudeEnd = "</previous_conversation>\n\nNew message:\n";
        const string agyStart = "Conversation so far (for context):\n", agyEnd = "\n\nNew message:\n";
        int start, end;
        if ((start = text.IndexOf(claudeStart, StringComparison.Ordinal)) >= 0
            && (end = AttachedFileText.LastIndexOutsideFiles(text, claudeEnd)) > start)
        {
            foreach (Match m in ReplayedTurn().Matches(text[(start + claudeStart.Length)..end]))
                turns.Add((m.Groups[1].Value == "user" ? ChatRole.User : ChatRole.Assistant, m.Groups[2].Value.Trim()));
        }
        else if ((start = text.IndexOf(agyStart, StringComparison.Ordinal)) >= 0
            && (end = AttachedFileText.LastIndexOutsideFiles(text, agyEnd)) > start)
        {
            foreach (var line in text[(start + agyStart.Length)..end].Split('\n'))
            {
                if (line.StartsWith("User: ", StringComparison.Ordinal)) turns.Add((ChatRole.User, line["User: ".Length..]));
                else if (line.StartsWith("Assistant: ", StringComparison.Ordinal)) turns.Add((ChatRole.Assistant, line["Assistant: ".Length..]));
                else if (turns.Count > 0) turns[^1] = (turns[^1].Item1, turns[^1].Item2 + "\n" + line); // a turn of several lines
            }
            for (var i = 0; i < turns.Count; i++) turns[i] = (turns[i].Item1, turns[i].Item2.Trim());
        }
        return turns;
    }

    private static IEnumerable<string> ReadLines(string file, CancellationToken ct)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // the CLI may be writing it
        var length = stream.Length;
        if (length > MaxReadBytes) throw new InvalidDataException("CLI history exceeds the read budget.");
        // Read a fixed-size snapshot so even an unterminated line in a growing file is bounded.
        var data = new byte[(int)length];
        for (var offset = 0; offset < data.Length;)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(64 * 1024, data.Length - offset);
            stream.ReadExactly(data.AsSpan(offset, count));
            offset += count;
        }
        using var reader = new StreamReader(new MemoryStream(data, writable: false));
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (reader.ReadLine() is not { } line) yield break;
            yield return line;
        }
    }

    /// <summary>One line's JSON, or null; the caller disposes it (no copy of large lines).</summary>
    private static JsonDocument? Parse(string line)
    {
        try { return JsonDocument.Parse(line); }
        catch (JsonException) { return null; }
    }

    /// <summary>Turns Codex adds itself (not the user's words).</summary>
    private static readonly string[] CodexContext = ["<environment_context>", "<user_instructions>", "<permissions instructions>"];

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset Time(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
            ? t : DateTimeOffset.UnixEpoch;

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{1,128}$")]
    private static partial Regex SafeId();

    [GeneratedRegex(@"Attached (?:images|PDF files) \([^\n]*\):\n((?:- [^\n]*\n?)+)\n?")]
    private static partial Regex AttachedImages();

    [GeneratedRegex(@"^\[attached: (.+)\]$")]
    private static partial Regex AttachedLine();

    [GeneratedRegex("<turn role=\"(user|assistant)\">\n(.*?)\n</turn>\n(?=<turn role=\"|$)", RegexOptions.Singleline)]
    private static partial Regex ReplayedTurn();
}
