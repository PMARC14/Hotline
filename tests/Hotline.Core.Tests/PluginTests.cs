using System.Diagnostics;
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
    private string Answering(string id, string answer) =>
        Plugin(id, """{ "version": 1, "name": "Typed", "command": "cmd.exe", "args": ["/c", "type", "answer.json"] }""", ("answer.json", answer));

    private static string RepoFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "version.txt"))) dir = Path.GetDirectoryName(dir)!;
        return Path.Combine([dir, .. parts]);
    }

    [Fact]
    public void A_manifest_is_read_leniently_and_says_what_is_wrong()
    {
        var ok = PluginManifest.Parse("""{ "version": 1, "name": "Usage‮", "command": "powershell.exe", "args": ["-File", "u.ps1"], "provides": ["meters"], "refreshSeconds": 5 }""");
        Assert.Null(ok.Problem);
        Assert.Equal("Usage", ok.Manifest!.Name); // a direction override is no part of a name
        Assert.Equal(["-File", "u.ps1"], ok.Manifest.Args);
        Assert.True(ok.Manifest.Provides("meters"));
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
