using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Backends.Codex;
using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Chat;

/// <summary>Backends report how much of the context a turn used (the context meter's exact count).</summary>
public sealed class TokenUsageTests
{
    private static TokenUsage? Last(IEnumerable<ChatDelta> deltas) => deltas.Where(d => d.Usage is not null).Select(d => d.Usage).LastOrDefault();

    [Fact]
    public void Claude_code_counts_the_last_message_with_its_cache_and_reports_the_window()
    {
        var p = new ClaudeTurnParser();
        string[] lines =
        [
            """{"type":"stream_event","event":{"type":"message_start","message":{"usage":{"input_tokens":10,"cache_creation_input_tokens":2000,"cache_read_input_tokens":18000,"output_tokens":1}}}}""",
            """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"Hi"}}}""",
            """{"type":"stream_event","event":{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":50}}}""",
            """{"type":"stream_event","event":{"type":"message_start","message":{"usage":{"input_tokens":5,"cache_read_input_tokens":20100,"output_tokens":1}}}}""",
            """{"type":"stream_event","event":{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":300}}}""",
            """{"type":"result","subtype":"success","is_error":false,"result":"Hi","usage":{"input_tokens":15},"modelUsage":{"claude-sonnet-4-5":{"inputTokens":15,"contextWindow":200000}}}""",
        ];
        var deltas = lines.SelectMany(p.Feed).ToList();
        Assert.Equal(new TokenUsage(5 + 20_100 + 300, 200_000), Last(deltas));
        Assert.Equal("Hi", string.Concat(deltas.Select(d => d.Text)));
    }

    [Fact]
    public void Claude_code_without_partial_messages_uses_the_assistant_message_usage()
    {
        var p = new ClaudeTurnParser();
        string[] lines =
        [
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Hi"}],"usage":{"input_tokens":100,"cache_read_input_tokens":900,"output_tokens":20}}}""",
            """{"type":"result","subtype":"success","is_error":false,"result":"Hi"}""",
        ];
        Assert.Equal(new TokenUsage(1_020, null), Last(lines.SelectMany(p.Feed)));
    }

    [Fact]
    public void Claude_code_reports_nothing_when_it_counted_nothing()
    {
        var p = new ClaudeTurnParser();
        Assert.Null(Last(p.Feed("""{"type":"result","subtype":"success","is_error":false,"result":"Hi"}""")));
    }

    [Fact]
    public void Codex_reports_a_turn_without_tools()
    {
        var p = new CodexTurnParser();
        string[] lines =
        [
            """{"type":"item.completed","item":{"id":"m","type":"agent_message","text":"Hi"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":12000,"cached_input_tokens":11000,"output_tokens":40}}""",
        ];
        Assert.Equal(new TokenUsage(12_040, null), Last(lines.SelectMany(p.Feed)));
    }

    [Fact]
    public void Codex_usage_after_tool_calls_adds_up_several_requests_so_it_isnt_reported()
    {
        var p = new CodexTurnParser();
        string[] lines =
        [
            """{"type":"item.started","item":{"id":"c1","type":"command_execution","command":"ls","status":"in_progress"}}""",
            """{"type":"item.completed","item":{"id":"m","type":"agent_message","text":"Hi"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":36000,"output_tokens":40}}""",
        ];
        Assert.Null(Last(lines.SelectMany(p.Feed)));
    }
}
