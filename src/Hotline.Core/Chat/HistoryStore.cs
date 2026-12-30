using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hotline.Core.Chat;

/// <summary>
/// One JSONL file per conversation (the transcript). Attachments are recorded by name/kind only, never their bytes.
/// A chat kept in a CLI's own history also has a small record, &lt;id&gt;.meta.json (title, connection, CLI session and
/// folder), and may have no transcript at all (connection setting keepInHotline off).
/// </summary>
public sealed class HistoryStore(string directory, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private const string MetaSuffix = ".meta.json";

    public sealed record AttachmentInfo(string Name, AttachmentKind Kind, string MimeType);
    public sealed record Entry(string Id, ChatRole Role, string Text, DateTimeOffset At, string? BackendId, IReadOnlyList<AttachmentInfo> Attachments)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Completed { get; init; }

        /// <summary>The message as the panel holds it: files by name in its text ("[attached: name]"), their bytes not kept.</summary>
        public ChatMessage ToMessage()
        {
            var text = Attachments.Count == 0 ? Text
                : (Text + "\n" + string.Join("\n", Attachments.Select(a => $"[attached: {a.Name}]"))).Trim();
            return new ChatMessage(Id, Role, text, [], At, BackendId)
            {
                Completed = Role == ChatRole.Assistant ? Completed ?? Text.Length > 0 : null,
                Typed = Attachments.Count == 0 ? null : Text,
                MissingAttachments = Attachments.Count == 0 ? [] : Attachments.Select(a => a.Name).ToArray(),
            };
        }
    }

    /// <summary>A chat's record: what Recent chats shows and what resuming its CLI conversation needs.</summary>
    /// <param name="Pinned">Listed at the top of the history list and never pruned.</param>
    public sealed record Meta(string Title, DateTimeOffset LastAt, string? BackendId, string? SessionId, string? WorkingDirectory, int MessageCount,
        bool Pinned = false);

    /// <summary>One line in the Recent menu. HasTranscript false: only the record (the messages are in the CLI's history).</summary>
    public sealed record Summary(string Id, string Title, DateTimeOffset LastAt, int MessageCount, bool HasTranscript = true, string? BackendId = null,
        bool Pinned = false);

    /// <summary>The longest search snippet, in characters (without its ellipses).</summary>
    public const int SnippetLength = 90;

    /// <summary>The most recently used conversations, newest first. Unreadable or empty files are skipped.</summary>
    public IReadOnlyList<Summary> Recent(int count)
    {
        if (!Directory.Exists(directory)) return [];
        var latest = new Dictionary<string, DateTime>();
        var transcripts = new Dictionary<string, FileInfo>();
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
        {
            var id = IdOf(file.Name);
            if (id is null) continue;
            if (file.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase)) transcripts[id] = file;
            if (!latest.TryGetValue(id, out var at) || file.LastWriteTimeUtc > at) latest[id] = file.LastWriteTimeUtc;
        }
        var result = new List<Summary>();
        var listed = 0;
        foreach (var id in latest.OrderByDescending(kv => kv.Value).Select(kv => kv.Key))
        {
            try
            {
                // Past the list size only pinned chats still come (their small record says so).
                var meta = LoadMeta(id);
                if (listed >= count && meta?.Pinned != true) continue;
                // The record is written after the messages: one newer than the transcript describes it, so the messages stay
                // unread. A transcript changed since (by hand, or a failed record write) or a record with no title: read it.
                var hasTranscript = transcripts.TryGetValue(id, out var transcript) && transcript.Length > 0;
                var current = hasTranscript && meta is { Title.Length: > 0, MessageCount: > 0 }
                    && File.GetLastWriteTimeUtc(MetaPathFor(id)) > transcript!.LastWriteTimeUtc;
                IReadOnlyList<Entry> entries = current || !hasTranscript ? [] : Load(id);
                if (current)
                    result.Add(new Summary(id, meta!.Title, meta.LastAt, meta.MessageCount, true, meta.BackendId, meta.Pinned));
                else if (entries.Count > 0)
                {
                    var first = entries.FirstOrDefault(e => e.Role == ChatRole.User && e.Text.Trim().Length > 0)?.Text ?? entries[0].Text;
                    var title = TitleOf(first);
                    result.Add(new Summary(id, title.Length > 0 ? title : "(attachments)", entries[^1].At, entries.Count, true,
                        meta?.BackendId ?? entries.LastOrDefault(e => e.BackendId is not null)?.BackendId, meta?.Pinned == true));
                }
                else if (meta is not null)
                    result.Add(new Summary(id, meta.Title.Length > 0 ? meta.Title : "(attachments)", meta.LastAt, meta.MessageCount, false, meta.BackendId, meta.Pinned));
                else continue;
                if (meta?.Pinned != true) listed++; // pinned chats come on top of the list size
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException) { } // this chat only
        }
        return result;
    }

    /// <summary>A chat's title: its first message on one line, at most 60 characters.</summary>
    public static string TitleOf(string text)
    {
        var title = string.Join(' ', text.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return title.Length > 60 ? title[..60].TrimEnd() + "…" : title;
    }

    /// <exception cref="ArgumentException">The id is not a plain id (<see cref="HistoryIds.IsSafe"/>).</exception>
    public string PathFor(string conversationId) => Path.Combine(directory, $"{Checked(conversationId)}.jsonl");

    private string MetaPathFor(string conversationId) => Path.Combine(directory, Checked(conversationId) + MetaSuffix);

    private static string Checked(string id) => HistoryIds.IsSafe(id) ? id : throw new ArgumentException("Not a conversation id.", nameof(id));

    // Ids come back from file names and links: only plain ones count, so a stray file can't name a path.
    private static string? IdOf(string fileName)
    {
        var id = fileName.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase) ? fileName[..^MetaSuffix.Length]
            : fileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ? fileName[..^".jsonl".Length]
            : null;
        return HistoryIds.IsSafe(id) ? id : null;
    }

    public void Append(string conversationId, ChatMessage m)
    {
        if (!HistoryIds.IsSafe(conversationId)) return;
        Directory.CreateDirectory(directory);
        var entry = new Entry(m.Id, m.Role, m.Text, m.At, m.BackendId,
            m.Attachments.Select(a => new AttachmentInfo(a.Name, a.Kind, a.MimeType)).ToList()) { Completed = m.Completed };
        using var stream = new FileStream(PathFor(conversationId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (stream.Length > 0)
        {
            stream.Position = stream.Length - 1;
            if (stream.ReadByte() != '\n') stream.WriteByte((byte)'\n');
        }
        stream.Write(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry, Json) + "\n"));
    }

    /// <summary>
    /// Opens a chat file for reading the way every reader here does: Recent chats and history search read in the
    /// background, so a reader must never stop the panel appending to the same chat or a rewind replacing it.
    /// </summary>
    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static IEnumerable<string> ReadLines(string path)
    {
        using var reader = new StreamReader(OpenRead(path), System.Text.Encoding.UTF8);
        while (reader.ReadLine() is { } line) yield return line;
    }

    public IReadOnlyList<Entry> Load(string conversationId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!HistoryIds.IsSafe(conversationId)) return [];
        var path = PathFor(conversationId);
        if (!File.Exists(path)) return [];
        // One damaged line (a crash mid-append, a hand edit) skips only that line, never the whole chat.
        var entries = new List<Entry>();
        foreach (var line in ReadLines(path))
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(line) && TryEntry(line) is { } entry) entries.Add(entry);
        }
        ct.ThrowIfCancellationRequested();
        return entries;
    }

    /// <summary>
    /// One transcript line, checked at the read boundary: a record that is valid JSON but lacks what the program relies on (no id or
    /// text, a role that doesn't exist) is skipped on its own; missing optional parts (attachments) are normalised to empty.
    /// </summary>
    private static Entry? TryEntry(string line)
    {
        try
        {
            if (JsonSerializer.Deserialize<Entry>(line, Json) is not { Id: not null, Text: not null } e || !Enum.IsDefined(e.Role)) return null;
            return e with { Attachments = (e.Attachments ?? []).Where(a => a is { Name: not null, MimeType: not null } && Enum.IsDefined(a.Kind)).ToList() };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Edit and resend, regenerate: drops the message <paramref name="messageId"/> and every line after it, rewriting the
    /// file in one replace. Lines before it stay as they were (a damaged one too). False when the chat has no transcript
    /// or the message isn't in it. With <paramref name="keptIds"/> the cut is also made at the first saved message not in that
    /// set: turns on a connection whose messages Hotline doesn't keep were never saved, so the message itself may be missing.
    /// </summary>
    public Task<bool> TruncateFromAsync(string conversationId, string messageId, IReadOnlySet<string>? keptIds = null) => Task.Run(async () =>
    {
        if (!HistoryIds.IsSafe(conversationId)) return false;
        var path = PathFor(conversationId);
        var kept = new System.Text.StringBuilder();
        var found = false;
        try
        {
            foreach (var line in ReadLines(path))
            {
                if (!string.IsNullOrWhiteSpace(line) && TryEntry(line) is { } entry && (entry.Id == messageId || keptIds?.Contains(entry.Id) == false))
                {
                    found = true;
                    break;
                }
                kept.Append(line).Append('\n');
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }

        if (!found) return false;
        await ReplaceWithRetryAsync(path, kept.ToString()).ConfigureAwait(false);
        return true;
    });

    /// <summary>A background read (Recent chats, search) holds a chat file for a moment, and Windows can't replace an open
    /// file: try again briefly before giving up.</summary>
    private static async Task ReplaceWithRetryAsync(string path, string text)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { DurableFile.WriteText(path, text); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < ReplaceAttempts)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }
        }
    }

    private const int ReplaceAttempts = 10;

    public void SaveMeta(string conversationId, Meta meta)
    {
        if (!HistoryIds.IsSafe(conversationId)) return;
        Directory.CreateDirectory(directory);
        var path = MetaPathFor(conversationId);
        DurableFile.WriteText(path, JsonSerializer.Serialize(meta, Json));
    }

    public Meta? LoadMeta(string conversationId)
    {
        if (!HistoryIds.IsSafe(conversationId)) return null;
        var path = MetaPathFor(conversationId);
        if (!File.Exists(path)) return null;
        Meta? meta;
        try { meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { return null; } // a damaged record is no record
        if (meta is null) return null;
        meta = meta with { Title = meta.Title ?? "", MessageCount = Math.Max(0, meta.MessageCount) }; // required parts the file may lack
        // The session ID goes back on a command line: drop anything that isn't a plain ID.
        return CliSession.IsValidId(meta.SessionId) ? meta : meta with { SessionId = null };
    }

    /// <summary>
    /// Pins or unpins a chat (its record; one is made from the transcript when there's none). The chat keeps its place
    /// in the list: the record keeps the chat's last-used time. False when there's no such chat.
    /// </summary>
    public bool SetPinned(string conversationId, bool pinned)
    {
        if (!HistoryIds.IsSafe(conversationId)) return false;
        var files = new[] { PathFor(conversationId), MetaPathFor(conversationId) }.Where(File.Exists).ToArray();
        if (files.Length == 0) return false;
        var lastUsed = files.Max(File.GetLastWriteTimeUtc);
        var meta = LoadMeta(conversationId);
        if (meta is null)
        {
            var entries = Load(conversationId);
            if (entries.Count == 0) return false;
            meta = new Meta(TitleOf(entries.FirstOrDefault(e => e.Role == ChatRole.User && e.Text.Trim().Length > 0)?.Text ?? ""), entries[^1].At,
                entries.LastOrDefault(e => e.BackendId is not null)?.BackendId, null, null, entries.Count);
        }
        if (meta.Pinned == pinned) return true;
        SaveMeta(conversationId, meta with { Pinned = pinned });
        File.SetLastWriteTimeUtc(MetaPathFor(conversationId), lastUsed);
        return true;
    }

    /// <summary>
    /// The chats among <paramref name="ids"/> whose saved messages hold every word of <paramref name="query"/> (any case, in
    /// any of the messages), each with a snippet around the first match. Chats Hotline kept only a record of have no
    /// messages here (the list searches their titles). Unreadable chats are skipped.
    /// </summary>
    public IReadOnlyDictionary<string, string> Search(IEnumerable<string> ids, string query, CancellationToken ct)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = new Dictionary<string, string>();
        if (words.Length == 0) return found;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if (!HistoryIds.IsSafe(id)) continue;
            IReadOnlyList<Entry> entries;
            try { entries = Load(id, ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (entries.Count == 0) continue;
            if (!words.All(w => entries.Any(e => e.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase)))) continue;
            var first = entries.First(e => e.Text.Contains(words[0], StringComparison.CurrentCultureIgnoreCase));
            found[id] = Snippet(first.Text, words);
        }
        return found;
    }

    /// <summary>One line of <paramref name="text"/> around the first of <paramref name="words"/>, at most <see cref="SnippetLength"/> characters.</summary>
    public static string Snippet(string text, IReadOnlyList<string> words)
    {
        var flat = string.Join(' ', text.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        var at = words.Select(w => flat.IndexOf(w, StringComparison.CurrentCultureIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        var start = Math.Max(0, Math.Min(at - SnippetLength / 3, flat.Length - SnippetLength));
        var length = Math.Min(SnippetLength, flat.Length - start);
        return (start > 0 ? "…" : "") + flat.Substring(start, length).Trim() + (start + length < flat.Length ? "…" : "");
    }

    public int Prune(int retentionDays)
    {
        if (!Directory.Exists(directory)) return 0;
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        var deleted = 0;
        // A chat's transcript and record go together, judged by the newer of the two.
        foreach (var chat in Directory.EnumerateFiles(directory).Where(f => IdOf(Path.GetFileName(f)) is not null).GroupBy(f => IdOf(Path.GetFileName(f))))
        {
            if (chat.Max(File.GetLastWriteTimeUtc) >= cutoff) continue;
            try { if (LoadMeta(chat.Key!)?.Pinned == true) continue; } // pinned: kept until unpinned
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // unreadable: maybe pinned, keep it
            foreach (var file in chat)
            {
                try { File.Delete(file); deleted++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // in use: the next start tries again
            }
        }
        return deleted;
    }
}
