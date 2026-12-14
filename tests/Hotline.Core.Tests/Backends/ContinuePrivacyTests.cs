using Hotline.Core.Backends.Api;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Tests.Backends;

public sealed class ContinuePrivacyTests : TempDirTest
{
    [Theory]
    [InlineData("{chat}")]
    [InlineData("{last}")]
    public void Launch_log_contains_only_the_executable_name_and_argument_count(string placeholder)
    {
        var messages = new[] { TestMsg.U("1", "private question\nprivate second line") };
        var (exe, args) = ContinueTargets.FillCommand($"\"C:\\Private Folder\\viewer.exe\" {placeholder} {{file}}",
            ContinueTargets.Values("private title", messages, @"C:\Private Folder\chat.md", null));

        var entry = ContinueTargets.LaunchLog(new CliCommand(exe, args, ""));

        Assert.Equal("continued in viewer.exe (2 args)", entry);
    }

    [Fact]
    public void Launch_log_masks_an_executable_name_filled_from_the_chat()
    {
        var values = ContinueTargets.Values("Title", [TestMsg.U("1", "private-program.exe")], null, null);
        var (exe, args) = ContinueTargets.FillCommand(@"C:\Apps\{last} --open", values, out var executableForLog);

        Assert.Equal(@"C:\Apps\private-program.exe", exe);
        Assert.Equal("continued in [target] (1 args)", ContinueTargets.LaunchLog(new CliCommand(exe, args, ""), executableForLog));
    }

    [Fact]
    public async Task Resume_refuses_to_stop_or_launch_while_the_chat_is_answering()
    {
        var backend = new WaitingBackend();
        var chat = Chat(backend);
        var stopping = false;
        var launched = false;
        var handoff = new ContinueHandoff(chat, _ => { stopping = true; return ValueTask.CompletedTask; });
        var turn = chat.SendAsync("hello", []);
        try
        {
            await backend.Streaming.Task.WaitAsync(TestContext.Current.CancellationToken);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                handoff.ResumeAsync(chat.ConversationId, chat.DestinationVersion, chat.BackendId, () => launched = true));

            Assert.Equal(Strings.Recent_Busy, ex.Message);
            Assert.False(stopping);
            Assert.False(launched);
        }
        finally { backend.Finish.SetResult(); await turn; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resume_waits_for_disposal_and_only_launches_for_the_same_conversation(bool switchChat)
    {
        var chat = Chat(null);
        var originalId = chat.ConversationId;
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handoff = new ContinueHandoff(chat, _ => new ValueTask(disposed.Task));
        var launched = false;

        var pending = handoff.ResumeAsync(originalId, chat.DestinationVersion, chat.BackendId, () => launched = true);
        Assert.False(pending.IsCompleted);
        Assert.False(launched);
        if (switchChat) chat.NewChat();
        var idBeforeDisposal = chat.ConversationId;
        disposed.SetResult();
        if (switchChat) await Assert.ThrowsAsync<InvalidOperationException>(() => pending); // says so: the chat changed
        else await pending;

        Assert.Equal(!switchChat, launched);
        Assert.Equal(switchChat, idBeforeDisposal == chat.ConversationId);
    }

    [Fact]
    public async Task Resume_abandons_the_launch_if_a_new_turn_uses_the_backend_during_disposal()
    {
        var chat = Chat(new FakeBackend(new ChatDelta("hello")));
        var originalId = chat.ConversationId;
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handoff = new ContinueHandoff(chat, _ => new ValueTask(disposed.Task));
        var launched = false;

        var pending = handoff.ResumeAsync(originalId, chat.DestinationVersion, chat.BackendId, () => launched = true);
        await chat.SendAsync("hi", []);
        disposed.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending); // says so: wait for the answer

        Assert.False(launched);
        Assert.Equal(originalId, chat.ConversationId);
    }

    private ChatController Chat(IChatBackend? backend) =>
        new(_ => backend, null, TimeProvider.System, new FileLog(Path.Combine(_dir, "hotline.log"))) { BackendId = "cli" };

    private sealed class WaitingBackend : IChatBackend
    {
        public TaskCompletionSource Streaming { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Id => "cli";
        public string DisplayName => "CLI";
        public BackendCapabilities Capabilities => new(false, false);

        public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            yield return new ChatDelta("", Session: new CliSession("session-0001", ""));
            Streaming.SetResult();
            await Finish.Task.WaitAsync(ct);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_hand_off_for_a_chat_that_changed_says_so()
    {
        var chat = new ChatController(_ => null, null, TimeProvider.System, new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "cli" };
        var handoff = new ContinueHandoff(chat, _ => ValueTask.CompletedTask);
        var launched = false;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handoff.ResumeAsync("another-chat", chat.DestinationVersion, "cli", () => launched = true));
        Assert.False(launched);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }
}
