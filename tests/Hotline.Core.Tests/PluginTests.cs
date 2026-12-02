using Hotline.Core.Plugins;
using Hotline.Core.Processes;

namespace Hotline.Core.Tests;

/// <summary>Plugins: a folder with plugin.json, run once per request inside the job, answering one line of JSON.</summary>
public sealed class PluginTests : TempDirTest
{
    private string Plugins => Path.Combine(_dir, "plugins");

    private string Plugin(string id, string manifest, params (string Name, string Text)[] files)
    {
        var folder = Path.Combine(Plugins, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plugin.json"), manifest);
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(folder, name), text);
        return folder;
    }

    private static string RepoFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Hotline.slnx")) && !File.Exists(Path.Combine(dir, "version.txt"))) dir = Path.GetDirectoryName(dir)!;
        return Path.Combine([dir, .. parts]);
    }

    [Fact]
    public void A_manifest_is_read_leniently_and_says_what_is_wrong()
    {
        var ok = PluginManifest.Parse("""{ "version": 1, "name": "Usage", "command": "powershell.exe", "args": ["-File", "u.ps1"], "provides": ["meters"], "refreshSeconds": 5 }""");
        Assert.Null(ok.Problem);
        Assert.Equal("Usage", ok.Manifest!.Name);
        Assert.Equal(["-File", "u.ps1"], ok.Manifest.Args);
        Assert.True(ok.Manifest.Provides("meters"));
        Assert.Equal(60, ok.Manifest.RefreshSeconds); // at least a minute

        Assert.NotNull(PluginManifest.Parse("""{ "version": 1, "name": "x" }""").Problem); // no command
        Assert.NotNull(PluginManifest.Parse("""{ "version": 2, "name": "x", "command": "a.exe" }""").Problem); // a newer format
        Assert.NotNull(PluginManifest.Parse("not json").Problem);
    }

    [Fact]
    public void Only_enabled_plugins_are_found()
    {
        Plugin("hello", """{ "version": 1, "name": "Hello", "command": "cmd.exe" }""");
        Plugin("other", """{ "version": 1, "name": "Other", "command": "cmd.exe" }""");
        Plugin("broken", "{");

        var found = PluginCatalog.Find(Plugins, ["hello", "broken", "missing", "..\\escape"]);

        Assert.Equal(["broken", "hello"], found.Select(p => p.Id).Order());
        Assert.NotNull(found.Single(p => p.Id == "broken").Problem);
        Assert.Equal("Hello", found.Single(p => p.Id == "hello").Manifest!.Name);
    }

    [Fact]
    public async Task The_hello_sample_answers_with_one_meter()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var job = new KillOnCloseJob(_ => { });
        var folder = RepoFile("samples", "plugins", "hello");
        var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json"))).Manifest!;

        var answer = await PluginHost.MetersAsync(manifest, folder, job, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Null(answer.Problem);
        var meter = Assert.Single(answer.Meters);
        Assert.Equal("Hello", meter.Label);
        Assert.Equal(0.5, meter.Fraction);
    }

    [Fact]
    public async Task Untrusted_answers_are_cleaned_and_capped()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var job = new KillOnCloseJob(_ => { });
        var many = string.Join(",", Enumerable.Range(0, 40).Select(i => $$"""{"label":"m{{i}}","fraction":{{i}}}"""));
        var folder = Plugin("noisy", """{ "version": 1, "name": "Noisy", "command": "cmd.exe", "args": ["/c", "type", "answer.json"] }""",
            ("answer.json", $$"""{"meters":[{"label":"{{new string('x', 300)}}\u001b[31m","fraction":7,"detail":"ok"},{{many}}]}"""));
        var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json"))).Manifest!;

        var answer = await PluginHost.MetersAsync(manifest, folder, job, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(PluginHost.MaxMeters, answer.Meters.Count);
        var first = answer.Meters[0];
        Assert.True(first.Label.Length <= PluginHost.MaxLabel);
        Assert.DoesNotContain('\u001b', first.Label);
        Assert.Equal(1.0, first.Fraction); // clamped to 0–1
    }

    [Fact]
    public async Task A_plugin_that_answers_without_reading_the_request_still_counts()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var job = new KillOnCloseJob(_ => { });
        var folder = Plugin("quick", """{ "version": 1, "name": "Quick", "command": "cmd.exe", "args": ["/c", "type", "answer.json"] }""",
            ("answer.json", """{"meters":[{"label":"Fast","fraction":0.25}]}"""));
        var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json"))).Manifest!;
        for (var i = 0; i < 5; i++) // it often exits before the request is written: a closed input is no failure
            Assert.Equal("Fast", Assert.Single((await PluginHost.MetersAsync(manifest, folder, job, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Meters).Label);
    }

    [Fact]
    public async Task A_plugin_that_says_nothing_or_hangs_gives_a_problem_not_an_exception()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var job = new KillOnCloseJob(_ => { });
        var silent = Plugin("silent", """{ "version": 1, "name": "Silent", "command": "cmd.exe", "args": ["/c", "exit", "3"] }""");
        var hangs = Plugin("hangs", """{ "version": 1, "name": "Hangs", "command": "ping.exe", "args": ["-n", "60", "127.0.0.1"] }""");
        var missing = Plugin("missing", """{ "version": 1, "name": "Missing", "command": "no-such-plugin-program.exe" }""");

        foreach (var folder in new[] { silent, hangs, missing })
        {
            var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json"))).Manifest!;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var answer = await PluginHost.MetersAsync(manifest, folder, job, TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.NotNull(answer.Problem);
            Assert.Empty(answer.Meters);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15));
        }
    }
}
