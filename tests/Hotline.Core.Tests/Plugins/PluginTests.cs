using System.Collections;
using System.Diagnostics;
using System.Text;
using Hotline.Core.Plugins;
using Hotline.Core.Processes;

namespace Hotline.Core.Tests.Plugins;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_linked_plugins_root_or_ancestor_is_rejected_before_discovery(bool linkedAncestor)
    {
        if (!OperatingSystem.IsWindows()) return;
        Plugin("example", """{"version":1,"command":"tool.exe","provides":["text"]}""");
        var link = Path.Combine(_dir, "redirected");
        var target = linkedAncestor ? _dir : Plugins;
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            CreateNoWindow = true, RedirectStandardOutput = true,
        };
        foreach (var arg in new[] { "/d", "/c", "mklink", "/j", link, target }) psi.ArgumentList.Add(arg);
        using var mklink = ProcessLaunches.Start(psi)!;
        var output = await mklink.StandardOutput.ReadToEndAsync(Ct);
        await mklink.WaitForExitAsync(Ct);
        Assert.True(mklink.ExitCode == 0, output);
        try
        {
            var root = linkedAncestor ? Path.Combine(link, "plugins") : link;
            var installed = PluginCatalog.Installed(root);
            var found = PluginCatalog.Find(root, ["example"]);
            Assert.Empty(installed);
            Assert.Empty(found);
        }
        finally { Directory.Delete(link); }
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Service_status_sample_uses_the_rollup_and_incident_name_without_network(bool malformed)
    {
        if (!OperatingSystem.IsWindows()) return;
        var samples = RepoFile("samples", "plugins");
        PluginSamples.Install(samples, Plugins, "service-status");
        var folder = Path.Combine(Plugins, "service-status");
        var description = malformed ? "new string('X', 66000)" : "\"All Systems Operational\"";
        var incident = malformed ? """{"link":"not a name"}""" : "\"Elevated error rates\"";
        var github = malformed ? """return Reply("{\"status\":{\"description\":\"" + new string('X', 270000) + "\"}}");""" : "break;";
        File.WriteAllText(Path.Combine(folder, "mock.ps1"), $$$"""
            $ErrorActionPreference = 'Stop'
            Add-Type -ReferencedAssemblies 'System.Net.Http' -WarningAction SilentlyContinue -TypeDefinition @'
            using System.Net;
            using System.Net.Http;
            using System.Threading;
            using System.Threading.Tasks;
            public sealed class StatusHandler : HttpMessageHandler {
                private static Task<HttpResponseMessage> Reply(string json) {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
                }
                protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
                    switch (request.RequestUri.AbsoluteUri) {
                        case "https://status.claude.com/api/v2/status.json":
                            return Reply("{\"status\":{\"indicator\":\"none\",\"description\":\"" + {{{description}}} + "\"}}");
                        case "https://status.openai.com/api/v2/status.json":
                            return Reply(@"{""status"":{""indicator"":""major"",""description"":""Service degraded""}}");
                        case "https://status.openai.com/api/v2/incidents/unresolved.json":
                            return Reply("{\"incidents\":[{\"name\":" + "{{{incident.Replace("\"", "\\\"")}}}" + "}]}");
                        case "https://www.githubstatus.com/api/v2/status.json":
                            {{{github}}}
                    }
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                }
            }
            '@
            function New-Object($TypeName, $ArgumentList) {
                if ($TypeName -ne 'System.Net.Http.HttpClient') { throw "unexpected request" }
                $ArgumentList.Dispose()
                return [Net.Http.HttpClient]::new([StatusHandler]::new())
            }
            & (Join-Path $PSScriptRoot 'status.ps1')
            """);
        var manifest = Manifest(folder);
        var answer = await PluginHost.MetersAsync(manifest with { Args = [.. manifest.Args.SkipLast(1), "mock.ps1"] },
            folder, TimeSpan.FromSeconds(15), Ct);

        Assert.Null(answer.Problem);
        Assert.Collection(answer.Meters,
            meter => Assert.Equal(new("Claude", null, malformed ? new string('X', 160) : "All Systems Operational", null), meter),
            meter => Assert.Equal(new("OpenAI", 0.67, malformed ? "Service degraded" : "Elevated error rates", null), meter),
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

    [Theory]
    [InlineData("before\u0085after", "before\nafter")]
    [InlineData("before\u001b]0;hidden\npayload\u0007after", "beforeafter")]
    [InlineData("before\u0090hidden\r\npayload\u009cafter", "beforeafter")]
    [InlineData("before\u001b_hidden\rpayload\u001b\\after", "beforeafter")]
    [InlineData("before\u009dhidden\npayload", "before")]
    public void Multiline_text_keeps_line_breaks_only_outside_terminal_control_strings(string text, string clean) =>
        Assert.Equal(clean, PluginText.CleanMultiline(text, PluginHost.MaxTextBytes));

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

    [Theory]
    [InlineData('x', 64 * 1024)]
    [InlineData('\u754c', 30_000)]
    public async Task An_oversized_text_answer_line_is_rejected(char character, int count)
    {
        if (!OperatingSystem.IsWindows()) return;
        var body = new string(character, count);
        var folder = Answering("oversized", $$"""{"title":"Large","text":"{{body}}"}""", "text");

        var failure = Assert.IsType<TextAnswer.Failure>(await AskForText(folder));

        Assert.Equal(PluginErrorKind.AnswerTooLong, failure.Error.Kind);
    }

    [Fact]
    public async Task A_multibyte_answer_at_the_wire_limit_is_accepted()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string json = """{"title":"Hello","text":"World界"}""";
        var reply = json + new string(' ', 64 * 1024 - Encoding.UTF8.GetByteCount(json));
        Assert.Equal(64 * 1024, Encoding.UTF8.GetByteCount(reply));
        var folder = Answering("wire-limit", reply + "\r\nignored", "text");

        var result = Assert.IsType<TextAnswer.Success>(await AskForText(folder));

        Assert.Equal("World\u754c", result.Text);
    }

    [Fact]
    public async Task Text_refuses_a_plugin_that_only_declares_meters()
    {
        var manifest = PluginManifest.Parse("""{"version":1,"command":"never-run.exe","provides":["meters"]}""").Manifest!;

        var failure = Assert.IsType<TextAnswer.Failure>(await PluginHost.TextAsync(manifest, _dir, TimeSpan.FromSeconds(30), Ct));

        Assert.Equal(PluginErrorKind.UnsupportedCapability, failure.Error.Kind);
    }

    [Fact]
    public async Task Meters_refuses_a_plugin_that_only_declares_text()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Answering("text-only", """{"meters":[{"label":"Plugin ran"}]}""", "text");

        var answer = await PluginHost.MetersAsync(Manifest(folder), folder, PluginHost.MaxTimeout, Ct);

        Assert.Empty(answer.Meters);
        Assert.Contains("does not provide meters", answer.Problem);
    }

    [Fact]
    public async Task Meters_honors_precancellation_before_looking_up_the_command()
    {
        var manifest = PluginManifest.Parse("""{"version":1,"command":"never-run.exe","provides":["meters"]}""").Manifest!;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PluginHost.MetersAsync(manifest, _dir, PluginHost.MaxTimeout, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_junction_in_the_executable_or_working_directory_path_is_refused(bool redirectWorkingDirectory)
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Answering("junction", """{"title":"Plugin ran","text":"No junction was blocked"}""", "text");
        var real = Directory.CreateDirectory(Path.Combine(_dir, "target", "nested")).FullName;
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        File.Copy(cmd, Path.Combine(real, "tool.exe"));
        File.Copy(Path.Combine(folder, "answer.json"), Path.Combine(real, "answer.json"));
        var link = Path.Combine(_dir, "link");
        var psi = new ProcessStartInfo(cmd) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var arg in new[] { "/d", "/c", "mklink", "/j", link, Path.GetDirectoryName(real)! }) psi.ArgumentList.Add(arg);
        using var mklink = ProcessLaunches.Start(psi)!;
        var output = await mklink.StandardOutput.ReadToEndAsync(Ct);
        await mklink.WaitForExitAsync(Ct);
        Assert.True(mklink.ExitCode == 0, output);

        try
        {
            var redirectedFolder = Path.Combine(link, "nested");
            var manifest = Manifest(folder) with { Command = redirectWorkingDirectory ? cmd : Path.Combine(redirectedFolder, "tool.exe") };

            var failure = Assert.IsType<TextAnswer.Failure>(await PluginHost.TextAsync(
                manifest, redirectWorkingDirectory ? redirectedFolder : folder, PluginHost.MaxTimeout, Ct));

            Assert.Equal(PluginErrorKind.LaunchFailed, failure.Error.Kind);
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void A_meter_label_with_an_isolated_surrogate_is_a_plugin_error()
    {
        var answer = PluginHost.ParseMeters("""{"meters":[{"label":"\ud800"}]}""");

        Assert.Empty(answer.Meters);
        Assert.NotNull(answer.Problem);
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
    public async Task A_plugin_request_cannot_wait_longer_than_the_fifteen_second_limit()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Plugin("over-time-limit", """{"version":1,"command":"powershell.exe","args":["-NoProfile","-Command","Start-Sleep 600"],"provides":["text"]}""");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(19));

        var failure = Assert.IsType<TextAnswer.Failure>(await PluginHost.TextAsync(Manifest(folder), folder, TimeSpan.FromMinutes(1), cancel.Token));

        Assert.Equal(PluginErrorKind.TimedOut, failure.Error.Kind);
        Assert.Contains("15 s", failure.Error.Message);
    }

    [Fact]
    public async Task The_deadline_includes_process_setup()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Answering("slow-setup", """{"title":"Plugin ran","text":"Setup exceeded the deadline"}""", "text");
        var manifest = Manifest(folder);
        manifest = manifest with { Args = new SlowArguments(manifest.Args) };

        var failure = Assert.IsType<TextAnswer.Failure>(await PluginHost.TextAsync(manifest, folder, TimeSpan.FromSeconds(1), Ct));

        Assert.Equal(PluginErrorKind.TimedOut, failure.Error.Kind);
    }

    private sealed class SlowArguments(IReadOnlyList<string> args) : IReadOnlyList<string>
    {
        public int Count => args.Count;
        public string this[int index] => args[index];

        public IEnumerator<string> GetEnumerator()
        {
            Thread.Sleep(TimeSpan.FromSeconds(1.5));
            return args.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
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
        var folder = Plugin("silent", """{ "version": 1, "name": "Silent", "command": "powershell.exe", "args": ["-NoProfile", "-Command", "Start-Sleep 600"], "provides": ["meters"] }""");
        var watch = Stopwatch.StartNew();

        var answer = await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(3), Ct);

        Assert.Contains("did not answer", answer.Problem);
        Assert.DoesNotContain("Silent", answer.Problem); // the notice names the plugin itself
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task What_a_plugin_starts_ends_with_its_request()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Plugin("helper", """{ "version": 1, "name": "Helper", "command": "powershell.exe", "args": ["-NoProfile", "-File", "helper.ps1"], "provides": ["meters"] }""",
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
        // cmd.exe, not PowerShell: on a busy CI machine PowerShell alone can take longer to start than the 15 s limit.
        var folder = Plugin("loud", """{ "version": 1, "name": "Loud", "command": "cmd.exe", "args": ["/d", "/c", "type flood.txt 1>&2 & type answer.json"], "provides": ["meters"] }""",
            ("flood.txt", new string('x', 300_000)), ("answer.json", """{"meters":[{"label":"Done"}]}"""));

        var answer = await PluginHost.MetersAsync(Manifest(folder), folder, TimeSpan.FromSeconds(30), Ct);

        Assert.Null(answer.Problem);
        Assert.Equal("Done", Assert.Single(answer.Meters).Label);
    }

    [Fact]
    public async Task Failures_are_problems_and_only_the_callers_cancel_throws()
    {
        if (!OperatingSystem.IsWindows()) return;
        var exits = Plugin("exits", """{ "version": 1, "name": "Exits", "command": "cmd.exe", "args": ["/c", "exit", "3"], "provides": ["meters"] }""");
        var missing = Plugin("missing", """{ "version": 1, "name": "Missing", "command": "no-such-plugin-program.exe", "provides": ["meters"] }""");
        var batch = Plugin("batch", """{ "version": 1, "name": "Batch", "command": "run.cmd", "args": ["a & calc"], "provides": ["meters"] }""", ("run.cmd", "@echo {}"));

        Assert.Contains("exit 3", (await PluginHost.MetersAsync(Manifest(exits), exits, TimeSpan.FromSeconds(30), Ct)).Problem);
        Assert.Contains("not found", (await PluginHost.MetersAsync(Manifest(missing), missing, TimeSpan.FromSeconds(30), Ct)).Problem);
        Assert.Contains("batch file", (await PluginHost.MetersAsync(Manifest(batch), batch, TimeSpan.FromSeconds(30), Ct)).Problem);

        var slow = Plugin("slow", """{ "version": 1, "name": "Slow", "command": "powershell.exe", "args": ["-NoProfile", "-Command", "Start-Sleep 600"], "provides": ["meters"] }""");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PluginHost.MetersAsync(Manifest(slow), slow, TimeSpan.FromSeconds(60), cancel.Token));
    }
}
