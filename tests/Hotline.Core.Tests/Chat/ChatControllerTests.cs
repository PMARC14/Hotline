using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text;

namespace Hotline.Core.Tests.Chat;

public sealed class ChatControllerTests : TempDirTest
{
    private readonly List<ChatEvent> _events = [];

    private ChatController New(IChatBackend? backend, HistoryStore? history = null)
    {
        var c = new ChatController(id => id == "fake" ? backend : null, history, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log")))
        { BackendId = "fake" };
        c.Event += _events.Add;
        return c;
    }

    [Fact]
    public async Task Destination_version_tracks_selection_new_chat_and_successful_resume()
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var c = New(new FakeBackend(new ChatDelta("ok")), history);
        long Version() => c.DestinationVersion;
        var initial = Version();
        c.BackendId = "fake";
        Assert.Equal(initial, Version());
        c.BackendId = "other";
        c.BackendId = "fake";
        Assert.True(Version() > initial);
        await c.SendAsync("hi", []);
        var saved = c.ConversationId;
        var beforeNew = Version();
        c.NewChat();
        Assert.True(Version() > beforeNew);
        var beforeResume = Version();
        Assert.False(await c.ResumeAsync("missing"));
        Assert.Equal(beforeResume, Version());
        Assert.True(await c.ResumeAsync(saved));
        Assert.True(Version() > beforeResume);
    }

    [Fact]
    public async Task New_chat_cancels_a_pending_cli_resume_and_discards_late_messages()
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        history.SaveMeta("old", new HistoryStore.Meta("saved", DateTimeOffset.UnixEpoch, "fake", "session-0001", null, 1));
        var c = New(new FakeBackend(), history);
        var loaded = new TaskCompletionSource<IReadOnlyList<HistoryStore.Entry>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.CliTranscript = (_, _, ct) => { started.SetResult(ct); return loaded.Task; };

        var pending = c.ResumeAsync("old");
        var token = await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        c.NewChat();
        var currentId = c.ConversationId;
        loaded.SetResult([new("cli-0", ChatRole.User, "old message", DateTimeOffset.UnixEpoch, "fake", [])]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(currentId, c.ConversationId);
        Assert.Empty(c.Messages);
        Assert.DoesNotContain(_events, e => e is ConversationResumed);
    }

    [Fact]
    public async Task Newer_open_supersedes_a_large_local_restore()
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        history.Append("large", new ChatMessage("old", ChatRole.User, "old message", [], DateTimeOffset.UnixEpoch));
        var path = history.PathFor("large");
        var line = File.ReadAllText(path);
        File.WriteAllLines(path, Enumerable.Repeat(line.TrimEnd(), 4096));
        history.Append("latest", new ChatMessage("new", ChatRole.User, "new message", [], DateTimeOffset.UnixEpoch));
        var c = New(null, history);

        // Both clicks run before either asynchronous continuation, as on a single UI thread.
        var scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
        var (old, latest) = await Task.Factory.StartNew(() => (c.ResumeAsync("large"), c.ResumeAsync("latest")),
            TestContext.Current.CancellationToken, TaskCreationOptions.None, scheduler);

