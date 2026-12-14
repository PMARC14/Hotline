using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests.Chat;

public sealed class HistoryStoreTests : TempDirTest
{
    private readonly ManualTimeProvider _clock = new();

    [Theory]
    [InlineData("{\"id\":\"broken é")]
    [InlineData("")]
    [InlineData("\r\n")]
    public void Append_after_unterminated_tail_preserves_new_message(string tail)
    {
        var store = new HistoryStore(_dir, _clock);
        store.Append("c1", new ChatMessage("m1", ChatRole.User, "first", [], _clock.GetUtcNow()));
        var original = File.ReadAllText(store.PathFor("c1")).TrimEnd('\n') + (tail.StartsWith('{') ? "\n" : "") + tail;
        File.WriteAllText(store.PathFor("c1"), original);
        store.Append("c1", new ChatMessage("m2", ChatRole.User, "new", [], _clock.GetUtcNow()));
        Assert.StartsWith(original, File.ReadAllText(store.PathFor("c1")));
        Assert.Equal("new", store.Load("c1")[^1].Text);
        Assert.Equal(2, store.Load("c1").Count);
    }

    [Fact]
    public void Round_trips_messages_with_attachment_metadata_but_no_bytes()
    {
        var store = new HistoryStore(_dir, _clock);
        var att = new Attachment("a1", "shot.png", AttachmentKind.Image, "image/png", new byte[5000]);
        store.Append("c1", new ChatMessage("m1", ChatRole.User, "look", [att], _clock.GetUtcNow()));
        store.Append("c1", new ChatMessage("m2", ChatRole.Assistant, "nice", [], _clock.GetUtcNow(), "agy"));

        var entries = store.Load("c1");

        Assert.Equal(["look", "nice"], entries.Select(e => e.Text));
        Assert.Equal("shot.png", entries[0].Attachments.Single().Name);
        Assert.Equal("agy", entries[1].BackendId);
        Assert.True(new FileInfo(store.PathFor("c1")).Length < 2000);
    }

    [Fact]
    public void A_damaged_line_skips_only_that_line()
    {
        // A crash mid-append leaves a cut-off last line; a hand edit can leave "null" or blanks.
        var store = new HistoryStore(_dir, _clock);
        store.Append("c1", new ChatMessage("m1", ChatRole.User, "kept", [], _clock.GetUtcNow()));
        File.AppendAllText(store.PathFor("c1"), "null\n   \n{\"id\":\"m2\",\"role\":\"ass");
        Assert.Equal(["kept"], store.Load("c1").Select(e => e.Text));
    }

    [Fact]
    public void Missing_conversation_loads_empty()
        => Assert.Empty(new HistoryStore(_dir, _clock).Load("nope"));

    [Fact]
    public void Prune_deletes_files_older_than_retention()
    {
        var store = new HistoryStore(_dir, _clock);
        store.Append("old", new ChatMessage("m", ChatRole.User, "x", [], _clock.GetUtcNow()));
        store.Append("new", new ChatMessage("m", ChatRole.User, "y", [], _clock.GetUtcNow()));
        File.SetLastWriteTimeUtc(store.PathFor("old"), _clock.GetUtcNow().UtcDateTime.AddDays(-40));

        Assert.Equal(1, store.Prune(retentionDays: 30));
        Assert.False(File.Exists(store.PathFor("old")));
        Assert.True(File.Exists(store.PathFor("new")));
    }

