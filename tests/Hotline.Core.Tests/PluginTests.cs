using System.Diagnostics;
using System.Text;
using Hotline.Core.Plugins;

namespace Hotline.Core.Tests;

/// <summary>Plugins: a folder with plugin.json, run once per request in a job of its own, answering one line of JSON.</summary>
public sealed class PluginTests : TempDirTest
{
    private string Plugins => Path.Combine(_dir, "plugins");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Plugin(string id, string manifest, params (string Name, string Text)[] files)
    {
        var folder = Path.Combine(Plugins, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plugin.json"), manifest);
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(folder, name), text);
        return folder;
    }

    private static PluginManifest Manifest(string folder) => PluginManifest.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json"))).Manifest!;

    /// <summary>A plugin that prints <paramref name="answer"/> (a file it types) without reading its input.</summary>
    private string Answering(string id, string answer, string capability = "meters") =>
        Plugin(id, $$"""{ "version": 1, "name": "Typed", "command": "cmd.exe", "args": ["/c", "type", "answer.json"], "provides": ["{{capability}}"] }""",
            ("answer.json", answer));

    private static Task<TextAnswer> AskForText(string folder) =>
        PluginHost.TextAsync(Manifest(folder), folder, TimeSpan.FromSeconds(30), Ct);

    private static string RepoFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "version.txt"))) dir = Path.GetDirectoryName(dir)!;
        return Path.Combine([dir, .. parts]);
    }

    [Fact]
    public void A_manifest_is_read_leniently_and_says_what_is_wrong()
    {
        var ok = PluginManifest.Parse("""{ "version": 1, "name": "Usage‮", "command": "powershell.exe", "args": ["-File", "u.ps1"], "provides": ["meters", "TEXT"], "refreshSeconds": 5 }""");
        Assert.Null(ok.Problem);
        Assert.Equal("Usage", ok.Manifest!.Name); // a direction override is no part of a name
        Assert.Equal(["-File", "u.ps1"], ok.Manifest.Args);
        Assert.True(ok.Manifest.Provides("meters"));
        Assert.True(ok.Manifest.Provides("text"));
        Assert.Equal(60, ok.Manifest.RefreshSeconds); // at least a minute

        foreach (var bad in new[]
        {
            """{ "version": 1, "name": "x" }""",                                             // no command
            """{ "version": 2, "name": "x", "command": "a.exe" }""",                         // a newer format
            """{ "version": 1, "command": "cmd.exe\" /c whoami \"" }""",                    // quotes to break out with
            """{ "version": 1, "command": "\\\\host\\share\\a.exe" }""",                     // a network share
            """{ "version": 1, "command": "a.exe", "args": ["one\u0000two"] }""",            // NUL cuts a command line
            "not json",
        })
            Assert.NotNull(PluginManifest.Parse(bad).Problem);
    }

    [Theory]
    [InlineData("[\"meters\", \"unknown\"]")]
    [InlineData("[\"text\", 1]")]
    [InlineData("\"text\"")]
    [InlineData("[\"meters\", \"text\", \"text\", \"text\", \"text\", \"text\", \"text\", \"text\", \"unknown\"]")]
    public void A_manifest_rejects_invalid_capabilities(string provides)
    {
        var (manifest, problem) = PluginManifest.Parse($$"""{ "version": 1, "command": "a.exe", "provides": {{provides}} }""");

        Assert.Null(manifest);
        Assert.Contains("provides", problem);
    }

    [Fact]
    public void Repeating_a_capability_does_not_hide_other_declarations()
    {
        var (manifest, problem) = PluginManifest.Parse("""
            { "version": 1, "command": "a.exe", "provides": ["meters", "METERS", "meters", "meters", "meters", "meters", "meters", "meters", "text"] }
            """);

        Assert.Null(problem);
        Assert.Equal(["meters", "text"], manifest!.ProvidesList);
    }

    [Fact]
    public void Only_enabled_plugins_with_plain_ids_are_found()
    {
        Plugin("hello", """{ "version": 1, "name": "Hello", "command": "cmd.exe" }""");
        Plugin("other", """{ "version": 1, "name": "Other", "command": "cmd.exe" }""");
        Plugin("broken", "{");
        // Real plugin.json files outside the plugins folder that an id must never reach.
        Directory.CreateDirectory(Path.Combine(_dir, "escape"));
        File.WriteAllText(Path.Combine(_dir, "escape", "plugin.json"), """{ "version": 1, "command": "cmd.exe" }""");
        File.WriteAllText(Path.Combine(_dir, "plugin.json"), """{ "version": 1, "command": "cmd.exe" }""");

        var found = PluginCatalog.Find(Plugins, ["hello", "broken", "missing", "..\\escape", "..", "NUL", "hello.", "a/b"]);

        Assert.Equal(["broken", "hello"], found.Select(p => p.Id).Order());
        Assert.NotNull(found.Single(p => p.Id == "broken").Problem);
        Assert.Equal("Hello", found.Single(p => p.Id == "hello").Manifest!.Name);
        Assert.Empty(PluginCatalog.Find(Plugins, null)); // "enabled": null
    }

    [Fact]
    public void A_huge_plugin_json_is_not_read()
    {
        Plugin("big", "{ \"version\": 1, \"command\": \"cmd.exe\", \"name\": \"" + new string('x', PluginCatalog.MaxManifestBytes) + "\" }");
        Assert.NotNull(Assert.Single(PluginCatalog.Find(Plugins, ["big"])).Problem);
    }

    [Fact]
    public async Task The_hello_sample_answers_with_one_meter()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = RepoFile("samples", "plugins", "hello");
        var answer = await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(30), Ct);

        Assert.Null(answer.Problem);
        var meter = Assert.Single(answer.Meters);
        Assert.Equal("Hello", meter.Label);
        Assert.Equal(0.5, meter.Fraction);
    }

    [Fact]
    public async Task The_hello_sample_answers_a_version_one_text_request()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = RepoFile("samples", "plugins", "hello");

        var result = Assert.IsType<TextAnswer.Success>(await AskForText(folder));

        Assert.Equal("Hello", result.Title);
        Assert.Equal("Hello from a Hotline plugin.\nThis is the second line.", result.Text);
    }

    [Fact]
    public async Task Service_status_sample_uses_the_rollup_and_incident_name_without_network()
    {
        if (!OperatingSystem.IsWindows()) return;
        var samples = RepoFile("samples", "plugins");
        PluginSamples.Install(samples, Plugins, "service-status");
        var folder = Path.Combine(Plugins, "service-status");
        File.WriteAllText(Path.Combine(folder, "mock.ps1"), """
            function Invoke-RestMethod($Uri, $TimeoutSec, $MaximumRedirection) {
                switch -Exact ($Uri) {
                    'https://status.claude.com/api/v2/status.json' {
                        @{ status = @{ indicator = 'none'; description = 'All Systems Operational' } }
                    }
                    'https://status.openai.com/api/v2/status.json' {
                        @{ status = @{ indicator = 'major'; description = 'Service degraded' } }
                    }
                    'https://status.openai.com/api/v2/incidents/unresolved.json' {
                        @{ incidents = @(@{ name = 'Elevated error rates' }) }
                    }
                    default { throw 'unavailable' }
                }
            }
            & (Join-Path $PSScriptRoot 'status.ps1')
            """);
        var manifest = Manifest(folder);
        var answer = await PluginHost.MetersAsync(manifest with { Args = [.. manifest.Args.SkipLast(1), "mock.ps1"] },
            folder, TimeSpan.FromSeconds(15), Ct);

        Assert.Null(answer.Problem);
        Assert.Collection(answer.Meters,
            meter => Assert.Equal(new("Claude", null, "All Systems Operational", null), meter),
            meter => Assert.Equal(new("OpenAI", 0.67, "Elevated error rates", null), meter),
            meter => Assert.Equal(new("GitHub", null, "Status unavailable", null), meter));
        Assert.True(File.Exists(Path.Combine(folder, "README.md")));
        Assert.DoesNotContain("service-status", PluginSamples.Plan(samples, Plugins));
        Assert.Throws<IOException>(() => PluginSamples.Install(samples, Plugins, "service-status"));
        Assert.True(File.Exists(Path.Combine(folder, "mock.ps1")));
        Assert.Single(Directory.GetDirectories(Plugins));
    }

    [Fact]
    public async Task A_text_answer_keeps_line_breaks_and_spacing_after_cleaning()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Answering("multiline", """
            {"title":"\u001b[31mA\u202e\t title\r\n here","text":"\n  A\u001b[31mB\u001b[0m\u202e\t\u0000\r\n\r\nC\u009b32mD\u001b]0;hidden\u0007\rE\udb40\udc01\n"}
            """, "text");

        var result = Assert.IsType<TextAnswer.Success>(await AskForText(folder));

        Assert.Equal("A title here", result.Title);
        Assert.Equal("\n  AB\n\nCD\nE\n", result.Text);
    }

    [Fact]
    public async Task Title_and_body_are_capped_without_splitting_unicode()
    {
        if (!OperatingSystem.IsWindows()) return;
        var title = new string('t', 58);
        var body = new string('é', 24 * 1024 - 2); // 48 KB minus the four bytes of one emoji
        var fullBody = body + "😀";
        var exact = Answering("exact", $$"""{"title":"{{title}}😀","text":"{{fullBody}}"}""", "text");
        var over = Answering("over", $$"""{"title":"{{title}}😀x","text":"{{fullBody}}x"}""", "text");

        var unchanged = Assert.IsType<TextAnswer.Success>(await AskForText(exact));
        Assert.Equal(title + "😀", unchanged.Title);
        Assert.Equal(fullBody, unchanged.Text);
        Assert.Equal(48 * 1024, Encoding.UTF8.GetByteCount(unchanged.Text));

        var truncated = Assert.IsType<TextAnswer.Success>(await AskForText(over));
        Assert.Equal(title + "…", truncated.Title);
        Assert.Equal(body + "…", truncated.Text);
        Assert.True(Encoding.UTF8.GetByteCount(truncated.Text) <= 48 * 1024);
    }

    [Fact]
    public async Task An_oversized_text_answer_line_is_rejected()
    {
        if (!OperatingSystem.IsWindows()) return;
        var body = new string('x', 64 * 1024);
        var folder = Answering("oversized", $$"""{"title":"Large","text":"{{body}}"}""", "text");

        var failure = Assert.IsType<TextAnswer.Failure>(await AskForText(folder));

        Assert.Equal(PluginErrorKind.AnswerTooLong, failure.Error.Kind);
    }

    [Fact]
    public async Task Text_refuses_a_plugin_that_only_declares_meters()
    {
        var manifest = PluginManifest.Parse("""{"version":1,"command":"never-run.exe","provides":["meters"]}""").Manifest!;

        var failure = Assert.IsType<TextAnswer.Failure>(await PluginHost.TextAsync(manifest, _dir, TimeSpan.FromSeconds(30), Ct));

        Assert.Equal(PluginErrorKind.UnsupportedCapability, failure.Error.Kind);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("[]")]
    [InlineData("""{"meters":[]}""")]
    [InlineData("""{"title":"Name","text":1}""")]
    [InlineData("""{"title":"\u001b[0m","text":"Untitled"}""")]
    [InlineData("""{"title":"Bad Unicode","text":"\ud800"}""")]
    public async Task A_malformed_text_answer_is_a_typed_error(string reply)
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Answering("malformed", reply, "text");

        var failure = Assert.IsType<TextAnswer.Failure>(await AskForText(folder));

        Assert.Equal(PluginErrorKind.MalformedAnswer, failure.Error.Kind);
    }

    [Theory]
    [InlineData("""{"error":"\u001b[31mSign\u202e\nin\u001b[0m","title":"Ignore","text":"Ignore"}""", "Sign in")]
    [InlineData("""{"error":"\u001b[0m"}""", "the plugin reported an error")]
    public async Task A_plugin_reported_text_error_is_cleaned(string reply, string message)
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Answering("error", reply, "text");

        var failure = Assert.IsType<TextAnswer.Failure>(await AskForText(folder));

        Assert.Equal(PluginErrorKind.ReportedError, failure.Error.Kind);
        Assert.Equal(message, failure.Error.Message);
    }

    [Fact]
    public async Task A_silent_text_plugin_returns_a_timeout_error()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Plugin("silent-text", """{"version":1,"command":"powershell.exe","args":["-NoProfile","-Command","Start-Sleep 600"],"provides":["text"]}""");
        var watch = Stopwatch.StartNew();

        var failure = Assert.IsType<TextAnswer.Failure>(await PluginHost.TextAsync(Manifest(folder), folder, TimeSpan.FromSeconds(1), Ct));

        Assert.Equal(PluginErrorKind.TimedOut, failure.Error.Kind);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Text_times_out_when_a_helper_keeps_stdout_open_after_the_plugin_exits()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Plugin("silent-helper", """{"version":1,"command":"powershell.exe","args":["-NoProfile","-File","helper.ps1"],"provides":["text"]}""",
            ("helper.ps1", """
                Start-Process powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep 16' -NoNewWindow
                Set-Content helper.started 'yes'
                """));
        var watch = Stopwatch.StartNew();

        var failure = Assert.IsType<TextAnswer.Failure>(await PluginHost.TextAsync(Manifest(folder), folder, TimeSpan.FromSeconds(5), Ct));

        Assert.True(File.Exists(Path.Combine(folder, "helper.started")));
        Assert.Equal(PluginErrorKind.TimedOut, failure.Error.Kind);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Untrusted_answers_are_cleaned_and_capped()
    {
        if (!OperatingSystem.IsWindows()) return;
        var many = string.Join(",", Enumerable.Range(0, 40).Select(i => $$"""{"label":"m{{i}}","fraction":{{i}}}"""));
        var folder = Answering("noisy", $$"""{"meters":[{"label":"\u001b[31mRed‮\tlabel","fraction":7,"detail":"ok"},{"label":"\u001b[0m"},{{many}}]}""");

        var answer = await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(PluginHost.MaxMeters, answer.Meters.Count);
        Assert.Equal("Red label", answer.Meters[0].Label); // escape codes, the direction override and the tab are gone
        Assert.Equal(1.0, answer.Meters[0].Fraction);      // clamped to 0–1
        Assert.Equal("m0", answer.Meters[1].Label);         // a label of escape codes alone was dropped
    }

    [Fact]
    public async Task An_error_answer_and_repeated_keys_are_problems_or_answers_never_exceptions()
    {
        if (!OperatingSystem.IsWindows()) return;
        var failing = Answering("failing", """{"error":"not signed in"}""");
        Assert.Equal("not signed in", (await PluginHost.MetersAsync(Manifest(failing), failing, TimeSpan.FromSeconds(30), Ct)).Problem);

        var repeated = Answering("repeated", """{"meters":[{"label":"a","label":"b"}],"meters":[]}""");
        var answer = await PluginHost.MetersAsync(Manifest(repeated), repeated, TimeSpan.FromSeconds(30), Ct);
        Assert.Null(answer.Problem);
    }

    [Fact]
    public async Task A_plugin_that_answers_without_reading_the_request_still_counts()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Answering("quick", """{"meters":[{"label":"Fast","fraction":0.25}]}""");
        for (var i = 0; i < 5; i++) // it often exits before the request is written: a closed input is no failure
            Assert.Equal("Fast", Assert.Single((await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(30), Ct)).Meters).Label);
    }

    [Fact]
    public async Task A_silent_plugin_is_stopped_at_the_timeout()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Plugin("silent", """{ "version": 1, "name": "Silent", "command": "powershell.exe", "args": ["-NoProfile", "-Command", "Start-Sleep 600"] }""");
        var watch = Stopwatch.StartNew();

        var answer = await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(3), Ct);

        Assert.Contains("did not answer", answer.Problem);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task What_a_plugin_starts_ends_with_its_request()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Plugin("helper", """{ "version": 1, "name": "Helper", "command": "powershell.exe", "args": ["-NoProfile", "-File", "helper.ps1"] }""",
            ("helper.ps1", """
                $p = Start-Process ping.exe -ArgumentList '-n','120','127.0.0.1' -NoNewWindow -PassThru -RedirectStandardOutput NUL
                [Console]::Out.WriteLine('{"meters":[{"label":"' + $p.Id + '"}]}')
                """));

        var answer = await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(30), Ct);

        var helperId = int.Parse(Assert.Single(answer.Meters).Label); // it started (its id came back)
        try
        {
            using var helper = Process.GetProcessById(helperId);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await helper.WaitForExitAsync(cts.Token); // the request's job is closed: the helper goes
        }
        catch (ArgumentException) { } // already gone
    }

    [Fact]
    public async Task A_flood_on_stderr_does_not_stall_the_answer()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Plugin("loud", """{ "version": 1, "name": "Loud", "command": "powershell.exe", "args": ["-NoProfile", "-File", "loud.ps1"] }""",
            ("loud.ps1", """
                [Console]::Error.Write('x' * 300000)
                [Console]::Out.WriteLine('{"meters":[{"label":"Done"}]}')
                """));
        Assert.Equal("Done", Assert.Single((await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(30), Ct)).Meters).Label);
    }

    [Fact]
    public async Task Failures_are_problems_and_only_the_callers_cancel_throws()
    {
        if (!OperatingSystem.IsWindows()) return;
        var exits = Plugin("exits", """{ "version": 1, "name": "Exits", "command": "cmd.exe", "args": ["/c", "exit", "3"] }""");
        var missing = Plugin("missing", """{ "version": 1, "name": "Missing", "command": "no-such-plugin-program.exe" }""");
        var batch = Plugin("batch", """{ "version": 1, "name": "Batch", "command": "run.cmd", "args": ["a & calc"] }""", ("run.cmd", "@echo {}"));

        Assert.Contains("exit 3", (await PluginHost.MetersAsync(Manifest(exits), exits, TimeSpan.FromSeconds(30), Ct)).Problem);
        Assert.Contains("not found", (await PluginHost.MetersAsync(Manifest(missing), missing, TimeSpan.FromSeconds(30), Ct)).Problem);
        Assert.Contains("batch file", (await PluginHost.MetersAsync(Manifest(batch), batch, TimeSpan.FromSeconds(30), Ct)).Problem);

        var slow = Plugin("slow", """{ "version": 1, "name": "Slow", "command": "powershell.exe", "args": ["-NoProfile", "-Command", "Start-Sleep 600"] }""");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PluginHost.MetersAsync(Manifest(slow), slow, TimeSpan.FromSeconds(60), cancel.Token));
    }
}
