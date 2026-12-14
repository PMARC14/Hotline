using System.Net;
using System.Text;
using Hotline.Core.Backends.Api;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Text;

namespace Hotline.Core.Tests.Backends.Api;

/// <summary>The shared API plumbing: server-sent events, message alternation, safe transport and key redaction.</summary>
public sealed class ApiCommonTests
{
    [Fact]
    public async Task Sse_keeps_indentation_and_strips_only_one_space()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("data:    indented code\r\n\r\n: keep-alive comment\r\n\r\ndata:x\n\ndata: last-without-blank-line");
        var items = new List<string>();
        await foreach (var d in Hotline.Core.Backends.Api.ApiCommon.SseData(new MemoryStream(bytes), default)) items.Add(d);
        Assert.Equal(["   indented code", "x", "last-without-blank-line"], items);
    }

    [Fact]
    public void Consecutive_same_role_messages_are_merged()
    {
        var merged = Hotline.Core.Backends.Api.ApiCommon.Alternating(
        [
            new ChatMessage("1", ChatRole.User, "first (cancelled)", [], DateTimeOffset.UnixEpoch),
            new ChatMessage("2", ChatRole.User, "second", [new Attachment("a", "x.png", AttachmentKind.Image, "image/png", [1])], DateTimeOffset.UnixEpoch),
        ]);
        var m = Assert.Single(merged);
        Assert.Equal("first (cancelled)\n\nsecond", m.Text);
        Assert.Single(m.Attachments);
    }

    [Theory]
    [InlineData("not a url", "key")]                      // malformed
    [InlineData("http://127.0.0.1.evil.com/v1", "key")]   // lookalike loopback hosts
    [InlineData("http://localhost.evil.com/v1", "key")]
    [InlineData("not a url", null)]                       // the endpoint is checked even without a key
    public void Unsafe_endpoints_are_refused(string endpoint, string? key)
        => Assert.Throws<BackendException>(() => ApiCommon.RequireSafeTransport(new ConnectionProfile { Name = "X" }, endpoint, key));

    [Theory]
    [InlineData("x")]
    [InlineData("none")]
    [InlineData("lm-studio")]
    public void Short_placeholder_keys_are_not_redacted(string key) =>
        Assert.Equal("index exceeds max tokens: none", ApiCommon.RedactApiKey("index exceeds max tokens: none", key));

    [Fact]
    public void A_real_key_is_redacted() =>
        Assert.Equal("bad key [redacted]", ApiCommon.RedactApiKey("bad key sk-abcdef123456", "sk-abcdef123456"));

    private static async Task<List<string>> Events(string sse)
    {
        var items = new List<string>();
        await foreach (var d in ApiCommon.SseData(new MemoryStream(Encoding.UTF8.GetBytes(sse)), default)) items.Add(d);
        return items;
    }

    [Theory]
    [InlineData("data: a\n", "a")]                  // last event ended by one newline then EOF is not dropped
    [InlineData("data: a\n\ndata: b\n", "a|b")]
    [InlineData("data: a", "a")]                    // no newline at all is kept
    [InlineData("data: a\n\n", "a")]                // ended by a blank line is not repeated at EOF
    public async Task Sse_events_at_the_end_of_the_stream(string sse, string expected)
        => Assert.Equal(expected.Split('|'), await Events(sse));
}
