using System.Text;
using System.Text.Json;
using Hotline.Core.Chat;
using Hotline.Core.Cli;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests;

public sealed class AskRunnerTests
{
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();
    private readonly ChatSettings _settings = new()
    {
        DefaultBackend = "local-id",
        Connections = [new() { Id = "local-id", Name = "Local model", Model = "saved-model", Type = BackendType.Local }],
    };

    [Fact]
    public async Task Streams_each_delta_before_the_backend_finishes_and_sends_status_to_stderr()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend(new("one"), ChatDelta.StatusNote("retrying"), new(" two")) { Gate = gate };

        var run = RunAsync(backend, ["ask", "question"]);
        Assert.Equal("one", _output.ToString());
        Assert.False(run.IsCompleted);
        gate.SetResult();

        Assert.Equal(0, await run);
        Assert.Equal("one two", _output.ToString());
        Assert.Contains("retrying", _error.ToString());
        var message = Assert.Single(Assert.Single(backend.Calls));
        Assert.Equal(ChatRole.User, message.Role);
        Assert.Equal("question", message.Text);
        Assert.Empty(message.Attachments);
    }

    [Fact]
    public async Task Attaches_redirected_stdin_without_trimming_and_leaves_the_prompt_separate()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        Assert.Equal(0, await RunAsync(backend, ["ask", "review this"], new StringReader("  hello\r\n")));

        var message = Assert.Single(Assert.Single(backend.Calls));
        Assert.Equal("review this", message.Text);
        var attachment = Assert.Single(message.Attachments);
        Assert.Equal("stdin.txt", attachment.Name);
        Assert.Equal(AttachmentKind.Text, attachment.Kind);
        Assert.Equal("  hello\r\n", attachment.AsText());
    }

    [Fact]
    public async Task Caps_stdin_by_utf8_bytes_at_a_character_boundary_and_warns()
    {
        var limit = (int)new AttachmentLimits().MaxTextBytes;
        var prefix = new string('a', limit - 3);
        var backend = new FakeBackend(new ChatDelta("answer"));

        Assert.Equal(0, await RunAsync(backend, ["ask", "question"], new StringReader(prefix + "😀more")));
        var attachment = Assert.Single(Assert.Single(Assert.Single(backend.Calls)).Attachments);
        Assert.Equal(prefix, attachment.AsText());
        Assert.Equal(limit - 3, attachment.Data.Length);
        Assert.Contains("truncated", _error.ToString());
    }

    [Fact]
    public async Task Accepts_stdin_at_the_limit_without_warning()
    {
        var limit = (int)new AttachmentLimits().MaxTextBytes;
        var backend = new FakeBackend(new ChatDelta("answer"));

        Assert.Equal(0, await RunAsync(backend, ["ask", "question"], new StringReader(new string('é', limit / 2))));
        var attachment = Assert.Single(Assert.Single(Assert.Single(backend.Calls)).Attachments);
        Assert.Equal(limit, attachment.Data.Length);
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public async Task Attaches_a_local_utf8_file_followed_by_stdin()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "change é", Encoding.UTF8);
            var backend = new FakeBackend(new ChatDelta("answer"));
            Assert.Equal(0, await RunAsync(backend, ["ask", "--file", path, "question"], new StringReader("piped")));

            var attachments = Assert.Single(Assert.Single(backend.Calls)).Attachments;
            Assert.Equal([Path.GetFileName(path), "stdin.txt"], attachments.Select(a => a.Name));
            Assert.Equal("change é", attachments[0].AsText().TrimStart('\uFEFF'));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Rejects_share_paths_without_sending_a_turn()
    {
        var backend = new FakeBackend(new ChatDelta("answer"));
        Assert.Equal(1, await RunAsync(backend, ["ask", "--file", @"\\server\share\input.txt", "question"]));
        Assert.Empty(backend.Calls);
        Assert.Contains("local path", _error.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejects_oversized_or_invalid_utf8_files(bool oversized)
    {
        var path = Path.GetTempFileName();
        try
        {
            byte[] bytes = oversized ? new byte[(int)new AttachmentLimits().MaxTextBytes + 1] : [0xff];
            File.WriteAllBytes(path, bytes);
            var backend = new FakeBackend(new ChatDelta("answer"));
            Assert.Equal(1, await RunAsync(backend, ["ask", "--file", path, "question"]));
            Assert.Empty(backend.Calls);
            Assert.Empty(_output.ToString());
            Assert.Contains(Path.GetFileName(path), _error.ToString());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Json_is_one_document_with_the_effective_connection_model_and_answer()
    {
        _settings.Connections.Add(new() { Id = "other", Name = "Other", Type = BackendType.Local });
        _settings.DefaultBackend = "other";
        ConnectionProfile? profile = null;
        var backend = new FakeBackend(new("old"), new("new\n", ResetBefore: true), new("\"answer\""));

        var runner = new AskRunner(p => { profile = p; return backend; });
        Assert.Equal(0, await runner.RunAsync(Parse("ask", "--connection", "lOcAl MoDeL", "--model", "override", "--json", "question"),
            _settings, null, _output, _error, TestContext.Current.CancellationToken));

        using var json = JsonDocument.Parse(_output.ToString());
        var root = json.RootElement;
        Assert.Equal(["connection", "model", "answer"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Local model", root.GetProperty("connection").GetString());
        Assert.Equal("override", root.GetProperty("model").GetString());
        Assert.Equal("new\n\"answer\"", root.GetProperty("answer").GetString());
        Assert.Equal("local-id", profile?.Id);
        Assert.Equal("override", profile?.Model);
        Assert.Equal("saved-model", _settings.Connections[0].Model);
    }

    [Fact]
    public async Task Json_uses_null_for_an_unspecified_model()
    {
        _settings.Connections[0].Model = " ";
        var backend = new FakeBackend(new ChatDelta("answer"));
        Assert.Equal(0, await RunAsync(backend, ["ask", "--json", "question"]));
        using var json = JsonDocument.Parse(_output.ToString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("model").ValueKind);
    }

    [Fact]
    public async Task No_stream_waits_for_completion_and_drops_replaced_text()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend(new("old"), new("new", ResetBefore: true)) { Gate = gate };

        var run = RunAsync(backend, ["ask", "--no-stream", "question"]);
        Assert.Empty(_output.ToString());
        Assert.False(run.IsCompleted);
        gate.SetResult();

        Assert.Equal(0, await run);
        Assert.Equal("new", _output.ToString());
    }

    [Fact]
    public async Task A_stream_reset_cannot_append_a_second_answer_to_stdout()
    {
        var backend = new FakeBackend(new("old"), new("new", ResetBefore: true));
        Assert.Equal(1, await RunAsync(backend, ["ask", "question"]));
        Assert.Equal("old", _output.ToString());
        Assert.Contains("--no-stream", _error.ToString());
    }

    [Fact]
    public async Task Unknown_connection_is_usage_even_when_a_default_exists()
    {
        var runner = new AskRunner(_ => throw new InvalidOperationException("must not create a backend"));
        Assert.Equal(2, await runner.RunAsync(Parse("ask", "--connection", "missing", "question"), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Empty(_output.ToString());
        Assert.Contains("Unknown connection", _error.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("stale-id")]
    public async Task No_default_does_not_send_to_another_configured_connection(string defaultId)
    {
        _settings.DefaultBackend = defaultId;
        var runner = new AskRunner(_ => throw new InvalidOperationException("must not create a backend"));
        Assert.Equal(4, await runner.RunAsync(Parse("ask", "question"), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Empty(_output.ToString());
        Assert.Contains("No connection", _error.ToString());
    }

    [Fact]
    public async Task An_empty_list_returns_no_connection()
    {
        _settings.Connections.Clear();
        var runner = new AskRunner(_ => throw new InvalidOperationException("must not create a backend"));
        Assert.Equal(4, await runner.RunAsync(Parse("ask", "question"), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Empty(_output.ToString());
    }

    [Theory]
    [InlineData(BackendType.ClaudeCode)]
    [InlineData(BackendType.Codex)]
    [InlineData(BackendType.Antigravity)]
    public async Task Cli_profiles_are_rejected_before_invoking_the_factory(BackendType type)
    {
        _settings.Connections[0].Type = type;
        _settings.Connections[0].ApproveAllTools = true;
        var runner = new AskRunner(_ => throw new InvalidOperationException("must not create a backend"));
        Assert.Equal(1, await runner.RunAsync(Parse("ask", "question"), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Contains("API or local", _error.ToString());
    }

    [Fact]
    public async Task Rejects_non_loopback_http_even_for_an_optional_key()
    {
        _settings.Connections[0].Endpoint = "http://example.test/v1";
        var runner = new AskRunner(_ => throw new InvalidOperationException("must not create a backend"));
        Assert.Equal(1, await runner.RunAsync(Parse("ask", "question"), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Contains("HTTPS or loopback", _error.ToString());
    }

    [Fact]
    public async Task Turns_off_tool_inheritance_without_changing_the_snapshot()
    {
        _settings.Connections[0].Tools = ToolMode.Inherit;
        _settings.Connections[0].ApproveAllTools = true;
        ConnectionProfile? profile = null;
        var runner = new AskRunner(p => { profile = p; return new FakeBackend(new ChatDelta("answer")); });

        Assert.Equal(0, await runner.RunAsync(Parse("ask", "question"), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Equal(ToolMode.ChatOnly, profile?.Tools);
        Assert.False(profile?.ApproveAllTools);
        Assert.Equal(ToolMode.Inherit, _settings.Connections[0].Tools);
        Assert.True(_settings.Connections[0].ApproveAllTools);
    }

    [Fact]
    public async Task Cancellation_returns_three_and_leaves_buffered_stdout_empty()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var backend = new FakeBackend(new ChatDelta("partial")) { Gate = new TaskCompletionSource() };
        var run = new AskRunner(_ => backend).RunAsync(Parse("ask", "--json", "question"), _settings, null, _output, _error, cancellation.Token);
        Assert.False(run.IsCompleted);
        cancellation.Cancel();

        Assert.Equal(3, await run);
        Assert.Empty(_output.ToString());
        Assert.Contains("Cancelled", _error.ToString());
    }

    [Fact]
    public async Task Backend_error_returns_one_and_stays_on_stderr()
    {
        var backend = new FakeBackend(new ChatDelta("partial")) { Throw = new BackendException(BackendErrorKind.ServerDown, "backend is down") };
        Assert.Equal(1, await RunAsync(backend, ["ask", "--json", "question"]));
        Assert.Empty(_output.ToString());
        Assert.Contains("backend is down", _error.ToString());
    }

    [Fact]
    public async Task Terminal_control_characters_are_not_written_to_stdout()
    {
        var backend = new FakeBackend(new ChatDelta("one\u001b"), new ChatDelta("[2J\u009b\r\ntwo\tend"));
        Assert.Equal(0, await RunAsync(backend, ["ask", "question"]));
        Assert.Equal("one[2J\ntwo\tend", _output.ToString());
    }

    private Task<int> RunAsync(FakeBackend backend, string[] args, TextReader? stdin = null) =>
        new AskRunner(_ => backend).RunAsync(Parse(args), _settings, stdin, _output, _error, TestContext.Current.CancellationToken);

    private static AskArguments Parse(params string[] args) => Assert.IsType<AskArguments>(AskArguments.Parse(args).Arguments);
}