        Assert.True(await latest);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);
        Assert.Equal("latest", c.ConversationId);
        Assert.Equal("new message", Assert.Single(c.Messages).Text);
        Assert.Single(_events.OfType<ConversationReset>());
        Assert.Equal("latest", Assert.Single(_events.OfType<ConversationResumed>()).ConversationId);
    }

    [Fact]
    public async Task Send_streams_deltas_and_records_both_messages()
    {
        var c = New(new FakeBackend(new ChatDelta("Hel"), new ChatDelta("lo")));
        await c.SendAsync("  hi  ", []);

        Assert.Collection(_events,
            e => Assert.Equal("hi", Assert.IsType<UserMessageAdded>(e).Message.Text),
            e => Assert.Equal("Fake", Assert.IsType<AssistantStarted>(e).BackendName),
            e => Assert.Equal("Hel", Assert.IsType<AssistantDelta>(e).Text),
            e => Assert.Equal("lo", Assert.IsType<AssistantDelta>(e).Text),
            e => Assert.IsType<AssistantCompleted>(e));
        Assert.Equal([ChatRole.User, ChatRole.Assistant], c.Messages.Select(m => m.Role));
        Assert.Equal("Hello", c.Messages[1].Text);
        Assert.Equal("fake", c.Messages[1].BackendId);
        Assert.False(c.IsBusy);
    }

    [Fact]
    public async Task Reset_delta_replaces_text()
    {
        var c = New(new FakeBackend(new ChatDelta("draft"), new ChatDelta("final", ResetBefore: true)));
        await c.SendAsync("q", []);
        Assert.Contains(_events, e => e is AssistantDelta { Text: "final", Replace: true });
        Assert.Equal("final", c.Messages[1].Text);
    }

    [Fact]
    public async Task Empty_send_does_nothing()
    {
        var c = New(new FakeBackend(new ChatDelta("x")));
        await c.SendAsync("   ", []);
        Assert.Empty(_events);
    }

    [Fact]
    public async Task Backend_failure_reports_kind_and_drops_user_message_from_context()
    {
        var c = New(new FakeBackend { Throw = new BackendException(BackendErrorKind.NotLoggedIn, "sign in") });
        await c.SendAsync("q", []);
        var failed = Assert.IsType<AssistantFailed>(_events[^1]);
        Assert.Equal(BackendErrorKind.NotLoggedIn, failed.Kind);
        Assert.Empty(c.Messages);
    }

    [Fact]
    public async Task Retry_resends_last_failed_message_without_duplicating_it()
    {
        var calls = 0;
        IChatBackend backend = new FakeBackend { Throw = new BackendException(BackendErrorKind.Failed, "boom") };
        var c = new ChatController(_ => calls++ == 0 ? backend : new FakeBackend(new ChatDelta("ok")), null,
            new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        c.Event += _events.Add;
        await c.SendAsync("q", []);
        var questionId = Assert.Single(_events.OfType<UserMessageAdded>()).Message.Id;
        _events.Clear();
        await c.RetryAsync(questionId);
        Assert.DoesNotContain(_events, e => e is UserMessageAdded);
        Assert.Equal("q", c.Messages[0].Text);
        Assert.Equal("ok", c.Messages[1].Text);
    }

    [Fact]
    public async Task Unknown_backend_fails_with_not_configured()
    {
        var c = New(null);
        await c.SendAsync("q", []);
        Assert.Equal(BackendErrorKind.NotConfigured, Assert.IsType<AssistantFailed>(_events[^1]).Kind);
    }

    [Fact]
    public async Task Cancel_keeps_partial_reply()
    {
        var gate = new TaskCompletionSource();
        var c = New(new FakeBackend(new ChatDelta("part"), new ChatDelta("never")) { Gate = gate });
        var send = c.SendAsync("q", []);
        c.Cancel();
        await send;
        Assert.IsType<AssistantCancelled>(_events[^1]);
        Assert.Equal("part", c.Messages[1].Text);
    }

    [Fact]
    public async Task Second_send_while_busy_is_ignored()
    {
        var gate = new TaskCompletionSource();
        var c = New(new FakeBackend(new ChatDelta("a"), new ChatDelta("b")) { Gate = gate });
        var first = c.SendAsync("one", []);
        await c.SendAsync("two", []);
        gate.SetResult();
        await first;
        Assert.Single(_events.OfType<UserMessageAdded>());
    }

    [Fact]
    public async Task New_chat_during_streaming_does_not_leak_into_new_conversation()
    {
        var gate = new TaskCompletionSource();
        var c = New(new FakeBackend(new ChatDelta("old"), new ChatDelta("more")) { Gate = gate });
        var send = c.SendAsync("q", []);
        var oldId = c.ConversationId;
        c.NewChat();
        await send;
        Assert.NotEqual(oldId, c.ConversationId);
        Assert.Empty(c.Messages);
        Assert.Contains(_events, e => e is ConversationReset);
    }

    [Fact]
    public void Images_rejected_when_backend_cannot_read_them()
    {
        var c = New(new FakeBackend { Capabilities = new(Images: false, TextFiles: true) });
        var ok = c.CanAccept([new Attachment("1", "a.png", AttachmentKind.Image, "image/png", [1])], out var reason);
        Assert.False(ok);
        Assert.Contains("images", reason);
    }

    [Fact]
    public async Task Completed_turn_is_written_to_history()
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var c = New(new FakeBackend(new ChatDelta("answer")), history);
        await c.SendAsync("question", []);
        Assert.Equal(["question", "answer"], history.Load(c.ConversationId).Select(e => e.Text));
    }

    [Fact]
    public async Task Send_right_after_new_chat_is_not_swallowed_while_old_turn_unwinds()
    {
        var gate = new TaskCompletionSource();
        var backend = new FakeBackend(new ChatDelta("old"), new ChatDelta("x")) { Gate = gate, SlowCancel = true };
        var c = New(backend);
        var first = c.SendAsync("one", []);
        c.NewChat();
        var second = c.SendAsync("two", []);
        gate.SetResult();
        await Task.WhenAll(first, second);
        Assert.Contains(_events, e => e is UserMessageAdded { Message.Text: "two" });
        Assert.Equal(2, backend.Calls.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the old turn's teardown throws late
    public async Task Old_turn_unwinding_after_new_chat_sends_nothing_into_it(bool lateFailure)
    {
        // The presenter turns Stop back into Send on Cancelled/Completed: an old turn's must not reach the new chat.
        var gate = new TaskCompletionSource();
        var c = New(new FakeBackend(new ChatDelta("old")) { Gate = gate, SlowCancel = true,
            Throw = lateFailure ? new BackendException(BackendErrorKind.Failed, "teardown blew up") : null });
        var send = c.SendAsync("q", []);
        var questionId = c.Messages[0].Id;
        c.NewChat();
        var afterReset = _events.Count;
        gate.TrySetResult();
        await send;
        Assert.DoesNotContain(_events.Skip(afterReset), e => e is AssistantCancelled or AssistantCompleted or AssistantDelta or AssistantStatus or AssistantFailed);
        if (!lateFailure) return;
        _events.Clear();
        await c.RetryAsync(questionId);
        Assert.Null(c.FailedQuestion);
        Assert.Empty(_events); // nothing to retry in the new chat
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Old_turn_cannot_mutate_reopened_chat_while_a_new_turn_is_busy(bool lateFailure)
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var oldGate = new TaskCompletionSource();
        var newGate = new TaskCompletionSource();
        var oldBackend = new FakeBackend(new ChatDelta("old partial")) { Gate = oldGate, SlowCancel = true,
            Throw = lateFailure ? new BackendException(BackendErrorKind.Failed, "late failure") : null };
        var newBackend = new FakeBackend(new ChatDelta("new answer")) { Gate = newGate };
        IChatBackend backend = oldBackend;
        var c = new ChatController(_ => backend, history, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        c.Event += _events.Add;
        var id = c.ConversationId;
        history.Append(id, new ChatMessage("saved", ChatRole.Assistant, "saved answer", [], DateTimeOffset.UnixEpoch));

        var oldTurn = c.SendAsync("old question", []);
        var oldQuestionId = c.Messages[0].Id;
        c.NewChat();
        Assert.True(await c.ResumeAsync(id));
        backend = newBackend;
        var newTurn = c.SendAsync("new question", []);
        var afterStart = _events.Count;
        oldGate.SetResult();
        await oldTurn;
        var stillBusy = c.IsBusy;
        var whileUnwinding = _events.Skip(afterStart).ToArray();
        var messages = c.Messages.Select(m => m.Text).ToArray();
        var persisted = history.Load(id).Select(e => e.Text).ToArray();
        newGate.SetResult();
        await newTurn;

        Assert.True(stillBusy);
        Assert.Empty(whileUnwinding);
        Assert.Equal(["saved answer", "new question"], messages);
        Assert.Equal(["saved answer"], persisted);
        Assert.Equal(["saved answer", "new question", "new answer"], history.Load(id).Select(e => e.Text));
        _events.Clear();
        await c.RetryAsync(oldQuestionId);
        Assert.Null(c.FailedQuestion);
        Assert.Empty(_events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reopened_answer_retains_completion_state(bool cancelled)
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var c = New(new FakeBackend(new ChatDelta("answer")) { Gate = cancelled ? new TaskCompletionSource() : null }, history);
        var id = c.ConversationId;
        var send = c.SendAsync("question", []);
        if (cancelled) c.Cancel();
        await send;

        c.NewChat();
        Assert.True(await c.ResumeAsync(id));
        var restored = Assert.Single(_events.OfType<ConversationResumed>()).Messages.Last();
        Assert.Equal("answer", restored.Text);
        Assert.Equal(!cancelled, restored.Completed);
    }

    [Fact]
    public async Task Cut_off_answer_keeps_its_text_but_is_not_completed()
    {
        var history = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        var c = New(new FakeBackend(new ChatDelta("half"), ChatDelta.CutOffNote("cut off")), history);
        var id = c.ConversationId;
        await c.SendAsync("question", []);

        Assert.DoesNotContain(_events, e => e is AssistantCompleted);
        Assert.Contains(_events, e => e is AssistantCancelled);
        var kept = c.Messages.Last();
        Assert.Equal("half", kept.Text);
        Assert.False(kept.Completed);
        Assert.False(c.IsBusy);

        c.NewChat();
        Assert.True(await c.ResumeAsync(id));
        Assert.False(Assert.Single(_events.OfType<ConversationResumed>()).Messages.Last().Completed);
    }

    [Theory]
    [InlineData("old answer", true)]
    [InlineData("", false)]
    public async Task Legacy_answer_with_text_is_restored_as_completed(string text, bool completed)
    {
        var history = new HistoryStore(_dir, new ManualTimeProvider());
        var c = New(null, history);
        const string id = "legacy";
        var oldEntry = $$"""{"id":"old","role":"assistant","text":"{{text}}","at":"2026-01-01T00:00:00Z"}""";
        Directory.CreateDirectory(_dir);
        File.WriteAllText(history.PathFor(id), oldEntry);

        Assert.True(await c.ResumeAsync(id));
        var restored = Assert.Single(Assert.Single(_events.OfType<ConversationResumed>()).Messages);
        Assert.Equal(completed, restored.Completed);
        Assert.Equal(oldEntry, File.ReadAllText(history.PathFor(id)));
    }

    [Fact]
    public async Task Cancel_before_any_text_keeps_the_question_in_context()
    {
        var gate = new TaskCompletionSource();
        var c = New(new FakeBackend(new ChatDelta("")) { Gate = gate });
        var send = c.SendAsync("explain X", []);
        c.Cancel();
        await send;
        Assert.Equal("explain X", Assert.Single(c.Messages).Text);
    }

    [Fact]
    public async Task Resume_is_refused_while_answering_or_for_the_current_chat()
    {
        var store = new HistoryStore(Path.Combine(_dir, "history"), new ManualTimeProvider());
        store.Append("other", new ChatMessage("u", ChatRole.User, "hi", [], DateTimeOffset.UnixEpoch));
        var gate = new TaskCompletionSource();
        var chat = new ChatController(_ => new FakeBackend(new ChatDelta("a")) { Gate = gate }, store, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log")));
        var send = chat.SendAsync("q", []);
        Assert.True(chat.IsBusy);
        Assert.False(await chat.ResumeAsync("other"));
        gate.SetResult();
        await send;
        Assert.False(await chat.ResumeAsync(chat.ConversationId));
        Assert.True(await chat.ResumeAsync("other"));
    }
}
