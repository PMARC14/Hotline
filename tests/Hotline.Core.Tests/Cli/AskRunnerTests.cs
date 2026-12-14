using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Text;
using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Cli;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Cli;

public sealed class AskRunnerTests : TempDirTest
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
        using var output = new SignallingWriter();

        var run = new AskRunner(_ => backend).RunAsync(Parse("ask", "question"), _settings, null, output, _error,
            TestContext.Current.CancellationToken);
        await output.Written.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("one", output.ToString());
        Assert.False(run.IsCompleted);
        gate.SetResult();

        Assert.Equal(0, await run);
        Assert.Equal("one two", output.ToString());
        Assert.Contains("retrying", _error.ToString());
        var message = Assert.Single(Assert.Single(backend.Calls));
        Assert.Equal(ChatRole.User, message.Role);
        Assert.Equal("question", message.Text);
        Assert.Empty(message.Attachments);
    }

    [Fact]
    public async Task Attaches_a_pdf_file_whole_and_refuses_it_on_a_backend_without_pdf_support()
    {
        var path = Path.Combine(Directory.CreateDirectory(_dir).FullName, "plan.pdf");
        var data = new byte[300 * 1024]; // larger than the text limit
        "%PDF-1.7"u8.CopyTo(data);
        File.WriteAllBytes(path, data);
        var backend = new FakeBackend(new ChatDelta("answer")) { Capabilities = new(true, true, Documents: true) };
        Assert.Equal(0, await RunAsync(backend, ["ask", "--file", path, "summarize"]));
        var attachment = Assert.Single(Assert.Single(Assert.Single(backend.Calls)).Attachments);
        Assert.Equal(AttachmentKind.Document, attachment.Kind);
        Assert.Equal(data, attachment.Data);

        var local = new FakeBackend(new ChatDelta("answer")) { Capabilities = new(true, true, Documents: false) };
        Assert.Equal(1, await RunAsync(local, ["ask", "--file", path, "summarize"]));
        Assert.Empty(local.Calls);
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
    public async Task Rejects_file_links_and_directory_junctions_before_creating_a_backend(bool junction)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows attachment path policy");
        var target = Directory.CreateDirectory(Path.Combine(_dir, "target")).FullName;
        var file = Path.Combine(target, "input.txt");
        File.WriteAllText(file, "local test");
        var link = Path.Combine(_dir, junction ? "linked-dir" : "linked.txt");
        if (junction)
        {
            using var mklink = ProcessLaunches.Start(new ProcessStartInfo("cmd.exe", "/d /c mklink /J linked-dir target")
            {
                WorkingDirectory = _dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            });
            Assert.NotNull(mklink);
            await mklink.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, mklink.ExitCode);
        }
        else
        {
            try { File.CreateSymbolicLink(link, file); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 1314)
            { Assert.Skip("Creating file symlinks requires Developer Mode or symlink privilege."); }
        }
        try
        {
            var backendCalls = 0;
            var runner = new AskRunner(_ => { backendCalls++; return new FakeBackend(new ChatDelta("answer")); });
            var input = junction ? Path.Combine(link, "input.txt") : link;
            var exit = await runner.RunAsync(Parse("ask", "--file", input, "question"), _settings, null, _output, _error,
                TestContext.Current.CancellationToken);
            Assert.Equal(1, exit);
            Assert.Equal(0, backendCalls);
            Assert.Empty(_output.ToString());
            Assert.Contains("local path", _error.ToString());
        }
        finally
        {
            if (junction) Directory.Delete(link);
            else File.Delete(link);
        }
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
    public async Task Rejects_a_malformed_saved_endpoint_before_creating_a_backend()
    {
        var store = new SettingsStore(_dir);
        Directory.CreateDirectory(store.ConnectionsDirectory);
        File.WriteAllText(store.FilePath, """{"version":1,"chat":{"defaultConnection":"private"}}""");
        File.WriteAllText(store.ConnectionPath("private"),
            """{"version":1,"type":"openAiCompatible","name":"Private","model":"saved","endpoint":42}""");
        var chat = store.Load().Chat;
        Assert.Null(store.SettingsError);
        Assert.Contains(store.SettingsProblems, problem => problem.Contains("endpoint", StringComparison.Ordinal));
        var factoryCalls = 0;
        var runner = new AskRunner(_ => { factoryCalls++; return new FakeBackend(new ChatDelta("answer")); });

        Assert.Equal(1, await runner.RunAsync(Parse("ask", "question"), chat, null, _output, _error,
            TestContext.Current.CancellationToken));
        Assert.Equal(0, factoryCalls);
        Assert.Empty(_output.ToString());
        Assert.Contains("endpoint", _error.ToString());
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

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("--no-stream", false)]
    [InlineData("--no-stream", true)]
    [InlineData("--json", false)]
    [InlineData("--json", true)]
    public async Task Empty_or_tool_only_api_streams_fail_without_writing_an_answer(string option, bool toolOnly)
    {
        _settings.Connections[0].Type = BackendType.OpenAiCompatible;
        string[] args = option.Length == 0 ? ["ask", "question"] : ["ask", option, "question"];
        const string tool = """
            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call-1","function":{"name":"unoffered","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}

            data: [DONE]

            """;
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("local-id"), "fake-key");
        using var http = new HttpClient(new SseReply(toolOnly ? tool : ""));
        var runner = new AskRunner(p => BackendFactory.Create(p, http, secrets, _ => "", new FileLog(null)));
        Assert.Equal(1, await runner.RunAsync(Parse(args), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Empty(_output.ToString());
        Assert.Contains("no answer", _error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("--no-stream", false)]
    [InlineData("--json", false)]
    [InlineData("", true)]
    public async Task Cancellation_returns_three_when_a_synchronized_stdout_pipe_stops_draining(string option, bool merged)
    {
        using var ct = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var name = $"hotline-test-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 4096);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.In);
        await Task.WhenAll(server.WaitForConnectionAsync(ct.Token), client.ConnectAsync(ct.Token));
        var writer = TextWriter.Synchronized(new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true });
        var error = merged
            ? TextWriter.Synchronized(new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
            : _error;
        var runner = new AskRunner(_ => new FakeBackend(new ChatDelta(new string('a', 1024 * 1024))));
        string[] args = option.Length == 0 ? ["ask", "question"] : ["ask", option, "question"];
        var run = Task.Run(() => runner.RunAsync(Parse(args), _settings, null, writer, error, ct.Token));
        try
        {
            // Read only the first byte to confirm the write reached the pipe. Keep the reader open without draining it.
            var token = TestContext.Current.CancellationToken;
            var firstByte = new byte[1];
            await client.ReadExactlyAsync(firstByte, token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(run.IsCompleted);
            _ = ct.CancelAsync();
            Assert.Equal(3, await run.WaitAsync(TimeSpan.FromSeconds(3), token));
            if (!merged) Assert.Contains("Cancelled", _error.ToString());
        }
        finally
        {
            client.Dispose();
            await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task A_missing_file_says_it_was_not_found()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows attachment path policy");
        var backend = new FakeBackend(new ChatDelta("answer"));
        var missing = Path.Combine(_dir, "missing.txt");
        Assert.Equal(1, await RunAsync(backend, ["ask", "--file", missing, "question"]));
        Assert.Empty(backend.Calls);
        Assert.Contains("not found", _error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unlinked", _error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("--json", false)]
    [InlineData("--no-stream", false)]
    [InlineData("", true)]
    [InlineData("--json", true)]
    [InlineData("--no-stream", true)]
    public async Task An_answer_cut_off_mid_stream_exits_one_and_publishes_nothing_in_buffered_modes(string option, bool gemini)
    {
        _settings.Connections[0].Type = gemini ? BackendType.Gemini : BackendType.OpenAiCompatible;
        string[] args = option.Length == 0 ? ["ask", "question"] : ["ask", option, "question"];
        var body = gemini
            ? "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"half\"}]}}]}\n\n"
            : "data: {\"choices\":[{\"delta\":{\"content\":\"half\"}}]}\n\n";
        var secrets = new InMemorySecretStore();
        secrets.Set(SecretKeys.ApiKey("local-id"), "fake-key");
        using var http = new HttpClient(new SseReply(body));
        var runner = new AskRunner(p => BackendFactory.Create(p, http, secrets, _ => "", new FileLog(null)));

        Assert.Equal(1, await runner.RunAsync(Parse(args), _settings, null, _output, _error, TestContext.Current.CancellationToken));
        Assert.Equal(option.Length == 0 ? "half" : "", _output.ToString());
        Assert.Contains("cut off", _error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_typed_cut_off_signal_fails_even_when_the_backend_words_it_differently()
    {
        var backend = new FakeBackend(new ChatDelta("half"), ChatDelta.CutOffNote("anything"));
        Assert.Equal(1, await RunAsync(backend, ["ask", "--json", "question"]));
        Assert.Empty(_output.ToString());
    }

    [Theory]
    [InlineData("error")]
    [InlineData("warning")]
    [InlineData("status")]
    public async Task Cancellation_returns_three_when_stderr_is_blocked(string kind)
    {
        using var ct = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var error = new BlockedWriter();
        FakeBackend backend = kind switch
        {
            "error" => new FakeBackend(new ChatDelta("a")) { Throw = new BackendException(BackendErrorKind.Failed, "backend failed") },
            "status" => new FakeBackend(ChatDelta.StatusNote("retrying"), new ChatDelta("a")),
            _ => new FakeBackend(new ChatDelta("a")),
        };
        TextReader? stdin = kind == "warning" ? new StringReader(new string('a', (int)new AttachmentLimits().MaxTextBytes + 10)) : null;
        try
        {
            var run = Task.Run(() => new AskRunner(_ => backend).RunAsync(Parse("ask", "question"), _settings, stdin, _output, error, ct.Token));
            await error.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(run.IsCompleted);
            _ = ct.CancelAsync();
            Assert.Equal(3, await run.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        }
        finally { error.Release(); }
    }

    [Fact]
    public async Task Abandoned_writes_after_cancellation_leave_no_unobserved_exceptions()
    {
        var unobserved = new System.Collections.Concurrent.ConcurrentQueue<AggregateException>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e) => unobserved.Enqueue(e.Exception);
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            using var writer = new BlockedWriter(failAfterRelease: true);
            await CancelWhileAWriteIsBlockedAsync(writer);

            // The blocked write now fails, as it does when the reader of a full pipe goes away; nobody awaits it any more.
            writer.Release();
            for (var i = 0; i < 10; i++)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            // The event is process-wide: count only this runner's writes (their stack passes through AskOutput), not a task
            // another test running in parallel left unobserved (an MCP session's "server shut down" once failed this test).
            Assert.DoesNotContain(unobserved, e => e.Flatten().InnerExceptions.Any(i =>
                i is IOException or ObjectDisposedException && i.ToString().Contains("Hotline.Core.Cli.AskOutput", StringComparison.Ordinal)));
        }
        finally { TaskScheduler.UnobservedTaskException -= OnUnobserved; }
    }

    // A separate frame, so nothing in the test above keeps the abandoned write task alive for the collector.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private async Task CancelWhileAWriteIsBlockedAsync(BlockedWriter writer)
    {
        using var ct = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        // Stderr is separate: a later write to the same writer would await the failed one and so observe it anyway.
        var run = Task.Run(() => new AskRunner(_ => new FakeBackend(new ChatDelta("answer")))
            .RunAsync(Parse("ask", "question"), _settings, null, writer, new StringWriter(), ct.Token));
        await writer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _ = ct.CancelAsync();
        Assert.Equal(3, await run.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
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

    private sealed class SseReply(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") });
    }

    private sealed class BlockedWriter(bool failAfterRelease = false) : TextWriter
    {
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Encoding Encoding => Encoding.UTF8;
        public void Release() => _release.Set();

        // Like Console.Error on a full pipe: the call itself blocks the caller's thread.
        // With failAfterRelease, a released write fails like one on a pipe whose reader went away.
        private Task Block()
        {
            Entered.TrySetResult();
            _release.Wait();
            return failAfterRelease ? throw new IOException("The pipe has been ended.") : Task.CompletedTask;
        }
        public override void Write(char value) => Block();
        public override Task WriteAsync(string? value) => Block();
        public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) => Block();
        public override Task WriteLineAsync(string? value) => Block();
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) => Block();
        public override Task FlushAsync() => Block();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _release.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class SignallingWriter : StringWriter
    {
        public TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            Written.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
