using static Hotline.Core.Tests.TestStreams;
using static Hotline.Core.Tests.TestMsg;
using System.Text.Json;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends.ClaudeCode;

/// <summary>Claude Code CLI backend. Event shapes recorded from claude 2.1.287 (-p, stream-json, partial messages).</summary>
public sealed class ClaudeCodeTests : TempDirTest
{
    private readonly FakeLineProcessFactory _factory = new();

    private static string Delta(string text) =>
        "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":" + JsonSerializer.Serialize(text) + "}}}";
    private const string MessageStart = """{"type":"stream_event","event":{"type":"message_start","message":{"role":"assistant"}}}""";
    private const string Thinking = """{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"hmm"}}}""";
    private static string Result(string text, bool error = false, string subtype = "success") =>
        "{\"type\":\"result\",\"subtype\":\"" + subtype + "\",\"is_error\":" + (error ? "true" : "false") + ",\"result\":" + JsonSerializer.Serialize(text) + ",\"session_id\":\"s1\"}";

    private static IEnumerable<string> Answer(params string[] pieces) =>
        new[] { """{"type":"system","subtype":"init","session_id":"s1","tools":[]}""", MessageStart, Thinking }
            .Concat(pieces.Select(Delta))
            .Append($$$"""{"type":"assistant","message":{"content":[{"type":"text","text":{{{JsonSerializer.Serialize(string.Concat(pieces))}}}}]}}""")
            .Append(Result(string.Concat(pieces)));

    private ClaudeCodeBackend New(string? exe = @"C:\claude.exe", ConnectionProfile? profile = null, Func<ConnectionProfile, string>? prompt = null) =>
        new(profile ?? new ConnectionProfile { Id = "cc", Name = "Claude", Type = BackendType.ClaudeCode }, () => exe,
            _factory, new FileLog(Path.Combine(_dir, "h.log")), prompt ?? (_ => "SYSTEM"), Path.Combine(_dir, "home"));

    private static JsonElement Message(string line) => JsonDocument.Parse(line).RootElement.GetProperty("message");

    /// <summary>The content blocks of the n-th user message written to the fake process.</summary>
    private static JsonElement Content(FakeLineProcess p, int n) => Message(p.Written[n]).GetProperty("content");

    private static string Streamed(params string[] lines)
    {
        var parser = new ClaudeTurnParser();
        return string.Concat(lines.SelectMany(parser.Feed).Select(d => d.Text));
    }

    // ---- arguments ---------------------------------------------------------------------------

    [Fact]
    public void Chat_only_is_isolated_from_the_users_tools_hooks_and_mcp()
    {
        var args = ClaudeCodeProtocol.BuildArgs(new ConnectionProfile { Type = BackendType.ClaudeCode }, "Be brief.").ToList();
        Assert.Contains("-p", args);
        Assert.Equal("stream-json", args[args.IndexOf("--input-format") + 1]);
        Assert.Equal("stream-json", args[args.IndexOf("--output-format") + 1]);
        Assert.Contains("--include-partial-messages", args);
        Assert.Contains("--verbose", args);
        Assert.Equal("", args[args.IndexOf("--tools") + 1]);
        Assert.Equal("", args[args.IndexOf("--setting-sources") + 1]);
        Assert.Contains("--strict-mcp-config", args);
        Assert.Equal("none", args[args.IndexOf("--permission-prompts") + 1]);
        Assert.Equal("Be brief.", args[args.IndexOf("--append-system-prompt") + 1]);
        Assert.DoesNotContain("--bare", args); // --bare never reads the user's Claude login
        // Sessions are kept in claude by default and not when switched off.
        Assert.DoesNotContain("--no-session-persistence", args);
        Assert.Contains("--no-session-persistence", ClaudeCodeProtocol.BuildArgs(new ConnectionProfile { KeepCliSessions = false }, "x"));
    }

    [Fact]
    public void Inherit_mode_uses_the_users_setup_and_approve_all_only_there()
    {
        var inherit = ClaudeCodeProtocol.BuildArgs(new ConnectionProfile { Tools = ToolMode.Inherit, ApproveAllTools = true }, "x").ToList();
        Assert.DoesNotContain("--setting-sources", inherit);
        Assert.DoesNotContain("--tools", inherit);
        Assert.Contains("--dangerously-skip-permissions", inherit);
        Assert.DoesNotContain("--dangerously-skip-permissions", ClaudeCodeProtocol.BuildArgs(new ConnectionProfile { ApproveAllTools = true }, "x"));
    }

    [Theory]
    [InlineData("opus", "max", "opus", "max")]
    [InlineData("sonnet", "xhigh", "sonnet", "xhigh")]
    [InlineData(null, "bogus", null, null)]
    public void Model_and_effort(string? model, string? effort, string? expectedModel, string? expectedEffort)
    {
        var args = ClaudeCodeProtocol.BuildArgs(new ConnectionProfile { Model = model, Effort = effort }, "x").ToList();
        Assert.Equal(expectedModel, args.Contains("--model") ? args[args.IndexOf("--model") + 1] : null);
        Assert.Equal(expectedEffort, args.Contains("--effort") ? args[args.IndexOf("--effort") + 1] : null);
    }

    [Fact]
    public void Extra_args_cannot_smuggle_in_dangerous_flags()
        => Assert.DoesNotContain(ClaudeCodeProtocol.BuildArgs(new ConnectionProfile { ExtraArgs = Hotline.Core.Backends.CliArguments.SplitExtra("--dangerously-skip-permissions --allow-dangerously-skip-permissions --permission-mode bypassPermissions").ToList() }, "x"),
            a => a.Contains("dangerous", StringComparison.OrdinalIgnoreCase) || a == "bypassPermissions");

    [Fact]
    public void Locator_prefers_configured_then_native_install_then_path()
    {
        var files = new HashSet<string> { @"C:\Users\u\.local\bin\claude.exe", @"D:\tools\claude.exe" };
        Assert.Equal(@"D:\tools\claude.exe", ClaudeLocator.Find(@"D:\tools\claude.exe", files.Contains, @"C:\Users\u", null));
        Assert.Equal(@"C:\Users\u\.local\bin\claude.exe", ClaudeLocator.Find(null, files.Contains, @"C:\Users\u", @"D:\tools"));
        Assert.Equal(@"D:\tools\claude.exe", ClaudeLocator.Find(null, f => f == @"D:\tools\claude.exe", @"C:\Users\u", @"D:\tools"));
        Assert.Null(ClaudeLocator.Find(null, _ => false, @"C:\Users\u", @"D:\tools"));
    }

    // ---- stream parsing ----------------------------------------------------------------------

    [Fact]
    public void Text_deltas_stream_and_thinking_is_not_shown()
    {
        var parser = new ClaudeTurnParser();
        var text = string.Concat(Answer("Hel", "lo").SelectMany(parser.Feed).Select(d => d.Text));
        Assert.Equal("Hello", text);
        Assert.True(parser.Completed);
        Assert.Null(parser.Error);
    }

    [Fact]
    public void Multiple_assistant_messages_in_one_turn_are_separated()
    {
        Assert.Equal("Checking the folder.\n\nIt has 3 files.", Streamed(MessageStart, Delta("Checking the folder."), MessageStart, Delta("It has 3 files."), Result("It has 3 files.")));
    }

    [Fact]
    public void Without_partial_messages_the_assistant_text_is_used()
    {
        Assert.Equal("Red.", Streamed("""{"type":"assistant","message":{"content":[{"type":"thinking","thinking":""},{"type":"text","text":"Red."}]}}""", Result("Red.")));
    }

    [Fact]
    public void Error_results_are_reported()
    {
        var parser = new ClaudeTurnParser();
        _ = parser.Feed(Result("Invalid API key · Please run /login", error: true)).ToList();
        Assert.True(parser.Completed);
        Assert.Contains("/login", parser.Error);
        Assert.Equal(BackendErrorKind.NotLoggedIn, ClaudeErrors.Map(parser.Error!).Kind);
        Assert.Equal(BackendErrorKind.RateLimited, ClaudeErrors.Map("Claude AI usage limit reached|1759450000").Kind);
    }

    // ---- backend -----------------------------------------------------------------------------

    [Fact]
    public async Task Missing_cli_is_NotInstalled()
    {
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(New(exe: null).StreamAsync([U("1", "hi")], default)));
        Assert.Equal(BackendErrorKind.NotInstalled, ex.Kind);
    }

    [Fact]
    public async Task Streams_answer_and_keeps_one_process_across_turns()
    {
        _factory.Create = () => new FakeLineProcess { Respond = _ => Answer("Hi", "!") };
        var b = New();
        Assert.Equal("Hi!", await Collect(b.StreamAsync([U("1", "hello")], default)));
        Assert.Equal("Hi!", await Collect(b.StreamAsync([U("1", "hello"), A("2", "Hi!"), U("3", "again")], default)));
        var (_, _, cwd, proc) = Assert.Single(_factory.Started);
        Assert.Equal(Path.Combine(_dir, "home"), cwd); // chat only: no tools, run where `claude --resume` finds it
        Assert.Equal("again", Content(proc, 1)[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Images_are_sent_inline_as_base64_content_blocks()
    {
        _factory.Create = () => new FakeLineProcess { Respond = _ => Answer("Red.") };
        var img = new Attachment("a1", "shot.png", AttachmentKind.Image, "image/png", [1, 2, 3]);
        await Collect(New().StreamAsync([U("1", "colour?", img)], default));
        var content = Content(_factory.Started[0].Process, 0);
        var image = content.EnumerateArray().Single(c => c.GetProperty("type").GetString() == "image");
        Assert.Equal("image/png", image.GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3 }), image.GetProperty("source").GetProperty("data").GetString());
    }

    [Fact]
    public async Task Pdfs_are_sent_inline_as_base64_document_blocks()
    {
        // Chat only runs Claude Code with no tools (--tools ""), so a saved path could not be opened: the PDF goes inline.
        _factory.Create = () => new FakeLineProcess { Respond = _ => Answer("A plan.") };
        var pdf = new Attachment("d1", "plan.pdf", AttachmentKind.Document, "application/pdf", "%PDF-1.7"u8.ToArray());
        Assert.True(New().Capabilities.Documents);
        await Collect(New().StreamAsync([U("1", "summarize", pdf)], default));
        var content = Content(_factory.Started[0].Process, 0);
        var doc = content.EnumerateArray().Single(c => c.GetProperty("type").GetString() == "document");
        Assert.Equal("base64", doc.GetProperty("source").GetProperty("type").GetString());
        Assert.Equal("application/pdf", doc.GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal(Convert.ToBase64String("%PDF-1.7"u8.ToArray()), doc.GetProperty("source").GetProperty("data").GetString());
        Assert.Equal("plan.pdf", doc.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Restarted_session_replays_the_conversation_as_context()
    {
        _factory.Create = () => new FakeLineProcess { Respond = _ => Answer("ok") };
        var b = New();
        await Collect(b.StreamAsync([U("1", "first question"), A("2", "first answer"), U("3", "follow up")], default));
        var text = Content(_factory.Started[0].Process, 0)[0].GetProperty("text").GetString()!;
        Assert.Contains("first question", text);
        Assert.Contains("first answer", text);
        Assert.EndsWith("follow up", text);
    }

    [Fact]
    public async Task Changed_system_prompt_restarts_with_the_new_prompt()
    {
        var prompt = "one";
        _factory.Create = () => new FakeLineProcess { Respond = _ => Answer("ok") };
        var b = New(prompt: _ => prompt);
        await Collect(b.StreamAsync([U("1", "hi")], default));
        prompt = "two";
        await Collect(b.StreamAsync([U("1", "hi"), A("2", "ok"), U("3", "again")], default));
        Assert.Equal(2, _factory.Started.Count);
        var args = _factory.Started[1].Args.ToList();
        Assert.Equal("two", args[args.IndexOf("--append-system-prompt") + 1]);
    }

    [Fact]
    public async Task Inherit_mode_runs_in_the_working_folder()
    {
        var work = Directory.CreateDirectory(Path.Combine(_dir, "project")).FullName;
        _factory.Create = () => new FakeLineProcess { Respond = _ => Answer("ok") };
        await Collect(New(profile: new ConnectionProfile { Id = "cc", Name = "C", Type = BackendType.ClaudeCode, Tools = ToolMode.Inherit, WorkingDirectory = work })
            .StreamAsync([U("1", "list files")], default));
        Assert.Equal(work, _factory.Started[0].Cwd);
    }

    [Fact]
    public async Task Error_result_throws_mapped_error()
    {
        _factory.Create = () => new FakeLineProcess { Respond = _ => [Result("Claude AI usage limit reached", error: true)] };
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(New().StreamAsync([U("1", "hi")], default)));
        Assert.Equal(BackendErrorKind.RateLimited, ex.Kind);
    }

    [Fact]
    public async Task Process_exit_mid_turn_reports_stderr()
    {
        _factory.Create = () =>
        {
            var p = new FakeLineProcess { StandardErrorTail = "Error: not logged in. Run /login" };
            p.Respond = _ => { p.Exit(); return []; };
            return p;
        };
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(New().StreamAsync([U("1", "hi")], default)));
        Assert.Equal(BackendErrorKind.NotLoggedIn, ex.Kind);
    }

    [Fact]
    public async Task Oversized_command_is_rejected_before_start()
    {
        var b = New(prompt: _ => new string('x', 33_000));
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Equal(BackendErrorKind.NotConfigured, ex.Kind);
        Assert.Contains("Claude", ex.Message);
        Assert.Empty(_factory.Started);
    }

    [Fact]
    public async Task Win32_error_206_maps_to_failed_with_command_too_long()
    {
        _factory.Create = () => throw new System.ComponentModel.Win32Exception(206);
        var b = New();
        var ex = await Assert.ThrowsAsync<BackendException>(() => Collect(b.StreamAsync([U("1", "hi")], default)));
        Assert.Equal(BackendErrorKind.Failed, ex.Kind);
        Assert.Contains("Claude", ex.Message);
    }

    [Fact]
    public void Custom_args_replace_the_mode_flags_but_not_the_protocol_or_safety()
    {
        var args = ClaudeCodeProtocol.BuildArgs(new ConnectionProfile { Tools = ToolMode.Inherit, Args = ["--tools", "Read", "--mcp-config", @"C:\mcp.json", "--dangerously-skip-permissions"] }, "x").ToList();
        Assert.Equal("Read", args[args.IndexOf("--tools") + 1]);
        Assert.Contains(@"C:\mcp.json", args);
        Assert.DoesNotContain("--setting-sources", args);               // mode defaults replaced
        Assert.Contains("--include-partial-messages", args);            // protocol kept
        Assert.Equal("none", args[args.IndexOf("--permission-prompts") + 1]);
        Assert.DoesNotContain("--dangerously-skip-permissions", args);  // only via ApproveAllTools
    }
}