    [Theory]
    [InlineData(@"..\escape")]
    [InlineData(@"C:\escape")]
    [InlineData("a/b")]
    [InlineData("")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 65 characters: too long
    public void An_unsafe_id_never_touches_the_disk_and_never_throws(string id)
    {
        var store = new HistoryStore(_dir, _clock);
        store.Append(id, new ChatMessage("m", ChatRole.User, "x", [], _clock.GetUtcNow()));
        store.SaveMeta(id, new HistoryStore.Meta("t", _clock.GetUtcNow(), null, null, null, 1));

        Assert.Empty(store.Load(id));
        Assert.Null(store.LoadMeta(id));
        Assert.Throws<ArgumentException>(() => store.PathFor(id));
        Assert.False(Directory.Exists(_dir)); // nothing was created
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_dir)!, "escape.jsonl")));
    }

    [Fact]
    public void Files_with_odd_names_are_not_listed_as_chats()
    {
        var store = new HistoryStore(_dir, _clock);
        store.Append("ok", new ChatMessage("m", ChatRole.User, "x", [], _clock.GetUtcNow()));
        File.WriteAllText(Path.Combine(_dir, "has space.jsonl"), "{\"id\":\"m\",\"role\":\"user\",\"text\":\"y\",\"at\":\"2026-01-01T00:00:00Z\"}\n");
        Assert.Equal(["ok"], store.Recent(10).Select(s => s.Id));
    }

    [Fact]
    public async Task Saving_and_rewinding_work_while_a_background_read_has_the_chat_open()
    {
        var store = new HistoryStore(Path.Combine(_dir, "h"), new ManualTimeProvider());
        var t = DateTimeOffset.UnixEpoch;
        store.Append("c1", new ChatMessage("m1", ChatRole.User, "one", [], t));
        store.Append("c1", new ChatMessage("m2", ChatRole.Assistant, "answer", [], t));
        var reader = HistoryStore.OpenRead(store.PathFor("c1")); // what Load, Recent and Search hold while they read
        store.Append("c1", new ChatMessage("m3", ChatRole.User, "two", [], t));
        // The read finishes a moment later, on its own thread (a busy thread pool must not decide the test).
        var done = new Thread(() => { Thread.Sleep(100); reader.Dispose(); });
        done.Start();
        Assert.True(await store.TruncateFromAsync("c1", "m2"));
        done.Join();
        Assert.Equal(["one"], store.Load("c1").Select(e => e.Text));
    }

    [Fact]
    public void Prune_skips_a_transcript_that_is_in_use()
    {
        var store = new HistoryStore(_dir, _clock);
        store.Append("busy", new ChatMessage("m", ChatRole.User, "x", [], _clock.GetUtcNow()));
        store.Append("old", new ChatMessage("m", ChatRole.User, "y", [], _clock.GetUtcNow()));
        foreach (var id in new[] { "busy", "old" }) File.SetLastWriteTimeUtc(store.PathFor(id), _clock.GetUtcNow().UtcDateTime.AddDays(-40));
        using (new FileStream(store.PathFor("busy"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(1, store.Prune(retentionDays: 30));
        Assert.True(File.Exists(store.PathFor("busy")));
        Assert.False(File.Exists(store.PathFor("old")));
    }

    private HistoryStore Store() => new(_dir, new ManualTimeProvider());

    private void Write(string name, params string[] lines)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, name), string.Join("\n", lines) + "\n");
    }

    private const string NoAttachments = """{"id":"m1","role":"user","text":"hello there","at":"2026-10-31T10:00:00+00:00"}""";

    [Fact]
    public void A_record_without_attachments_loads_with_an_empty_list()
    {
        Write("c1.jsonl", NoAttachments);
        var entry = Assert.Single(Store().Load("c1"));
        Assert.NotNull(entry.Attachments);
        Assert.Empty(entry.Attachments);
    }

    [Fact]
    public void Records_with_a_missing_text_an_unknown_role_or_a_null_attachment_entry_are_normalised_or_skipped_individually()
    {
        Write("c1.jsonl",
            NoAttachments,
            """{"id":"m2","role":"user","at":"2026-10-31T10:00:00+00:00"}""",                                 // no text: skipped
            """{"id":"m3","role":"wizard","text":"x","at":"2026-10-31T10:00:00+00:00"}""",                    // unknown role: skipped
            """{"id":"m4","role":"assistant","text":"fine","attachments":[null,{"name":"a.png"}],"at":"2026-10-31T10:00:00+00:00"}""", // junk attachments dropped
            """[1,2,3]""",
            "\"just a string\"");
        var entries = Store().Load("c1");
        Assert.Equal(["m1", "m4"], entries.Select(e => e.Id));
        Assert.Empty(entries[1].Attachments);
    }

    [Fact]
    public void Listing_survives_a_damaged_record_and_still_shows_the_others()
    {
        Write("good.jsonl", NoAttachments);
        Write("damaged.jsonl", """{"id":"m1","role":"user","text":"from a damaged chat"}""");
        Write("metaless.meta.json", """{"lastAt":"2026-10-31T10:00:00+00:00","messageCount":3}"""); // a record with no title
        Write("broken.meta.json", """{"title": 5}""");
        var recent = Store().Recent(10);
        Assert.Contains(recent, r => r.Id == "good" && r.Title == "hello there");
        Assert.Contains(recent, r => r.Id == "damaged");
        Assert.Contains(recent, r => r.Id == "metaless" && r.Title.Length > 0); // the "(attachments)" fallback, not a crash
        Assert.DoesNotContain(recent, r => r.Id == "broken");
    }

    [Fact]
    public void A_record_without_a_title_loads_with_an_empty_one()
    {
        Write("m.meta.json", """{"lastAt":"2026-10-31T10:00:00+00:00","messageCount":3}""");
        Assert.Equal("", Store().LoadMeta("m")!.Title);
        Write("bad.meta.json", "{ not json");
        Assert.Null(Store().LoadMeta("bad"));
    }

    [Fact]
    public async Task Resume_after_the_current_chat_was_cleared_works_with_damaged_records()
    {
        Write("old.jsonl", NoAttachments);
        Write("old.meta.json", """{"lastAt":"2026-10-31T10:00:00+00:00","messageCount":1}""");
        var c = new ChatController(id => id == "fake" ? new FakeBackend(new ChatDelta("ok")) : null, Store(), new ManualTimeProvider(),
            new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        var events = new List<ChatEvent>();
        c.Event += events.Add;
        Assert.True(await c.ResumeAsync("old"));
        Assert.Equal("hello there", Assert.Single(c.Messages).Text);
        Assert.Equal("hello there", Assert.Single(events.OfType<ConversationResumed>()).Title); // a record without a title: the first message
    }
}
