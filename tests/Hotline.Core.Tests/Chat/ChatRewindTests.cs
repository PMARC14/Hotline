using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests.Chat;

/// <summary>Edit and resend, regenerate: a chat goes back to before one of its messages and sends again from there.</summary>
public sealed class ChatRewindTests : TempDirTest
{
    private readonly List<ChatEvent> _events = [];

    private (ChatController Chat, HistoryStore History) New(IChatBackend backend, bool keepTranscript = true)
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var c = new ChatController(id => id == backend.Id ? backend : null, history, new ManualTimeProvider(),
            new FileLog(Path.Combine(_dir, "h.log")), _ => keepTranscript) { BackendId = backend.Id };
        c.Event += _events.Add;
        return (c, history);
    }

    [Fact]
    public async Task Editing_a_message_drops_it_and_everything_after_then_sends_the_new_text()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        var (c, history) = New(backend);
        await c.SendAsync("one", []);
        await c.SendAsync("two", []);
        var second = c.Messages[2];

        Assert.True(await c.RewindAndSendAsync(second.Id, "two, edited", []));

        Assert.Equal(["one", "answer", "two, edited", "answer"], c.Messages.Select(m => m.Text));
        Assert.Equal(["one", "answer", "two, edited"], backend.Calls[^1].Select(m => m.Text));
        Assert.Contains(_events, e => e is ConversationRewound r && r.FromMessageId == second.Id);
        Assert.Equal(["one", "answer", "two, edited", "answer"], history.Load(c.ConversationId).Select(e => e.Text));
        Assert.Equal(4, history.LoadMeta(c.ConversationId)!.MessageCount);
    }

    [Fact]
    public async Task A_locked_history_leaves_the_original_turn_in_memory_and_on_disk()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows sharing rules can block replacing an open file.
        var backend = new FakeBackend(new ChatDelta("answer"));
        var (c, history) = New(backend);
        await c.SendAsync("original", []);
        var original = c.Messages.ToArray();
        var destination = c.DestinationVersion;
        var path = history.PathFor(c.ConversationId);
        var contents = File.ReadAllText(path);
        _events.Clear();

        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var rewind = c.RewindAndSendAsync(original[0].Id, "replacement", []);
        var completedOnCaller = rewind.IsCompleted;
        var rewound = await rewind;

        Assert.False(rewound);
        Assert.False(completedOnCaller);
        Assert.Equal(original, c.Messages);
        Assert.Equal(destination, c.DestinationVersion);
        Assert.Equal(contents, File.ReadAllText(path));
        Assert.Single(backend.Calls);
        Assert.Empty(_events);
    }

    [Fact]
    public async Task Regenerate_sends_the_last_question_again_with_its_attachments()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        var (c, _) = New(backend);
        var file = new Attachment("a1", "notes.txt", AttachmentKind.Text, "text/plain", "hi"u8.ToArray());
        await c.SendAsync("question", [file]);

        Assert.True(c.CanRegenerate(null, out _));
        Assert.True(await c.RegenerateAsync());

        Assert.Equal(["question", "answer"], c.Messages.Select(m => m.Text));
        Assert.Same(file, backend.Calls[^1][^1].Attachments.Single());
        Assert.Equal(2, backend.Calls.Count);
    }

    [Fact]
    public async Task A_failed_answer_is_retried_not_regenerated()
    {
        var failing = new FakeBackend { Throw = new BackendException(BackendErrorKind.ServerDown, "down") };
        var (c, _) = New(failing);
        await c.SendAsync("one", []); // fails: removed from Messages, kept for Retry

        Assert.False(c.CanRegenerate(null, out _));
        Assert.False(await c.RegenerateAsync());
    }

    [Fact]
    public async Task A_stopped_answer_can_be_regenerated()
    {
        var gate = new TaskCompletionSource();
        var backend = new FakeBackend(new ChatDelta("part"), new ChatDelta("more")) { Gate = gate };
        var (c, _) = New(backend);
        var turn = c.SendAsync("one", []);
        c.Cancel();
        await turn;
        Assert.True(c.CanRegenerate(null, out _));
    }

    [Fact]
    public async Task A_cli_chat_starts_a_new_cli_conversation_after_a_rewind()
    {
        var backend = new SessionBackend();
        var (c, history) = New(backend);
        await c.SendAsync("one", []);
        Assert.Equal("session-0001", c.CurrentSession!.Value.Session.Id);

        Assert.True(await c.RewindAndSendAsync(c.Messages[0].Id, "one again", []));

        Assert.Null(backend.Resumes[^1]); // not the old conversation: it still holds the dropped turn
        Assert.Equal("session-0002", c.CurrentSession!.Value.Session.Id);
        Assert.Equal("session-0002", history.LoadMeta(c.ConversationId)!.SessionId);
    }

    [Fact]
    public async Task Nothing_rewinds_while_answering_or_in_a_record_only_chat()
    {
        var gate = new TaskCompletionSource();
        var backend = new FakeBackend(new ChatDelta("a"), new ChatDelta("b")) { Gate = gate };
        var (c, history) = New(backend);
        var first = c.SendAsync("one", []);
        Assert.False(c.CanRewind(c.Messages[0].Id, out _));
        Assert.False(await c.RewindAndSendAsync(c.Messages[0].Id, "x", []));
        gate.SetResult();
        await first;

        history.SaveMeta("cli", new HistoryStore.Meta("cli chat", DateTimeOffset.UnixEpoch, "fake", "session-0009", null, 4));
        c.CliTranscript = (_, _, _) => Task.FromResult<IReadOnlyList<HistoryStore.Entry>?>(null);
        Assert.True(await c.ResumeAsync("cli"));
        Assert.False(c.HasWholeTranscript);
        Assert.False(c.CanRegenerate(null, out var reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public async Task A_reopened_message_whose_files_were_not_kept_cannot_be_regenerated_but_can_be_edited()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        var (c, history) = New(backend);
        var image = new Attachment("i1", "shot.png", AttachmentKind.Image, "image/png", [1, 2, 3]);
        await c.SendAsync("what is this", [image]);
        var id = c.ConversationId;
        c.NewChat();
        Assert.True(await c.ResumeAsync(id));

        var question = c.Messages[0];
        Assert.Equal("what is this", question.Typed);
        Assert.Equal(["shot.png"], question.MissingAttachments);
        Assert.False(c.CanRegenerate(null, out var reason));
        Assert.Contains("shot.png", reason);
        Assert.True(c.CanRewind(question.Id, out _));
    }

    [Fact]
    public async Task Regenerating_an_earlier_answer_drops_the_later_turns()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        var (c, _) = New(backend);
        await c.SendAsync("one", []);
        await c.SendAsync("two", []);
        var firstAnswer = c.Messages[1].Id;

        Assert.True(c.CanRegenerate(firstAnswer, out _));
        Assert.False(c.CanRegenerate(c.Messages[0].Id, out _)); // a question is edited, not regenerated
        Assert.True(await c.RegenerateAsync(firstAnswer));

        Assert.Equal(["one", "answer"], c.Messages.Select(m => m.Text));
        Assert.Equal(["one"], backend.Calls[^1].Select(m => m.Text));
    }

    [Fact]
    public async Task Rewinding_an_unknown_or_assistant_message_changes_nothing()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        var (c, _) = New(backend);
        await c.SendAsync("one", []);
        Assert.False(await c.RewindAndSendAsync("nope", "x", []));
        Assert.False(await c.RewindAndSendAsync(c.Messages[1].Id, "x", []));
        Assert.Equal(2, c.Messages.Count);
        Assert.DoesNotContain(_events, e => e is ConversationRewound);
    }

    [Fact]
    public async Task Rewind_keeps_history_lines_that_belong_to_earlier_turns_only()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        var (c, history) = New(backend);
        await c.SendAsync("one", []);
        await c.SendAsync("two", []);
        File.AppendAllText(history.PathFor(c.ConversationId), "not json\n"); // a damaged line after the rewound turn

        Assert.True(await c.RewindAndSendAsync(c.Messages[0].Id, "first", []));

        Assert.Equal(["first", "answer"], history.Load(c.ConversationId).Select(e => e.Text));
    }

    [Fact]
    public async Task A_cli_chat_with_only_a_record_still_names_its_old_conversation_if_the_resend_fails()
    {
        var backend = new SessionBackend();
        var (c, history) = New(backend, keepTranscript: false);
        await c.SendAsync("one", []);
        await c.SendAsync("two", []);
        Assert.False(File.Exists(history.PathFor(c.ConversationId)));
        backend.Fail = true;

        Assert.True(await c.RewindAndSendAsync(c.Messages[2].Id, "two again", []));

        var meta = history.LoadMeta(c.ConversationId)!;
        Assert.Equal("session-0001", meta.SessionId); // reopening finds the old conversation, not nothing
        Assert.Equal(@"C:\work", meta.WorkingDirectory);
        Assert.Equal(2, meta.MessageCount);

        backend.Fail = false;
        await c.RetryAsync(_events.OfType<UserMessageAdded>().Last().Message.Id);
        Assert.Equal("session-0002", history.LoadMeta(c.ConversationId)!.SessionId);
    }

    [Fact]
    public async Task Editing_the_first_message_gives_the_chat_its_new_title()
    {
        var (c, history) = New(new FakeBackend(new ChatDelta("answer")));
        await c.SendAsync("wrong question", []);
        Assert.Equal("wrong question", history.LoadMeta(c.ConversationId)!.Title);

        Assert.True(await c.RewindAndSendAsync(c.Messages[0].Id, "real question", []));

        Assert.Equal("real question", history.LoadMeta(c.ConversationId)!.Title);
    }

    private sealed class SessionBackend : IChatBackend, ICliSessionBackend
    {
        private int _next;
        public bool Fail { get; set; }
        public string Id => "fake";
        public string DisplayName => "Fake CLI";
        public BackendCapabilities Capabilities => new(true, true);
        public CliSession? Resume { get; set; }
        public List<CliSession?> Resumes { get; } = [];

        public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            Resumes.Add(Resume);
            await Task.Yield();
            if (Fail) throw new BackendException(BackendErrorKind.ServerDown, "down");
            yield return new ChatDelta("", Session: Resume ?? new CliSession($"session-{++_next:0000}", "C:\\work"));
            yield return new ChatDelta("ok");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
