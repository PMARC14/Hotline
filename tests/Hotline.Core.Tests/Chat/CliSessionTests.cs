using System.Runtime.CompilerServices;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests.Chat;

/// <summary>Chats kept in a CLI's own history: the controller records the session, resumes it and drops it on New chat.</summary>
public sealed class CliSessionTests : TempDirTest
{
    private readonly List<ChatEvent> _events = [];

    /// <summary>Answers "ok" and reports a session: the one it was asked to resume, else a new one.</summary>
    private sealed class FakeCli(string id = "cli") : IChatBackend, ICliSessionBackend
    {
        private int _next;
        public string Id => id;
        public string DisplayName => "Fake CLI";
        public BackendCapabilities Capabilities { get; } = new(Images: true, TextFiles: true);
        public CliSession? Resume { get; set; }
        public List<CliSession?> ResumeSeen { get; } = [];
        public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

        public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [EnumeratorCancellation] CancellationToken ct)
        {
            ResumeSeen.Add(Resume);
            Calls.Add(conversation.ToList());
            await Task.Yield();
            yield return new ChatDelta("", Session: Resume ?? new CliSession($"session-{++_next:D4}", @"C:\work\Hotline"));
            yield return new ChatDelta("ok");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private HistoryStore History() => new(Path.Combine(_dir, "history"), new ManualTimeProvider());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Connection_id_case_changes_keep_the_cli_session(bool keepTranscript)
    {
        var history = History();
        var original = New(new FakeCli("Claude"), history, keepTranscript);
        await original.SendAsync("remember this", []);
        var cli = new FakeCli("claude");
        var reopened = new ChatController(_ => cli, history, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log")), _ => keepTranscript);
        Assert.True(await reopened.ResumeAsync(original.ConversationId));
        var destination = reopened.DestinationVersion;
        reopened.BackendId = "CLAUDE";
        Assert.Equal(destination, reopened.DestinationVersion);
        await reopened.SendAsync("continue", []);
        Assert.Equal("session-0001", Assert.Single(cli.ResumeSeen)?.Id);
        Assert.Equal(4, history.LoadMeta(original.ConversationId)!.MessageCount);
    }

    private ChatController New(IChatBackend backend, HistoryStore? history, bool keepTranscript = true)
    {
        var c = new ChatController(id => id == backend.Id ? backend : null, history, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log")),
            _ => keepTranscript) { BackendId = backend.Id };
        c.Event += _events.Add;
        return c;
    }

    /// <summary>A controller that can reach two connections, starting on the first.</summary>
    private ChatController Two(IChatBackend first, string firstId, IChatBackend second, string secondId, HistoryStore history, Func<string, bool>? keepTranscript = null)
        => new(id => id == firstId ? first : id == secondId ? second : null, history, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log")),
            keepTranscript) { BackendId = firstId };

    [Fact]
    public async Task Api_detour_then_reopen_does_not_restore_old_cli_session()
    {
        var history = History();
        var cli = new FakeCli();
        var api = new FakeBackend(new ChatDelta("api answer"));
        var c = Two(cli, "cli", api, "fake", history);
        await c.SendAsync("first", []);
        c.BackendId = "fake";
        await c.SendAsync("second", []);
        var meta = history.LoadMeta(c.ConversationId)!;
        Assert.Null(meta.SessionId);
        Assert.Null(meta.WorkingDirectory);
        Assert.Equal("first", meta.Title);
        Assert.Equal(4, meta.MessageCount);
        var reopened = Two(cli, "cli", api, "fake", history);
        Assert.True(await reopened.ResumeAsync(c.ConversationId));
        reopened.BackendId = "cli";
        await reopened.SendAsync("third", []);
        Assert.Null(cli.ResumeSeen.Last());
        Assert.Equal(["first", "ok", "second", "api answer", "third"], cli.Calls.Last().Select(m => m.Text));
    }

    [Fact]
    public async Task The_reported_session_is_resumed_on_the_next_turn_and_recorded()
    {
        var cli = new FakeCli();
        var history = History();
        var c = New(cli, history);
        await c.SendAsync("plan my trip", []);
        await c.SendAsync("and the hotel?", []);

        Assert.Null(cli.ResumeSeen[0]);
        Assert.Equal("session-0001", cli.ResumeSeen[1]?.Id);
        Assert.DoesNotContain(_events, e => e is AssistantDelta { Text: "" }); // the session note isn't answer text
        var meta = history.LoadMeta(c.ConversationId)!;
        Assert.Equal(("plan my trip", "cli", "session-0001", @"C:\work\Hotline", 4), (meta.Title, meta.BackendId, meta.SessionId, meta.WorkingDirectory, meta.MessageCount));
    }

    [Fact]
    public async Task New_chat_starts_a_new_cli_conversation()
    {
        var cli = new FakeCli();
        var c = New(cli, History());
        await c.SendAsync("one", []);
        c.NewChat();
        await c.SendAsync("two", []);
        Assert.Null(cli.ResumeSeen[1]);
        Assert.Null(c.CurrentSession is { } s && s.Session.Id == "session-0001" ? s : null);
    }

    [Fact]
    public async Task Without_keep_in_hotline_only_the_record_is_kept_and_recent_lists_it()
    {
        var history = History();
        var c = New(new FakeCli(), history, keepTranscript: false);
        await c.SendAsync("what's the weather on Mars", []);

        Assert.Empty(history.Load(c.ConversationId));
        var recent = Assert.Single(history.Recent(10));
        Assert.Equal(("what's the weather on Mars", false, "cli", 2), (recent.Title, recent.HasTranscript, recent.BackendId, recent.MessageCount));
    }

    [Fact]
    public async Task Switching_from_a_record_only_cli_to_a_kept_connection_keeps_the_earlier_turns_too()
    {
        // Turn 1 on a CLI (Hotline keeps only the record), turn 2 on an API connection (kept): the saved transcript
        // must hold both turns, or reopening the chat shows only turn 2.
        var history = History();
        var api = new FakeBackend(new ChatDelta("api answer"));
        var c = Two(new FakeCli(), "cli", api, "fake", history, id => id != "cli");
        await c.SendAsync("first question", []);
        c.BackendId = "fake";
        await c.SendAsync("second question", []);
        Assert.Equal(["first question", "ok", "second question", "api answer"], history.Load(c.ConversationId).Select(e => e.Text));
    }

    [Fact]
    public async Task A_record_only_chat_resumes_its_cli_conversation_with_an_empty_panel()
    {
        var history = History();
        var first = New(new FakeCli(), history, keepTranscript: false);
        await first.SendAsync("remember pelican", []);
        var id = first.ConversationId;

        var cli = new FakeCli();
        _events.Clear();
        var c = New(cli, history, keepTranscript: false);
        Assert.True(await c.ResumeAsync(id));
        Assert.Empty(c.Messages);
        var resumed = Assert.Single(_events.OfType<ConversationResumed>());
        Assert.Equal(("remember pelican", "cli", false), (resumed.Title, resumed.BackendId, resumed.HasTranscript));

        await c.SendAsync("what word?", []);
        Assert.Equal(new CliSession("session-0001", @"C:\work\Hotline"), cli.ResumeSeen.Single());
        Assert.Equal(4, history.LoadMeta(id)!.MessageCount);
    }

    [Fact]
    public async Task Resuming_switches_to_the_connection_that_holds_the_conversation()
    {
        var history = History();
        var c = Two(new FakeCli("claude"), "claude", new FakeCli("api"), "api", history);
        await c.SendAsync("hi", []);
        var id = c.ConversationId;
        c.NewChat();
        c.BackendId = "api";
        Assert.True(await c.ResumeAsync(id));
        Assert.Equal("claude", c.BackendId);
    }

    [Fact]
    public async Task Another_connection_never_gets_this_chats_session()
    {
        var other = new FakeCli("agy");
        var c = Two(new FakeCli("claude"), "claude", other, "agy", History());
        await c.SendAsync("hi", []);
        c.BackendId = "agy";
        await c.SendAsync("and you?", []);
        Assert.Null(other.ResumeSeen.Single());
    }

    [Fact]
    public async Task Reopening_an_api_chat_in_a_cli_replays_once_without_the_previous_session()
    {
        var history = History();
        var api = new FakeBackend(new ChatDelta("api answer"));
        var saved = New(api, history);
        await saved.SendAsync("api question", []);
        var cli = new FakeCli();
        var chat = Two(cli, "cli", api, "fake", history);
        await chat.SendAsync("unrelated CLI question", []);
        var oldSession = chat.CurrentSession;

        Assert.True(await chat.ResumeAsync(saved.ConversationId));
        Assert.Null(chat.CurrentSession);
        Assert.Equal("cli", chat.BackendId);
        await chat.SendAsync("continue", []);
        await chat.SendAsync("again", []);

        Assert.Null(cli.ResumeSeen[1]);
        Assert.NotEqual(oldSession, chat.CurrentSession);
        Assert.Equal(chat.CurrentSession!.Value.Session, cli.ResumeSeen[2]);
        Assert.Equal(["api question", "api answer", "continue"], cli.Calls[1].Select(m => m.Text));
        Assert.Equal(["api question", "api answer", "continue", "ok", "again"], cli.Calls[2].Select(m => m.Text));
        Assert.Equal(["api question", "api answer", "continue", "ok", "again", "ok"], history.Load(saved.ConversationId).Select(m => m.Text));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Returning_from_an_api_replays_the_whole_chat_unless_only_a_record_was_reopened(bool partial)
    {
        var history = History();
        var cli = new FakeCli();
        var api = new FakeBackend(new ChatDelta("api answer"));
        var c = Two(cli, "cli", api, "fake", history, id => id != "cli");
        await c.SendAsync("first question", []);
        if (partial)
        {
            var id = c.ConversationId;
            c.NewChat();
            Assert.True(await c.ResumeAsync(id));
        }
        var original = c.CurrentSession;
        c.BackendId = "fake";
        await c.SendAsync("second question", []);
        await c.SendAsync("third question", []);
        if (partial) Assert.Equal(original, c.CurrentSession);
        else Assert.Null(c.CurrentSession); // Continue in must not offer the stale session on the return trip either.
        c.BackendId = "cli";
        await c.SendAsync("fourth question", []);

        if (partial) Assert.Equal(original!.Value.Session, cli.ResumeSeen.Last());
        else
        {
            Assert.Null(cli.ResumeSeen.Last());
            Assert.Equal(["first question", "ok", "second question", "api answer", "third question", "api answer", "fourth question"],
                cli.Calls.Last().Select(m => m.Text));
            Assert.Equal("session-0002", history.LoadMeta(c.ConversationId)!.SessionId);
        }
    }

    [Theory]
    [InlineData(true)]  // shows its messages from the CLI's own history; Continue in can hand them on
    [InlineData(false)] // without the CLI's history it opens empty, as before
    public async Task A_record_only_chat_opens_with_the_clis_own_history_when_there_is_one(bool cliHasHistory)
    {
        var history = History();
        history.SaveMeta("abc", new HistoryStore.Meta("t", DateTimeOffset.UnixEpoch, "cli", "c58f0231-d4eb-4a1b-809c-d805b1a44fdf", @"C:\w", 2));
        var c = New(new FakeCli(), history);
        (string Backend, string Session)? asked = null;
        c.CliTranscript = (backend, session, _) =>
        {
            asked = (backend, session);
            IReadOnlyList<HistoryStore.Entry>? entries = cliHasHistory
                ? [new("cli-0", ChatRole.User, "hello", DateTimeOffset.UnixEpoch, "cli", []), new("cli-1", ChatRole.Assistant, "hi", DateTimeOffset.UnixEpoch, "cli", [])]
                : null;
            return Task.FromResult(entries);
        };
        Assert.True(await c.ResumeAsync("abc"));
        Assert.Equal(("cli", "c58f0231-d4eb-4a1b-809c-d805b1a44fdf"), asked);
        Assert.Equal(cliHasHistory ? ["hello", "hi"] : [], c.Messages.Select(m => m.Text));
        Assert.Equal(cliHasHistory, c.HasWholeTranscript);
    }

    [Fact]
    public async Task A_record_with_a_bad_session_id_is_not_resumable()
    {
        var history = History();
        history.SaveMeta("abc", new HistoryStore.Meta("t", DateTimeOffset.UnixEpoch, "cli", "x; rm -rf /", @"C:\w", 2));
        Assert.Null(history.LoadMeta("abc")!.SessionId);
        Assert.False(await New(new FakeCli(), history).ResumeAsync("abc"));
    }

    [Fact]
    public async Task A_chat_reopened_from_a_record_is_partial_until_a_new_chat()
    {
        var history = History();
        var first = New(new FakeCli(), history, keepTranscript: false);
        await first.SendAsync("remember pelican", []);
        var c = New(new FakeCli(), history, keepTranscript: false);
        Assert.True(c.HasWholeTranscript);
        await c.ResumeAsync(first.ConversationId);
        Assert.False(c.HasWholeTranscript);
        c.NewChat();
        Assert.True(c.HasWholeTranscript);
    }

    [Fact]
    public void A_chats_transcript_and_record_expire_together()
    {
        var clock = new ManualTimeProvider();
        var dir = Path.Combine(_dir, "history");
        var history = new HistoryStore(dir, clock);
        history.Append("old", new ChatMessage("1", ChatRole.User, "hi", [], DateTimeOffset.UnixEpoch));
        history.SaveMeta("old", new HistoryStore.Meta("hi", DateTimeOffset.UnixEpoch, "cli", "session-0001", @"C:\w", 1));
        File.SetLastWriteTimeUtc(history.PathFor("old"), clock.GetUtcNow().UtcDateTime.AddDays(-40));
        Assert.Equal(0, history.Prune(30)); // the record is recent: keep both
        File.SetLastWriteTimeUtc(Path.Combine(dir, "old.meta.json"), clock.GetUtcNow().UtcDateTime.AddDays(-40));
        Assert.Equal(2, history.Prune(30));
        Assert.Empty(Directory.EnumerateFiles(dir));
    }

    [Theory]
    [InlineData("6a8b2362-20cc-4208-bd05-cf9b25fe01c9", true)]
    [InlineData("thread_0123456789", true)]
    [InlineData("short", false)]
    [InlineData("--dangerously-skip", false)]
    [InlineData("a b c d e f g h", false)]
    [InlineData(null, false)]
    public void Session_ids_are_plain(string? id, bool valid) => Assert.Equal(valid, CliSession.IsValidId(id));
}
