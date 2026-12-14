using System.Runtime.CompilerServices;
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

    private sealed class Backend(string id, bool images = true) : IChatBackend
    {
        public string Id => id;
        public string DisplayName => id;
        public BackendCapabilities Capabilities { get; } = new(Images: images, TextFiles: true);
        public bool Fail { get; set; }
        public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

        public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [EnumeratorCancellation] CancellationToken ct)
        {
            Calls.Add(conversation.ToList());
            await Task.Yield();
            if (Fail) throw new BackendException(BackendErrorKind.ServerDown, "down");
            yield return new ChatDelta($"answer from {id}");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private (ChatController Chat, HistoryStore History) New(IReadOnlyList<Backend> backends, Func<string, bool>? keep = null)
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var c = new ChatController(id => backends.FirstOrDefault(b => b.Id == id), history, new ManualTimeProvider(),
            new FileLog(Path.Combine(_dir, "h.log")), keep) { BackendId = backends[0].Id };
        c.Event += _events.Add;
        return (c, history);
    }

    [Fact]
    public async Task A_retried_question_keeps_the_id_the_panel_shows()
    {
        var backend = new Backend("api") { Fail = true };
        var (c, _) = New([backend]);
        await c.SendAsync("question", []);
        var shown = _events.OfType<UserMessageAdded>().Single().Message;

        backend.Fail = false;
        await c.RetryAsync(shown.Id);

        Assert.Equal(shown.Id, c.Messages[0].Id);
        Assert.True(c.CanRewind(shown.Id, out _)); // ✎ on the message the panel shows still works
        Assert.True(await c.RegenerateAsync());
        Assert.Contains(_events, e => e is ConversationRewound r && r.FromMessageId == shown.Id);
    }

    [Fact]
    public async Task A_text_only_follow_up_omits_earlier_images_and_keeps_the_original_turn()
    {
        var vision = new Backend("vision");
        var local = new Backend("local", images: false);
        var (c, _) = New([vision, local]);
        var picture = new Attachment("pic", "shot.png", AttachmentKind.Image, "image/png", [1]);
        var notes = new Attachment("notes", "notes.txt", AttachmentKind.Text, "text/plain", "hello"u8.ToArray());
        await c.SendAsync("look at these", [picture, notes]);

        c.BackendId = local.Id;
        await c.SendAsync("tell me more", []);

        var sent = Assert.Single(local.Calls)[0];
        Assert.Equal("look at these", sent.Text);
        Assert.Same(notes, Assert.Single(sent.Attachments));
        Assert.Equal(new[] { picture, notes }, c.Messages[0].Attachments);

        c.BackendId = vision.Id;
        await c.SendAsync("look again", []);
        Assert.Same(picture, vision.Calls[^1][0].Attachments[0]);
    }

    [Fact]
    public async Task Retry_checks_the_failed_questions_attachments_against_the_current_connection()
    {
        var vision = new Backend("vision") { Fail = true };
        var local = new Backend("local", images: false);
        var (c, _) = New([vision, local]);
        var picture = new Attachment("pic", "shot.png", AttachmentKind.Image, "image/png", [1]);
        await c.SendAsync("what is this", [picture]);
        var question = Assert.Single(_events.OfType<UserMessageAdded>()).Message;

        c.BackendId = local.Id;
        await c.RetryAsync(question.Id);

        Assert.Empty(local.Calls);
        Assert.Empty(c.Messages);
        c.BackendId = vision.Id;
        vision.Fail = false;
        await c.RetryAsync(question.Id);
        Assert.Equal(question.Id, c.Messages[0].Id);
        Assert.Same(picture, Assert.Single(vision.Calls[^1][0].Attachments));
    }

    [Fact]
    public async Task Retrying_an_older_failed_question_cannot_resend_the_latest_question()
    {
        var backend = new Backend("api") { Fail = true };
        var (c, _) = New([backend]);
        await c.SendAsync("first", []);
        await c.SendAsync("second", []);
        var questions = _events.OfType<UserMessageAdded>().Select(e => e.Message).ToArray();
        backend.Fail = false;

        await c.RetryAsync(questions[0].Id);
        Assert.Equal(2, backend.Calls.Count);
        await c.RetryAsync(questions[1].Id);

        Assert.Equal(3, backend.Calls.Count);
        Assert.Equal(questions[1].Id, c.Messages[0].Id);
        Assert.Equal("second", c.Messages[0].Text);
    }

    [Fact]
    public async Task Regenerate_is_refused_before_anything_is_dropped_when_the_connection_cannot_take_the_attachments()
    {
        var withImages = new Backend("vision");
        var textOnly = new Backend("local", images: false);
        var (c, history) = New([withImages, textOnly]);
        var picture = new Attachment("p1", "shot.png", AttachmentKind.Image, "image/png", [1, 2, 3]);
        await c.SendAsync("what is this", [picture]);
        c.BackendId = "local";

        Assert.False(c.CanRegenerate(null, out var reason));
        Assert.NotNull(reason);
        Assert.False(await c.RegenerateAsync());
        Assert.Equal(2, c.Messages.Count);
        Assert.Equal(2, history.Load(c.ConversationId).Count);
    }

    [Fact]
    public async Task Editing_a_turn_that_was_never_saved_still_drops_the_saved_turns_after_it()
    {
        var cli = new Backend("cli");
        var api = new Backend("api");
        var (c, history) = New([cli, api], keep: id => id == "api");
        await c.SendAsync("one", []);   // cli: not saved
        c.BackendId = "api";
        await c.SendAsync("two", []);   // api: saves one, answer, two, answer
        c.BackendId = "cli";
        await c.SendAsync("three", []); // cli: not saved
        c.BackendId = "api";
        await c.SendAsync("four", []);  // api: appended
        Assert.Equal(6, history.Load(c.ConversationId).Count);

        var third = c.Messages[4];
        Assert.Equal("three", third.Text);
        Assert.True(await c.RewindAndSendAsync(third.Id, "three, edited", []));

        Assert.Equal(["one", "answer from cli", "two", "answer from api", "three, edited", "answer from api"],
            history.Load(c.ConversationId).Select(e => e.Text));
    }
}
