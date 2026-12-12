using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests;

/// <summary>Follow-ups from the Opus review of the 2026-12-11 fixes.</summary>
public sealed class ReviewFollowUpTests : TempDirTest
{
    [Theory]
    [InlineData("x")]
    [InlineData("none")]
    [InlineData("lm-studio")]
    public void Short_placeholder_keys_are_not_redacted(string key) =>
        Assert.Equal("index exceeds max tokens: none", ApiCommon.RedactApiKey("index exceeds max tokens: none", key));

    [Fact]
    public void A_real_key_is_redacted() =>
        Assert.Equal("bad key [redacted]", ApiCommon.RedactApiKey("bad key sk-abcdef123456", "sk-abcdef123456"));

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

    [Fact]
    public void A_duplicate_that_could_not_take_the_key_says_so()
    {
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("work"), "sk-1");
        var settings = new HotlineSettings();
        settings.Chat.Connections.Add(new ConnectionProfile { Id = "work", Name = "Work", Type = BackendType.Anthropic });
        IReadOnlyList<string> Problem(Action<HotlineSettings> change) { change(settings); return ["backup failed"]; }
        IReadOnlyList<string> Fine(Action<HotlineSettings> change) { change(settings); return []; }
        Assert.True(ConnectionLifecycle.DuplicateWithKey(Problem, secrets, "work", _dir).KeyNotCopied);
        Assert.False(ConnectionLifecycle.DuplicateWithKey(Fine, secrets, "work", _dir).KeyNotCopied);
    }
}
