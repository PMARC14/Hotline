using System.IO.Compression;
using System.Text;
using Hotline.Core.Backends;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Diagnostics;

/// <summary>The support bundle: what a bug report needs, and nothing personal.</summary>
public sealed class SupportBundleTests : TempDirTest
{
    private const string Canary = "CANARY-7f3a91";
    private static readonly SupportBundle.Identity Me = new(@"C:\Users\Sam Doe", "Sam Doe", "DESKTOP-SD1");
    private static readonly SupportBundle.Facts Facts = new("0.7.9", "Windows 11 Pro 10.0.26300", ".NET 10.0.1", Packaged: true,
        ["settings.json: window.width is not a width (C:\\Users\\Sam Doe\\.hotline\\settings.json)"], "bar: 9 items, 1 custom button");

    private string Data => Path.Combine(_dir, ".hotline");
    private string LogPath => Path.Combine(Data, "logs", "hotline.log");

    /// <summary>A data folder like a real one, with a canary in every file the bundle must never read.</summary>
    private void SeedDataFolder(string log)
    {
        foreach (var file in new[]
        {
            "history/abc.jsonl", "history/abc.meta.json", "memory.md", "mcp.json", "connections/claude.json", "prompts/default.md",
            "actions/summarize.json", "icons/star.png", "state.json", "settings.json", "toolbar.json",
        })
        {
            var path = Path.Combine(Data, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"{{\"secret\":\"{Canary}\"}}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        File.WriteAllText(LogPath, log);
    }

    private static HotlineSettings Settings()
    {
        var s = new HotlineSettings();
        s.Chat.Connections.Add(new ConnectionProfile { Id = "mine", Type = BackendType.OpenAiCompatible, Name = $"Sam's server {Canary}", Endpoint = $"https://{Canary}.example/v1", Model = "qwen3" });
        s.Chat.Connections.Add(new ConnectionProfile { Id = "claude", Type = BackendType.ClaudeCode, Name = "Claude Code", Prompt = Canary, WorkingDirectory = @"C:\Users\Sam Doe\work" });
        s.Chat.DefaultBackend = "claude";
        s.Chat.DefaultPrompt = Canary;
        s.Window.OpenSound = $@"C:\Users\Sam Doe\{Canary}.wav";
        return s;
    }

    private Dictionary<string, string> Bundle(HotlineSettings? settings = null)
    {
        using var zip = new MemoryStream();
        SupportBundle.Write(zip, LogPath, Facts, settings ?? Settings(), Me);
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        return archive.Entries.ToDictionary(e => e.FullName, e => { using var r = new StreamReader(e.Open(), Encoding.UTF8); return r.ReadToEnd(); });
    }

    [Fact]
    public void The_bundle_holds_a_report_and_the_log_and_never_a_chat_memory_prompt_or_connection_file()
    {
        SeedDataFolder("2026-11-29 INFO started\n");
        var files = Bundle();

        Assert.Equal(["hotline.log", "report.txt"], files.Keys.Order());
        Assert.All(files.Values, text => Assert.DoesNotContain(Canary, text));
    }

    [Fact]
    public void The_report_says_what_runs_and_how_it_is_set_up()
    {
        SeedDataFolder("");
        var report = Bundle()["report.txt"];

        Assert.Contains("0.7.9", report);
        Assert.Contains("Windows 11 Pro 10.0.26300", report);
        Assert.Contains("packaged", report);
        Assert.Contains("window.width is not a width", report);
        Assert.Contains("bar: 9 items, 1 custom button", report);
        Assert.Contains("OpenAiCompatible", report); // connection types, never their names or endpoints
        Assert.Contains("ClaudeCode (default)", report);
        Assert.Contains("window.growMode = ", report);
        Assert.DoesNotContain("openSound", report);
        Assert.DoesNotContain("Sam", report);
        Assert.Contains(@"%USERPROFILE%\.hotline\settings.json", report);
    }

    [Fact]
    public void Secrets_names_and_paths_are_scrubbed_from_the_log()
    {
        SeedDataFolder(string.Join("\n",
            "INFO key sk-ant-api03-abcdefghijklmnopqrstuvwxyz0123",
            "INFO google AIzaSyA1234567890abcdefghijklmnopqrstuv",
            "INFO header Authorization: Bearer abcdefghijklmnop.qrstuvwxyz",
            "INFO url https://host.example/v1?api_key=hunter2hunter2&x=1",
            @"INFO file C:\Users\Sam Doe\Documents\notes.txt and c:/users/sam doe/AppData/x and C:\\Users\\Sam Doe\\y",
            "INFO mail sam.doe@example.com from DESKTOP-SD1 by Sam Doe",
            "INFO the sample is fine; samples too") + "\n");
        var log = Bundle()["hotline.log"];

        foreach (var secret in new[] { "sk-ant-api03", "AIzaSy", "abcdefghijklmnop.qrstuvwxyz", "hunter2", "sam.doe@example.com", "DESKTOP-SD1", "Sam Doe", "sam doe" })
            Assert.DoesNotContain(secret, log, StringComparison.Ordinal);
        Assert.Contains(@"%USERPROFILE%\Documents\notes.txt", log);
        Assert.Contains("%USERPROFILE%/AppData/x", log);
        Assert.Contains("the sample is fine; samples too", log); // a name is replaced as a word, never inside one
    }

    [Fact]
    public void A_short_user_name_is_replaced_only_as_a_whole_word()
    {
        Assert.Equal("[user] took the sample to [user]'s house",
            SupportBundle.Scrub("sam took the sample to Sam's house", new SupportBundle.Identity(@"C:\Users\sam", "sam", "PC")));
    }

    [Fact]
    public void The_log_is_its_last_megabyte_starting_at_a_whole_line_including_the_rotated_file()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        var line = "INFO " + new string('é', 60) + "\n";
        File.WriteAllText(LogPath + ".1", "OLDEST\n" + string.Concat(Enumerable.Repeat(line, 9000)));
        File.WriteAllText(LogPath, "NEWEST\n" + string.Concat(Enumerable.Repeat(line, 3000)));

        var log = Bundle()["hotline.log"];

        Assert.True(Encoding.UTF8.GetByteCount(log) <= SupportBundle.MaxLogBytes);
        Assert.StartsWith("INFO ", log); // a whole line, never half a character
        Assert.DoesNotContain("OLDEST", log);
        Assert.Contains("NEWEST", log); // the rotated file comes first, then the current one
        Assert.EndsWith(line, log);
    }

    [Fact]
    public void A_missing_log_still_gives_a_report()
    {
        var files = Bundle();
        Assert.Contains("0.7.9", files["report.txt"]);
        Assert.Equal("", files["hotline.log"]);
    }

    [Fact]
    public void The_log_is_read_while_the_app_keeps_writing_it()
    {
        SeedDataFolder("INFO open\n");
        using var writer = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        Assert.Contains("INFO open", Bundle()["hotline.log"]);
    }

    [Fact]
    public void A_log_bigger_than_the_limit_starts_at_a_whole_line_even_without_a_rotated_file()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        var line = "INFO " + new string('é', 60) + "\n";
        File.WriteAllText(LogPath, "x" + string.Concat(Enumerable.Repeat(line, 9000))); // the cut lands inside a line

        var log = Bundle()["hotline.log"];

        Assert.StartsWith("INFO ", log);
        Assert.DoesNotContain('\uFFFD', log);
        Assert.EndsWith(line, log);
    }

