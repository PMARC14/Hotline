using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Microsoft.Data.Sqlite;

namespace Hotline.Core.Tests.Backends;

/// <summary>Reopening a CLI chat whose messages Hotline didn't keep: they come from the CLI's own history.</summary>
public sealed class CliTranscriptsTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "hotline-tests", Guid.NewGuid().ToString("N"));
    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // release the agy test database before deleting it
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    private static string[] Show(IReadOnlyList<HistoryStore.Entry>? entries) =>
        [.. (entries ?? []).Select(e => $"{(e.Role == ChatRole.User ? "U" : "A")}: {e.ToMessage().Text}")];

    // ---- unwrapping what Hotline sent -----------------------------------------------------------

    [Theory]
    [InlineData("hello", "hello")]
    [InlineData("<previous_conversation>\n<turn role=\"user\">\nold\n</turn>\n</previous_conversation>\n\nNew message:\nhello", "hello")]
    [InlineData("Conversation so far (for context):\nUser: old\nAssistant: reply\n\nNew message:\nhello", "hello")]
    [InlineData("Instructions for this conversation:\nBe brief.\n\nhello", "hello")]
    [InlineData("Attached file notes.txt:\n```\nsecret contents\n```\n\nsummarize", "summarize\n[attached: notes.txt]")]
    [InlineData("Attached images (in the workspace; use view_file to look at them):\n- C:\\x\\shot.png\n\nwhat is this", "what is this\n[attached: shot.png]")]
    [InlineData("Please look at the attached file(s).", "")]
    [InlineData("Please look at the attachment(s).", "")]
    public void Hotlines_own_wrapping_is_removed(string sent, string shown) => Assert.Equal(shown, CliTranscripts.Unwrap(sent));

    [Fact]
    public void Multi_paragraph_instructions_never_show_in_the_first_message()
    {
        // agy's inherit mode puts the system prompt (with saved memory: several paragraphs) in the first message.
        var sent = Hotline.Core.Backends.Agy.AgyProtocol.ComposePrompt("what's my name?", [], [], [],
            "Be brief.\n\n## Notes the user saved about themselves\n- name: Pat");
        Assert.Equal("what's my name?", CliTranscripts.Unwrap(sent));
    }

    [Fact]
    public void Replayed_earlier_turns_are_read_back_in_both_wordings()
    {
        var claude = "<previous_conversation>\n<turn role=\"user\">\nfirst\n[attached: a.txt]\n</turn>\n<turn role=\"assistant\">\nline 1\n</turn> not the end\n</turn>\n</previous_conversation>\n\nNew message:\nnext";
        Assert.Equal([(ChatRole.User, "first\n[attached: a.txt]"), (ChatRole.Assistant, "line 1\n</turn> not the end")], CliTranscripts.Replayed(claude));
        var agy = "Instructions for this conversation:\nbe brief\n\nConversation so far (for context):\r\nUser: hi\r\nAssistant: two\r\nlines\r\n\r\nNew message:\r\nnext";
        Assert.Equal([(ChatRole.User, "hi"), (ChatRole.Assistant, "two\nlines")], CliTranscripts.Replayed(agy));
        Assert.Empty(CliTranscripts.Replayed("just a message"));
    }

    // ---- Claude Code ------------------------------------------------------------------------------

    [Fact]
    public void Claude_code_session_reads_the_conversation()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".claude", "projects", "C--some-folder")).FullName;
        File.WriteAllLines(Path.Combine(dir, "s1.jsonl"),
        [
            """{"type":"summary","summary":"x"}""",
            """{"type":"user","isMeta":true,"message":{"role":"user","content":"<command-name>/x</command-name>"}}""",
            """{"type":"user","timestamp":"2026-10-15T10:00:00Z","message":{"role":"user","content":"<previous_conversation>\n<turn role=\"user\">\nold\n</turn>\n</previous_conversation>\n\nNew message:\nhello"}}""",
            """{"type":"assistant","timestamp":"2026-10-15T10:00:05Z","message":{"role":"assistant","content":[{"type":"thinking","thinking":"hmm"}]}}""",
            """{"type":"assistant","timestamp":"2026-10-15T10:00:06Z","message":{"role":"assistant","content":[{"type":"text","text":"Hi"}]}}""",
            """{"type":"assistant","timestamp":"2026-10-15T10:00:07Z","message":{"role":"assistant","content":[{"type":"text","text":"there"}]}}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","content":"ok"}]}}""",
            """{"type":"assistant","isSidechain":true,"message":{"role":"assistant","content":[{"type":"text","text":"subagent"}]}}""",
            """{"type":"user","timestamp":"2026-10-15T10:01:00Z","message":{"role":"user","content":[{"type":"text","text":"and more"},{"type":"image","source":{}}]}}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"Sure."}]}}""",
            """not json""",
            // an attachment-only message keeps its place
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"Please look at the attachment(s)."},{"type":"image","source":{}}]}}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"a cat"}]}}""",
            """{"type":"user","message":null}""",
        ]);
        var entries = CliTranscripts.Read(BackendType.ClaudeCode, "s1", _home, "claude");
        // The replayed earlier turn shows too (a session Hotline started after a rewind or a connection switch).
        Assert.Equal(["U: old", "U: hello", "A: Hi\n\nthere", "U: and more\n[attached: image]", "A: Sure.", "U: [attached: image]", "A: a cat"], Show(entries));
        Assert.Equal(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero), entries![0].At);
        // Files are known by name, so Regenerate can say they weren't kept.
        var more = entries[3].ToMessage();
        Assert.Equal("and more", more.Typed);
        Assert.Equal(["image"], more.MissingAttachments);
        Assert.All(entries, e => Assert.Equal("claude", e.BackendId));
    }

    [Fact]
    public void Claude_code_pdf_blocks_reopen_as_named_documents()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".claude", "projects", "C--pdf")).FullName;
        File.WriteAllLines(Path.Combine(dir, "s2.jsonl"),
        [
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"summarize"},{"type":"document","title":"plan.pdf","source":{"type":"base64","media_type":"application/pdf","data":"JVBERg=="}}]}}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"again"},{"type":"document","source":{}}]}}""",
        ]);
        var entries = CliTranscripts.Read(BackendType.ClaudeCode, "s2", _home, "claude")!;
        Assert.Equal(["U: summarize\n[attached: plan.pdf]", "U: again\n[attached: document.pdf]"], Show(entries));
        Assert.Equal(AttachmentKind.Document, Assert.Single(entries[0].Attachments).Kind);
        Assert.DoesNotContain("JVBERg", string.Join("", Show(entries)));
    }

    // ---- read limits ------------------------------------------------------------------------------

    [Fact]
    public void A_cli_transcript_past_the_display_budget_is_not_returned_as_complete()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".claude", "projects", "project")).FullName;
        File.WriteAllLines(Path.Combine(dir, "oversized.jsonl"), Enumerable.Range(0, 513)
            .Select(_ => """{"type":"user","message":{"content":"hello"}}"""));

        Assert.Null(CliTranscripts.Read(BackendType.ClaudeCode, "oversized", _home, "claude"));
    }

    [Fact]
    public void A_cli_file_past_the_read_budget_is_ignored_even_with_a_valid_first_line()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".claude", "projects", "project")).FullName;
        var path = Path.Combine(dir, "large.jsonl");
        File.WriteAllLines(path, ["""{"type":"user","message":{"content":"hello"}}"""]);
        using (var file = File.OpenWrite(path)) file.SetLength(16 * 1024 * 1024 + 1);

        Assert.Null(CliTranscripts.Read(BackendType.ClaudeCode, "large", _home, "claude"));
    }

    [Fact]
    public async Task A_cancelled_cli_read_does_not_return_a_transcript()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CliTranscripts.ReadAsync(
            BackendType.ClaudeCode, "s1", _home, "claude", new CancellationToken(canceled: true)));
    }

    // ---- Codex ------------------------------------------------------------------------------------

    [Fact]
    public void Codex_thread_reads_the_conversation()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".codex", "sessions", "2026", "10", "15")).FullName;
        File.WriteAllLines(Path.Combine(dir, "rollout-2026-10-15T10-00-00-t1.jsonl"),
        [
            """{"timestamp":"2026-10-15T10:00:00Z","type":"session_meta","payload":{"id":"t1"}}""",
            """{"timestamp":"2026-10-15T10:00:00Z","type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"rules"}]}}""",
            """{"timestamp":"2026-10-15T10:00:00Z","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<environment_context>cwd</environment_context>"}]}}""",
            """{"timestamp":"2026-10-15T10:00:01Z","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"hello"}]}}""",
            """{"timestamp":"2026-10-15T10:00:02Z","type":"response_item","payload":{"type":"reasoning","summary":[]}}""",
            """{"timestamp":"2026-10-15T10:00:03Z","type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Hi"}]}}""",
            """{"timestamp":"2026-10-15T10:00:04Z","type":"event_msg","payload":{"type":"agent_message","message":"Hi"}}""",
            // Hotline's wrapped turns are unwrapped; a message that merely starts with a tag is kept, an injected one is not
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<previous_conversation>\n<turn role=\"user\">\nold\n</turn>\n</previous_conversation>\n\nNew message:\nagain"}]}}""",
            """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"<div>html answer</div>"}]}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<user_instructions>rules</user_instructions>"}]}}""",
        ]);
        Assert.Equal(["U: hello", "A: Hi", "U: again", "A: <div>html answer</div>"], Show(CliTranscripts.Read(BackendType.Codex, "t1", _home, "codex")));
    }

    [Fact]
    public void A_codex_chat_with_pdf_pages_reopens_with_the_pdf_not_its_page_images_or_page_text()
    {
        // What Hotline sends Codex for "summarize" with plan.pdf as two page images and their text (OCR always).
        var p1 = new Attachment("i1", "plan p1.png", AttachmentKind.Image, "image/png", [1]);
        var p2 = new Attachment("i2", "plan p2.png", AttachmentKind.Image, "image/png", [2]);
        var pdf = new Attachment("d", "plan.pdf", AttachmentKind.Document, "application/pdf", [0])
        {
            Pages = [p1, OcrPlan.TextAttachment(p1, "one"), p2, OcrPlan.TextAttachment(p2, "two")],
        };
        var notes = new Attachment("n", "notes.txt", AttachmentKind.Text, "text/plain", "x"u8.ToArray());
        var sent = Assert.Single(PdfPagePlan.Outgoing([TestMsg.U("u", "summarize", pdf, notes)], new BackendCapabilities(Images: true, TextFiles: true, Documents: false)));
        var prompt = Hotline.Core.Backends.Codex.CodexProtocol.ComposeText(sent.Text,
            [.. sent.Attachments.Where(a => a.Kind == AttachmentKind.Text).Select(a => (a.Name, a.AsText()))], []);
        string Content(string type, string text) => System.Text.Json.JsonSerializer.Serialize(new { type, text });
        var images = string.Join(",", Enumerable.Repeat("""{"type":"input_image","image_url":"data:image/png;base64,AA=="}""", 2));

        var dir = Directory.CreateDirectory(Path.Combine(_home, ".codex", "sessions", "2026", "12", "13")).FullName;
        File.WriteAllLines(Path.Combine(dir, "rollout-2026-12-13T10-00-00-t2.jsonl"),
        [
            $$$"""{"type":"response_item","payload":{"type":"message","role":"user","content":[{{{images}}},{{{Content("input_text", prompt)}}}]}}""",
            """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"A plan."}]}}""",
        ]);
        var entries = CliTranscripts.Read(BackendType.Codex, "t2", _home, "codex")!;
        Assert.Equal(["U: summarize\n[attached: plan.pdf]\n[attached: notes.txt]", "A: A plan."], Show(entries));
        Assert.Equal([("plan.pdf", AttachmentKind.Document), ("notes.txt", AttachmentKind.Text)], entries[0].Attachments.Select(a => (a.Name, a.Kind)));
    }

    // ---- agy --------------------------------------------------------------------------------------

    private static byte[] Varint(ulong v)
    {
        var bytes = new List<byte>();
        do { var b = (byte)(v & 0x7F); v >>= 7; bytes.Add(v != 0 ? (byte)(b | 0x80) : b); } while (v != 0);
        return [.. bytes];
    }
    private static byte[] Field(int number, byte[] value) => [.. Varint((ulong)(number << 3 | 2)), .. Varint((ulong)value.Length), .. value];
    private static byte[] Text(int number, string s) => Field(number, System.Text.Encoding.UTF8.GetBytes(s));

    private string AgyDb(string id, params (int Type, byte[] Payload)[] steps)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".gemini", "antigravity-cli", "conversations")).FullName;
        var path = Path.Combine(dir, id + ".db");
        using var db = new SqliteConnection($"Data Source={path}");
        db.Open();
        using (var create = db.CreateCommand())
        {
            create.CommandText = "CREATE TABLE steps (idx integer, step_type integer, status integer, step_payload blob, PRIMARY KEY (idx))";
            create.ExecuteNonQuery();
        }
        for (var i = 0; i < steps.Length; i++)
        {
            using var insert = db.CreateCommand();
            insert.CommandText = "INSERT INTO steps VALUES ($i, $t, 3, $p)";
            insert.Parameters.AddWithValue("$i", i);
            insert.Parameters.AddWithValue("$t", steps[i].Type);
            insert.Parameters.AddWithValue("$p", steps[i].Payload);
            insert.ExecuteNonQuery();
        }
        return path;
    }

    [Fact]
    public void Agy_conversation_reads_the_user_and_answer_steps()
    {
        var other = Text(5, "metadata-id-1234567890");
        AgyDb("c1",
            (14, [.. other, .. Field(19, [.. Text(2, "give me a test"), .. Text(3, "x")])]),
            (15, [.. other, .. Field(20, [.. Text(1, "Here is a test."), .. Text(8, "Here is a test.")])]),
            (101, Field(114, Text(1, "[Message] system notice"))),
            (14, Field(19, Text(2, "Conversation so far (for context):\nUser: a\n\nNew message:\nthanks"))),
            (15, Field(20, Text(1, "You're welcome!"))));
        Assert.Equal(["U: give me a test", "A: Here is a test.", "U: thanks", "A: You're welcome!"],
            Show(CliTranscripts.Read(BackendType.Antigravity, "c1", _home, "agy")));
    }

    [Fact]
    public void A_malformed_agy_step_is_skipped_not_a_crash()
    {
        byte[] huge = [.. Varint(19 << 3 | 2), 0xFF, 0xFF, 0xFF, 0xFF, 0x07]; // length ~2^31: past the end
        byte[] truncated = [.. Varint(5 << 3 | 1), 1, 2]; // a fixed64 with 2 of its 8 bytes
        AgyDb("bad", (14, huge), (14, truncated), (15, Field(20, Text(1, "still here"))));
        Assert.Equal(["A: still here"], Show(CliTranscripts.Read(BackendType.Antigravity, "bad", _home, "agy")));
    }

    [Fact]
    public void A_missing_or_unreadable_store_gives_nothing()
    {
        Assert.Null(CliTranscripts.Read(BackendType.ClaudeCode, "nope", _home, "claude"));
        Assert.Null(CliTranscripts.Read(BackendType.Codex, "nope", _home, "codex"));
        Assert.Null(CliTranscripts.Read(BackendType.Antigravity, "nope", _home, "agy"));
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".gemini", "antigravity-cli", "conversations")).FullName;
        File.WriteAllText(Path.Combine(dir, "broken.db"), "not a database");
        Assert.Null(CliTranscripts.Read(BackendType.Antigravity, "broken", _home, "agy"));
        Assert.Null(CliTranscripts.Read(BackendType.Anthropic, "x", _home, "claude-api")); // API chats have no CLI store
    }

    [Theory]
    [InlineData("..\\..\\escape")]
    [InlineData("a/b")]
    [InlineData("")]
    public void Session_ids_that_are_not_plain_names_are_refused(string id)
        => Assert.Null(CliTranscripts.Read(BackendType.ClaudeCode, id, _home, "claude"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void File_contents_cannot_supply_the_new_message_marker(bool replay)
    {
        var prior = replay ? new[] { new ChatMessage("old", ChatRole.User, "Earlier question", [], DateTimeOffset.UnixEpoch) } : [];
        (string, string)[] files = [("notes.txt", "heading\r\n\r\nNew message:\r\nprivate file contents")];
        var claude = ClaudeCodeProtocol.ComposeText("summarize", files, prior);
        var agy = AgyProtocol.ComposePrompt("summarize", [], files, prior, replay ? "Be brief.\n\nUse examples." : null);

        Assert.Equal("summarize\n[attached: notes.txt]", CliTranscripts.Unwrap(claude));
        Assert.Equal("summarize\n[attached: notes.txt]", CliTranscripts.Unwrap(agy));
        Assert.Equal(prior.Select(m => (m.Role, m.Text)), CliTranscripts.Replayed(agy));
    }
}
