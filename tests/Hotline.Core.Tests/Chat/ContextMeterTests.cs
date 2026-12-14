using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests.Chat;

/// <summary>The context meter: how much of the model's context window the chat fills.</summary>
public sealed class ContextMeterTests : TempDirTest
{
    private static ChatMessage U(string text, params Attachment[] files) => new(Ids.New(), ChatRole.User, text, files, DateTimeOffset.UnixEpoch);
    private static ChatMessage A(string text) => new(Ids.New(), ChatRole.Assistant, text, [], DateTimeOffset.UnixEpoch, "fake");

    [Fact]
    public void The_estimate_counts_about_four_characters_a_token_and_a_fixed_cost_per_image()
    {
        var image = new Attachment("i", "a.png", AttachmentKind.Image, "image/png", [1, 2, 3]);
        var file = new Attachment("f", "a.txt", AttachmentKind.Text, "text/plain", new byte[400]);
        Assert.Equal(0, ContextMeter.Estimate([]));
        Assert.Equal(25 + 25, ContextMeter.Estimate([U(new string('x', 100)), A(new string('y', 100))]));
        Assert.Equal(1 + ContextMeter.ImageTokens + 100, ContextMeter.Estimate([U("hi", image, file)]));
    }

    [Theory]
    [InlineData("claude-sonnet-4-5", null, null, 200_000)]
    [InlineData("claude-opus-4-6[1m]", null, null, 1_000_000)]
    [InlineData("opus", null, null, 200_000)]                    // Claude Code's aliases
    [InlineData("gemini-3.8-flash", null, null, 1_048_576)]
    [InlineData("gpt-5.2", null, null, 400_000)]
    [InlineData("my-local-model", null, null, null)]              // unknown: the meter shows tokens only
    [InlineData(null, null, null, null)]
    [InlineData("my-local-model", 32_768, null, 32_768)]          // the connection's contextWindow
    [InlineData("claude-sonnet-4-5", 100_000, 200_000, 200_000)]  // what the backend reports wins
    public void The_window_comes_from_the_backend_then_the_connection_then_the_model_name(string? model, int? configured, int? reported, int? expected)
    {
        Assert.Equal(expected, ContextMeter.WindowFor(model, configured, reported));
    }

    [Fact]
    public void A_reported_usage_replaces_the_estimate_until_the_chat_grows()
    {
        var messages = new List<ChatMessage> { U("question"), A("answer") };
        var usage = new ContextMeter.Report(new TokenUsage(12_000, 200_000), "fake", MessageCount: 2);

        var exact = ContextMeter.Read(messages, usage, "fake", null);
        Assert.Equal(new ContextMeter.Reading(12_000, 200_000, Estimated: false), exact);
        Assert.Equal(0.06, exact.Fraction!.Value, 3);

        messages.Add(U(new string('x', 400)));
        Assert.Equal(new ContextMeter.Reading(12_100, 200_000, Estimated: true), ContextMeter.Read(messages, usage, "fake", null));

        Assert.True(ContextMeter.Read(messages, usage, "other", 8_000).Estimated); // another connection: its own count
        Assert.Equal(8_000, ContextMeter.Read(messages, usage, "other", 8_000).Window);
    }

    [Fact]
    public void After_a_model_switch_the_reported_window_gives_way_to_the_new_models()
    {
        var messages = new List<ChatMessage> { U("question"), A("answer") };
        var usage = new ContextMeter.Report(new TokenUsage(12_000, 200_000), "fake", MessageCount: 2, Model: "big-model");

        Assert.Equal(new ContextMeter.Reading(12_000, 200_000, Estimated: false), ContextMeter.Read(messages, usage, "fake", 32_000, model: "big-model"));
        Assert.Equal(new ContextMeter.Reading(12_000, 32_000, Estimated: true), ContextMeter.Read(messages, usage, "fake", 32_000, model: "small-model"));
        Assert.Equal(new ContextMeter.Reading(12_000, 32_000, Estimated: true), ContextMeter.Read(messages, usage, "fake", 32_000, model: null)); // back to the default model
    }

    [Fact]
    public async Task The_controller_notes_which_model_a_usage_came_from()
    {
        var backend = new FakeBackend(new ChatDelta("ok"), new ChatDelta("", Usage: new TokenUsage(5_000, 100_000)));
        var model = "first";
        var c = new ChatController(_ => backend, null, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "m.log"))) { BackendId = "fake", ModelOf = _ => model };
        await c.SendAsync("hi", []);
        model = "second"; // switched afterwards: the report keeps the one it was counted with
        Assert.Equal("first", c.LastUsage!.Model);
    }

    [Theory]
    [InlineData(10, 100, ContextMeter.Level.Ok)]
    [InlineData(80, 100, ContextMeter.Level.High)]
    [InlineData(95, 100, ContextMeter.Level.Full)]
    [InlineData(150, 100, ContextMeter.Level.Full)]
    public void Levels_warn_when_the_window_fills(int tokens, int window, ContextMeter.Level level)
    {
        Assert.Equal(level, new ContextMeter.Reading(tokens, window, false).LevelOf);
        Assert.Equal(ContextMeter.Level.Ok, new ContextMeter.Reading(tokens, null, false).LevelOf);
    }

    [Fact]
    public async Task The_controller_keeps_the_last_reported_usage_and_forgets_it_on_a_new_chat_or_a_rewind()
    {
        var backend = new FakeBackend(new ChatDelta("ok"), new ChatDelta("", Usage: new TokenUsage(5_000, null)));
        var c = new ChatController(_ => backend, null, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        await c.SendAsync("hi", []);
        Assert.Equal(new ContextMeter.Report(new TokenUsage(5_000, null), "fake", 2), c.LastUsage);
        Assert.Equal("ok", c.Messages[^1].Text); // a usage delta adds no text

        await c.RegenerateAsync();
        Assert.Equal(2, c.LastUsage!.MessageCount); // the regenerated turn reported its own
        c.NewChat();
        Assert.Null(c.LastUsage);
    }

    [Fact]
    public async Task A_failed_or_stopped_turn_keeps_no_usage()
    {
        var backend = new FakeBackend(new ChatDelta("", Usage: new TokenUsage(5_000, null))) { Throw = new BackendException(BackendErrorKind.Failed, "x") };
        var c = new ChatController(_ => backend, null, new ManualTimeProvider(), new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "fake" };
        await c.SendAsync("hi", []);
        Assert.Null(c.LastUsage);
    }
}