    [Fact]
    public void Settings_problems_keep_their_shape_but_never_a_value_a_file_or_a_name()
    {
        var facts = Facts with
        {
            Problems =
            [
                "acme-internal.json: another file already has the id \"acme-internal\", so this file is not used.",
                "settings.json › tools.approvals.acme-jira/delete_ticket: should be true or false.",
                "toolbar.json: buttons.acme-standup.text should be text; ignored",
                "settings.json: window.width: 99999 is outside 320 to 4000; a safe value is used.",
            ],
        };
        var report = SupportBundle.Report(facts, new HotlineSettings());

        Assert.DoesNotContain("acme", report);
        Assert.Contains("settings.json", report);
        Assert.Contains("toolbar.json", report);
        Assert.Contains("window.width: 99999 is outside 320 to 4000", report);
    }

    [Fact]
    public void Only_so_many_problems_are_listed()
    {
        var report = SupportBundle.Report(Facts with { Problems = [.. Enumerable.Range(0, 500).Select(i => $"problem {i}")] }, new HotlineSettings());
        Assert.Contains("problem 0", report);
        Assert.DoesNotContain("problem 499", report);
        Assert.Contains("more", report);
    }

    [Fact]
    public void An_unknown_language_setting_is_not_copied()
    {
        var s = new HotlineSettings();
        s.General.Language = "Sam's own";
        var report = SupportBundle.Report(Facts, s);
        Assert.DoesNotContain("own", report);
        Assert.Contains("general.language = other", report);
    }

    [Fact]
    public void Names_next_to_an_underscore_and_url_encoded_profiles_are_scrubbed()
    {
        Assert.Equal("[user]_work on [machine]_log at file:///%USERPROFILE%/notes.txt",
            SupportBundle.Scrub("sam_work on PC1_log at file:///C:/Users/Sam%20Doe/notes.txt", new SupportBundle.Identity(@"C:\Users\Sam Doe", "sam", "PC1")));
    }

    [Fact]
    public void The_file_name_has_the_date_and_time()
    {
        Assert.Equal("hotline-support-20261129-2205.zip", SupportBundle.FileName(new DateTimeOffset(2026, 11, 29, 22, 5, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void The_log_in_the_bundle_drops_mcp_server_output_agy_command_lines_and_attached_file_names()
    {
        SeedDataFolder($"""
            2026-12-09T10:00:00 INFO mcp files: opened D:\\{Canary}\\notes.txt
            2026-12-09T10:00:01 INFO agy started: agy.exe -p --model x --api-key {Canary}
            2026-12-09T10:00:02 INFO OCR: 120 chars from {Canary}.png (instead of the image)
            2026-12-09T10:00:03 ERROR OCR of {Canary}.png failed
            2026-12-09T10:00:05 INFO chat view ready

            """);

        var log = Bundle()["hotline.log"];

        Assert.DoesNotContain(Canary, log);
        Assert.Contains("INFO mcp [server output]", log);
        Assert.Contains("INFO agy started: [command line]", log);
        Assert.Contains("INFO chat view ready", log);
    }
}
