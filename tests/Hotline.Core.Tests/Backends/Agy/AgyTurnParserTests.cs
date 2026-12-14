using Hotline.Core.Backends.Agy;
using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Backends.Agy;

public class AgyTurnParserTests
{
    // Shapes recorded from agy 1.2.14 on 2026-10-02.
    private const string Init = """{"event":"init","conversation_id":"c","init":{"cwd":"C:\\w","tools":["view_file"]}}""";
    private static string UserStep() => """{"event":"step_update","step_update":{"conversation_id":"c","step_index":0,"state":"DONE","step_type":"user_input"}}""";
    private static string Text(int step, string state, string delta) =>
        "{\"event\":\"step_update\",\"step_update\":{\"conversation_id\":\"c\",\"step_index\":" + step + ",\"state\":\"" + state
        + "\",\"step_type\":\"agent_response\",\"text_delta\":" + System.Text.Json.JsonSerializer.Serialize(delta) + "}}";
    private static string Tool(int step, string state) =>
        "{\"event\":\"step_update\",\"step_update\":{\"conversation_id\":\"c\",\"step_index\":" + step + ",\"state\":\"" + state
        + "\",\"step_type\":\"tool\",\"tool_name\":\"view_file\"}}";
    private static string Result(string status, string response, string? error = null, string? denied = null)
    {
        var json = "{\"event\":\"result\",\"result\":{\"conversation_id\":\"c\",\"status\":\"" + status + "\",\"response\":"
                   + System.Text.Json.JsonSerializer.Serialize(response);
        if (error is not null) json += ",\"error\":" + System.Text.Json.JsonSerializer.Serialize(error);
        if (denied is not null) json += ",\"denied_actions\":[{\"action\":\"" + denied + "\",\"display_name\":\"ViewFile\"}]";
        return json + ",\"usage\":{\"input_tokens\":1}}}";
    }

    private static List<ChatDelta> FeedAll(AgyTurnParser p, params string[] lines) => lines.SelectMany(p.Feed).ToList();

    [Fact]
    public void Streams_text_deltas_and_completes()
    {
        var p = new AgyTurnParser();
        var d = FeedAll(p, Init, UserStep(), Text(1, "ACTIVE", "Hel"), Text(1, "DONE", "lo\n"), Result("SUCCESS", "Hello\n"));
        Assert.Equal(["Hel", "lo\n"], d.Select(x => x.Text));
        Assert.All(d, x => Assert.False(x.ResetBefore));
        Assert.True(p.Completed);
        Assert.Null(p.Error);
    }

    [Fact]
    public void New_response_step_restarts_answer()
    {
        var p = new AgyTurnParser();
        var d = FeedAll(p, Text(1, "DONE", "draft"), Tool(2, "DONE"), Text(3, "ACTIVE", "final"), Result("SUCCESS", "final"));
        Assert.Equal(new ChatDelta("final", ResetBefore: true), d[1]);
    }

    [Fact]
    public void Result_response_wins_when_streamed_text_differs()
    {
        var p = new AgyTurnParser();
        var d = FeedAll(p, Text(1, "DONE", "partial"), Result("SUCCESS", "The full answer\n"));
        Assert.Equal(new ChatDelta("The full answer\n", ResetBefore: true), d[^1]);
    }

    [Fact]
    public void Result_without_streamed_text_emits_response()
    {
        var p = new AgyTurnParser();
        Assert.Equal([new ChatDelta("7391\n")], FeedAll(p, Tool(1, "DONE"), Result("SUCCESS", "7391\n")));
    }

    [Fact]
    public void Error_result_sets_error()
    {
        var p = new AgyTurnParser();
        FeedAll(p, Result("ERROR", "", "stream input message is missing the \"event\" field"));
        Assert.True(p.Completed);
        Assert.Contains("missing the \"event\" field", p.Error);
    }

    [Fact]
    public void Denied_action_with_empty_response_is_an_error()
    {
        var p = new AgyTurnParser();
        FeedAll(p, Result("SUCCESS", "", denied: "read_file"));
        Assert.Contains("read_file", p.Error);
    }

    [Fact]
    public void Non_json_and_unknown_lines_are_ignored()
    {
        var p = new AgyTurnParser();
        Assert.Empty(FeedAll(p, "warning: something", "", """{"event":"heartbeat"}"""));
        Assert.False(p.Completed);
    }

    [Theory]
    [InlineData("""{"event":"result","result":null}""")]
    [InlineData("""{"event":5}""")]
    [InlineData("""{"event":"step_update","step_update":null}""")]
    [InlineData("""{"event":"step_update","step_update":{"step_type":"agent_response","text_delta":5}}""")]
    [InlineData("""{"event":"step_update","step_update":{"step_type":"agent_response","text_delta":"x","step_index":"one"}}""")]
    [InlineData("""{"event":"result","result":{"status":"SUCCESS","response":"","denied_actions":"no"}}""")]
    [InlineData("""{"event":"result","result":{"status":"SUCCESS","response":"","denied_actions":[5,null]}}""")]
    [InlineData("[1,2]")]
    public void The_agy_parser_skips_lines_with_unexpected_value_types(string line)
        => _ = new AgyTurnParser().Feed(line).ToList();

    [Fact]
    public void Denied_actions_of_odd_shape_still_end_the_turn_without_throwing()
    {
        var parser = new AgyTurnParser();
        _ = parser.Feed("""{"event":"result","result":{"status":"SUCCESS","response":"","denied_actions":[{"action":"rm"}]}}""").ToList();
        Assert.True(parser.Completed);
        Assert.Contains("rm", parser.Error);
    }

    [Theory]
    [InlineData("UNAUTHENTICATED: please sign in", BackendErrorKind.NotLoggedIn)]
    [InlineData("You are not logged in", BackendErrorKind.NotLoggedIn)]
    [InlineData("RESOURCE_EXHAUSTED: quota exceeded", BackendErrorKind.RateLimited)]
    [InlineData("workspace is not trusted", BackendErrorKind.NotConfigured)]
    [InlineData("agy wasn't allowed to: read_file", BackendErrorKind.Unsupported)]
    [InlineData("something else broke", BackendErrorKind.Failed)]
    public void Maps_error_text_to_kind(string error, BackendErrorKind kind)
        => Assert.Equal(kind, AgyErrors.Map(error).Kind);

    [Fact]
    public void Messages_are_actionable()
    {
        Assert.Contains("agy", AgyErrors.Map("not logged in").Message);
        Assert.Contains("something else broke", AgyErrors.Map("something else broke").Message);
    }
}
