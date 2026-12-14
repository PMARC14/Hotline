using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests.Chat;

/// <summary>Pinned chats (kept, listed at the top) and searching inside saved chats.</summary>
public sealed class HistoryPinSearchTests : TempDirTest
{
    private readonly ManualTimeProvider _clock = new();
    private HistoryStore Store() => new(Path.Combine(_dir, "history"), _clock);

    private static ChatMessage U(string text) => new(Ids.New(), ChatRole.User, text, [], DateTimeOffset.UnixEpoch);
    private static ChatMessage A(string text) => new(Ids.New(), ChatRole.Assistant, text, [], DateTimeOffset.UnixEpoch, "api");

    [Fact]
    public void Pinning_a_chat_keeps_its_place_in_the_list_and_survives_pruning()
    {
        var store = Store();
        store.Append("old", U("old question"));
        store.Append("new", U("new question"));
        var long_ago = _clock.GetUtcNow().UtcDateTime.AddDays(-40);
        File.SetLastWriteTimeUtc(store.PathFor("old"), long_ago);

        Assert.True(store.SetPinned("old", true));

        Assert.Equal(["new", "old"], store.Recent(10).Select(s => s.Id)); // pinning isn't using it
        Assert.True(store.Recent(10).Single(s => s.Id == "old").Pinned);
        Assert.Equal(0, store.Prune(retentionDays: 30));
        Assert.True(File.Exists(store.PathFor("old")));

        Assert.True(store.SetPinned("old", false));
        Assert.Equal(2, store.Prune(retentionDays: 30)); // its transcript and its record
    }

    [Fact]
    public void A_pinned_chat_is_listed_even_past_the_list_size()
    {
        var store = Store();
        store.Append("pinned", U("keep me"));
        File.SetLastWriteTimeUtc(store.PathFor("pinned"), DateTime.UtcNow.AddDays(-5));
        store.SetPinned("pinned", true);
        for (var i = 0; i < 3; i++) store.Append($"chat{i}", U($"chat {i}"));

        var recent = store.Recent(2);

        Assert.Equal(3, recent.Count);
        Assert.Equal("pinned", recent[^1].Id);
        Assert.Equal("keep me", recent[^1].Title);
    }

    [Fact]
    public void Recent_pinned_chats_do_not_use_up_the_list_size()
    {
        var store = Store();
        for (var i = 0; i < 2; i++)
        {
            store.Append($"old{i}", U($"old {i}"));
            File.SetLastWriteTimeUtc(store.PathFor($"old{i}"), DateTime.UtcNow.AddDays(-5 - i));
        }
        for (var i = 0; i < 2; i++)
        {
            store.Append($"pin{i}", U($"pin {i}"));
            store.SetPinned($"pin{i}", true);
        }

        Assert.Equal(["old0", "old1", "pin0", "pin1"], store.Recent(2).Select(s => s.Id).Order());
    }

    [Fact]
    public void A_chat_whose_record_cannot_be_read_is_not_pruned()
    {
        var store = Store();
        store.Append("locked", U("maybe pinned"));
        store.SetPinned("locked", true);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(_dir, "history"))) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-40));
        var meta = Directory.EnumerateFiles(Path.Combine(_dir, "history"), "*.meta.json").Single();
        using (new FileStream(meta, FileMode.Open, FileAccess.Read, FileShare.None)) // another program holds it
            Assert.Equal(0, store.Prune(retentionDays: 30));
        Assert.True(File.Exists(store.PathFor("locked")));
    }

    [Fact]
    public async Task Sending_in_a_pinned_chat_keeps_it_pinned()
    {
        var store = Store();
        var c = new ChatController(_ => new FakeBackend(new ChatDelta("ok")), store, _clock, new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        await c.SendAsync("one", []);
        Assert.True(store.SetPinned(c.ConversationId, true));
        await c.SendAsync("two", []);
        Assert.True(store.LoadMeta(c.ConversationId)!.Pinned);
        Assert.True(await c.RegenerateAsync());
        Assert.True(store.LoadMeta(c.ConversationId)!.Pinned);
    }

    [Fact]
    public void Search_finds_words_anywhere_in_a_chat_and_quotes_where()
    {
        var store = Store();
        store.Append("pasta", U("dinner ideas"));
        store.Append("pasta", A("Try a carbonara: eggs, pecorino, guanciale and black pepper."));
        store.Append("tax", U("tax forms"));

        var found = store.Search(["pasta", "tax"], "PECORINO eggs", default);

        var hit = Assert.Single(found);
        Assert.Equal("pasta", hit.Key);
        Assert.Contains("pecorino", hit.Value);
        Assert.True(hit.Value.Length <= HistoryStore.SnippetLength + 2); // plus the ellipses
    }

    [Fact]
    public void Search_needs_every_word_but_not_in_one_message_and_skips_unreadable_chats()
    {
        var store = Store();
        store.Append("both", U("alpha"));
        store.Append("both", A("beta"));
        store.Append("one", U("alpha only"));

        Assert.Equal(["both"], store.Search(["both", "one", "missing", "..\\bad"], "alpha beta", default).Keys);
        Assert.Empty(store.Search(["both"], "   ", default));
    }

    [Fact]
    public void Search_stops_when_cancelled()
    {
        var store = Store();
        store.Append("a", U("text"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => store.Search(["a"], "text", cts.Token));
    }

    [Fact]
    public void Snippet_is_one_line_around_the_first_match()
    {
        var text = new string('x', 200) + "\nthe needle is here\n" + new string('y', 200);
        var snippet = HistoryStore.Snippet(text, ["needle"]);
        Assert.DoesNotContain('\n', snippet);
        Assert.Contains("needle", snippet);
        Assert.StartsWith("…", snippet);
        Assert.EndsWith("…", snippet);
    }

    // ---- the list

    private static readonly HistoryStore.Summary[] Recent =
    [
        new("c4", "Current chat", DateTimeOffset.Now, 2),
        new("c3", "Tax forms for 2026", DateTimeOffset.Now.AddHours(-1), 6, Pinned: true),
        new("c2", "Pasta recipe", DateTimeOffset.Now.AddDays(-1), 4),
        new("c1", "Old tax question", DateTimeOffset.Now.AddDays(-3), 4, Pinned: true),
    ];

    [Fact]
    public void Pinned_chats_sit_at_the_top_and_the_list_opens_on_the_newest_unpinned_one()
    {
        var v = HistoryList.Build(Recent, "c4", "");
        Assert.Equal(["c1", "c3", "c2", "c4"], v.Items.Select(i => i.Id));
        Assert.Equal("c2", v.Items[v.Selected].Id);
    }

    [Fact]
    public void Text_matches_join_title_matches_with_their_snippet()
    {
        var v = HistoryList.Build(Recent, "c4", "carbonara", new Dictionary<string, string> { ["c2"] = "…a carbonara…" });
        Assert.Equal(["c2"], v.Items.Select(i => i.Id));
        Assert.Equal("…a carbonara…", v.Snippets["c2"]);

        var both = HistoryList.Build(Recent, "c4", "tax", new Dictionary<string, string> { ["c2"] = "…tax on pasta…" });
        Assert.Equal(["c1", "c3", "c2"], both.Items.Select(i => i.Id));
        Assert.False(both.Snippets.ContainsKey("c1")); // the title already shows why
    }
}
