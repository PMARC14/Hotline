using System.Text.Json;
using Hotline.Core.Backends.Codex;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;
using Hotline.Core.Usage;

namespace Hotline.Core.Tests.Usage;

public sealed class UsageCodexTests : TempDirTest
{
    private const string Thread = "019a2c11-aaaa-7bbb-8ccc-0123456789ab";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    // The shape of a Codex rollout token_count line (2026-10, values changed).
    private static string Line(double weekly) =>
        """{"timestamp":"2026-12-10T01:00:00Z","type":"event_msg","payload":{"type":"token_count","info":null,"rate_limits":{"limit_id":"codex","limit_name":null,"primary":{"used_percent":0.0,"window_minutes":300,"resets_at":1796789554},"secondary":{"used_percent":"""
        + weekly.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ""","window_minutes":10080,"resets_at":1796936875},"plan_type":"plus"}}}""";

    private string Rollout(string thread = Thread, string day = "2026/12/10")
    {
        var dir = Path.Combine(_dir, "sessions", day.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"rollout-2026-12-10T01-00-00-{thread}.jsonl");
    }

    [Fact]
    public void Rollout_newest_rate_limits_line_wins()
    {
        File.WriteAllLines(Rollout(), ["""{"type":"session_meta"}""", Line(55), """{"type":"response_item"}""", Line(60)]);
        var r = CodexLimits.ReadRollout(_dir, Thread, Now)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(Strings.Usage_FiveHour, r.Windows[0].Label);
        Assert.Equal(0, r.Windows[0].Fraction);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796789554), r.Windows[0].ResetsAt);
        Assert.Equal(Strings.Usage_Weekly, r.Windows[1].Label);
        Assert.Equal(0.60, r.Windows[1].Fraction!.Value, 6);
        Assert.Equal(Now, r.TakenAt);
    }

    [Fact]
    public void Finds_the_file_by_thread_id_in_dated_folders()
    {
        File.WriteAllLines(Rollout("019a2c11-ffff-7bbb-8ccc-0123456789ab", "2026/12/09"), [Line(10)]);
        File.WriteAllLines(Rollout(Thread, "2026/11/30"), [Line(20)]);
        Assert.Equal(0.20, CodexLimits.ReadRollout(_dir, Thread, Now)!.Windows[1].Fraction!.Value, 6);
    }

    [Fact]
    public void Missing_folder_or_file_gives_null()
    {
        Assert.Null(CodexLimits.ReadRollout(Path.Combine(_dir, "nope"), Thread, Now));
        Directory.CreateDirectory(Path.Combine(_dir, "sessions"));
        Assert.Null(CodexLimits.ReadRollout(_dir, Thread, Now));
    }

    [Fact]
    public void Locked_file_gives_null()
    {
        var path = Rollout();
        File.WriteAllLines(path, [Line(10)]);
        using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Null(CodexLimits.ReadRollout(_dir, Thread, Now));
    }

    [Fact]
    public void A_file_being_written_is_read()
    {
        var path = Rollout();
        File.WriteAllLines(path, [Line(30)]);
        using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.NotNull(CodexLimits.ReadRollout(_dir, Thread, Now));
    }

    [Fact]
    public void Reads_only_the_last_256_KB()
    {
        var padding = "{\"type\":\"response_item\",\"payload\":\"" + new string('x', 1000) + "\"}";
        var path = Rollout();
        File.WriteAllLines(path, [.. Enumerable.Repeat(padding, 300), Line(40)]);
        Assert.Equal(0.40, CodexLimits.ReadRollout(_dir, Thread, Now)!.Windows[1].Fraction!.Value, 6);

        File.WriteAllLines(path, [Line(40), .. Enumerable.Repeat(padding, 300)]);
        Assert.Null(CodexLimits.ReadRollout(_dir, Thread, Now));
    }

    [Theory]
    [InlineData("..\\x")]
    [InlineData("a/b")]
    [InlineData("*")]
    [InlineData("")]
    public void Thread_id_with_path_characters_is_refused(string thread) =>
        Assert.Null(CodexLimits.ReadRollout(_dir, thread, Now));

    [Fact]
    public void Garbage_lines_are_skipped()
    {
        File.WriteAllLines(Rollout(), [Line(70), "{\"rate_limits\": not json", """{"payload":{"rate_limits":{"primary":"x"}}}"""]);
        Assert.Equal(0.70, CodexLimits.ReadRollout(_dir, Thread, Now)!.Windows[1].Fraction!.Value, 6);
    }

    [Fact]
    public void Home_uses_CODEX_HOME_when_set()
    {
        Assert.Equal(@"D:\codex", CodexLimits.Home(@"D:\codex", @"C:\Users\me"));
        Assert.Equal(Path.Combine(@"C:\Users\me", ".codex"), CodexLimits.Home(null, @"C:\Users\me"));
        Assert.Equal(Path.Combine(@"C:\Users\me", ".codex"), CodexLimits.Home("  ", @"C:\Users\me"));
    }

    [Fact]
    public async Task A_codex_turn_reports_the_limits_its_session_log_recorded()
    {
        const string thread = "0199a213-81c0-7800-8aa1-bbab2a035a53";
        var codexHome = Path.Combine(_dir, "codexhome");
        var dir = Path.Combine(codexHome, "sessions", "2026", "12", "10");
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, $"rollout-2026-12-10T01-00-00-{thread}.jsonl"), [Line(25)]);
        Assert.Equal(0.25, (await LimitsOfATurn(thread, codexHome, readLimits: null))!.Windows[1].Fraction!.Value, 6);
    }

    [Fact]
    public async Task With_the_usage_item_off_the_session_log_is_not_read()
    {
        const string thread = "0199a213-81c0-7800-8aa1-bbab2a035a53";
        var codexHome = Path.Combine(_dir, "codexhome");
        var dir = Path.Combine(codexHome, "sessions", "2026", "12", "10");
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, $"rollout-2026-12-10T01-00-00-{thread}.jsonl"), [Line(25)]);
        Assert.Null(await LimitsOfATurn(thread, codexHome, readLimits: () => false));
    }

    private async Task<UsageReading?> LimitsOfATurn(string thread, string codexHome, Func<bool>? readLimits)
    {
        var factory = new FakeLineProcessFactory
        {
            Create = () => new FakeLineProcess
            {
                ExitWhenInputCompletes = true,
                Respond = _ => [
                    "{\"type\":\"thread.started\",\"thread_id\":\"" + thread + "\"}",
                    "{\"type\":\"item.completed\",\"item\":{\"id\":\"m\",\"type\":\"agent_message\",\"text\":\"ok\"}}",
                    "{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":10,\"output_tokens\":5}}"],
            },
        };
        var backend = new CodexBackend(new ConnectionProfile { Id = "cx", Name = "Codex", Type = BackendType.Codex }, () => @"C:\codex.exe",
            Path.Combine(_dir, "ws"), factory, new FileLog(Path.Combine(_dir, "h.log")), _ => "SYSTEM", Path.Combine(_dir, "home"), codexHome, readLimits);
        UsageReading? limits = null;
        await foreach (var d in backend.StreamAsync([new ChatMessage("u1", ChatRole.User, "hi", [], DateTimeOffset.UtcNow)], CancellationToken.None))
            limits = d.Limits ?? limits;
        return limits;
    }
}
