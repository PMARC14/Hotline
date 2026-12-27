using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests.Chat;

public sealed class RecentChatsTests : TempDirTest
{
    private readonly ManualTimeProvider _clock = new();

    private HistoryStore Store() => new(Path.Combine(_dir, "history"), _clock);

    private ChatMessage Msg(ChatRole role, string text, params Attachment[] a) => new(Ids.New(), role, text, a, _clock.GetUtcNow(), role == ChatRole.Assistant ? "agy" : null);

    [Fact]
    public void Recent_lists_newest_first_with_a_title_from_the_first_question()
    {
        var store = Store();
        store.Append("old", Msg(ChatRole.User, "why is the sky blue"));
        store.Append("old", Msg(ChatRole.Assistant, "Rayleigh scattering."));
        File.SetLastWriteTimeUtc(store.PathFor("old"), DateTime.UtcNow.AddHours(-2));
        store.Append("new", Msg(ChatRole.User, "  render me a complex markdown statement to test rendering, with tables, code, lists and quotes please  "));
        var recent = store.Recent(10);
        Assert.Equal(["new", "old"], recent.Select(r => r.Id));
        Assert.Equal("why is the sky blue", recent[1].Title);
        Assert.Equal(2, recent[1].MessageCount);
        Assert.True(recent[0].Title.Length <= 61 && recent[0].Title.EndsWith('…'));
    }

    [Fact]
    public void Recent_skips_unreadable_or_empty_files_and_respects_count()
    {
        var store = Store();
        for (var i = 0; i < 5; i++) store.Append($"c{i}", Msg(ChatRole.User, $"q{i}"));
        File.WriteAllText(store.PathFor("broken"), "{ not json");
        File.WriteAllText(store.PathFor("empty"), "");
        var recent = store.Recent(3);
        Assert.Equal(3, recent.Count);
        Assert.DoesNotContain(recent, r => r.Id is "broken" or "empty");
    }

    [Theory]
    [InlineData(1, "from the record", 7)]   // the record was written after the messages: they aren't read
    [InlineData(0, "from the messages", 1)] // the same moment: can't tell, read them
    [InlineData(-1, "from the messages", 1)] // the messages changed since
    public void Recent_reads_the_messages_only_when_the_record_may_be_out_of_date(int recordSecondsLater, string title, int count)
    {
        var store = Store();
        store.Append("c", Msg(ChatRole.User, "from the messages"));
        store.SaveMeta("c", new HistoryStore.Meta("from the record", _clock.GetUtcNow(), "claude", null, null, 7));
        var at = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(store.PathFor("c"), at);
        File.SetLastWriteTimeUtc(Path.ChangeExtension(store.PathFor("c"), ".meta.json"), at.AddSeconds(recordSecondsLater));

        var chat = Assert.Single(store.Recent(10));

        Assert.Equal((title, count, true, "claude"), (chat.Title, chat.MessageCount, chat.HasTranscript, chat.BackendId));
    }

    [Fact]
    public void Pinning_a_chat_whose_messages_changed_since_its_record_keeps_them_in_charge()
    {
        var store = Store();
        store.SaveMeta("c", new HistoryStore.Meta("old title", _clock.GetUtcNow(), null, null, null, 7));
        store.Append("c", Msg(ChatRole.User, "new title"));
        File.SetLastWriteTimeUtc(store.PathFor("c"), DateTime.UtcNow.AddMinutes(1));

        store.SetPinned("c", true);

        var chat = Assert.Single(store.Recent(10));
        Assert.Equal(("new title", 1, true), (chat.Title, chat.MessageCount, chat.Pinned));
    }

    [Fact]
    public async Task Resume_restores_messages_continues_the_same_file_and_replays_context()
    {
        var store = Store();
        store.Append("conv", Msg(ChatRole.User, "first question", new Attachment("a", "shot.png", AttachmentKind.Image, "image/png", [1])));
        store.Append("conv", Msg(ChatRole.Assistant, "first answer"));
        var backend = new FakeBackend(new ChatDelta("ok"));
        var chat = new ChatController(_ => backend, store, _clock, new FileLog(Path.Combine(_dir, "h.log")));
        var events = new List<ChatEvent>();
        chat.Event += events.Add;

        Assert.True(await chat.ResumeAsync("conv"));
        Assert.Equal("conv", chat.ConversationId);
        Assert.IsType<ConversationReset>(events[0]);
        var resumed = Assert.IsType<ConversationResumed>(events[1]);
        Assert.Contains("[attached: shot.png]", chat.Messages[0].Text);

        await chat.SendAsync("follow up", []);
        Assert.Equal(["first question", "first answer"], resumed.Messages.Select(m => m.Text.Split('\n')[0]));
        Assert.Equal(["first question", "first answer", "follow up"], backend.Calls[0].Select(m => m.Text.Split('\n')[0]));
        Assert.Equal(4, store.Load("conv").Count);
    }

    [Fact]
    public async Task Resume_of_a_missing_chat_changes_nothing()
    {
        var chat = new ChatController(_ => null, Store(), _clock, new FileLog(Path.Combine(_dir, "h.log")));
        var id = chat.ConversationId;
        Assert.False(await chat.ResumeAsync("nope"));
        Assert.Equal(id, chat.ConversationId);
    }
}
