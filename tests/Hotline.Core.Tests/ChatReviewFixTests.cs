using System.Runtime.CompilerServices;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests;

/// <summary>Retry, regenerate and rewind after the 2026-12-09 review of #83–#91.</summary>
public sealed class ChatReviewFixTests : TempDirTest
{
    private readonly List<ChatEvent> _events = [];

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
        await c.RetryAsync();

        Assert.Equal(shown.Id, c.Messages[0].Id);
        Assert.True(c.CanRewind(shown.Id, out _)); // ✎ on the message the panel shows still works
        Assert.True(await c.RegenerateAsync());
        Assert.Contains(_events, e => e is ConversationRewound r && r.FromMessageId == shown.Id);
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
