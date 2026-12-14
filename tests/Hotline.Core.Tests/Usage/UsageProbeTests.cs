using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;
using Hotline.Core.Usage;

namespace Hotline.Core.Tests.Usage;

public sealed class UsageProbeTests : TempDirTest
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 6, 0, 0, TimeSpan.Zero);
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "usage", name));

    private readonly FakeLineProcessFactory _factory = new();

    private BackendDeps Deps(bool exists = true) =>
        new(_factory, new AgyWorkspace(Path.Combine(_dir, "agy"), TimeProvider.System), new FileLog(Path.Combine(_dir, "log")),
            _ => exists, null, null, _ => "prompt", _dir);

    private IUsageProbe Probe(BackendType type, bool exists = true, bool autoUpdate = false) =>
        UsageProbes.Create(new ConnectionProfile { Id = "c", Name = "Mine", Type = type, CliPath = "cli.exe", AutoUpdate = autoUpdate }, Deps(exists),
            () => Now, TimeSpan.FromMilliseconds(300))!;

    /// <summary>The next started process prints these lines and ends.</summary>
    private void Prints(params string[] lines) => _factory.Create = () =>
    {
        var p = new FakeLineProcess();
        p.Emit(lines);
        p.Exit();
        return p;
    };

    [Theory]
    [InlineData(BackendType.ClaudeCode)]
    [InlineData(BackendType.Antigravity)]
    public async Task Usage_checks_start_their_helper_as_background(BackendType type)
    {
        Prints("{}");
        try { await Probe(type).ReadAsync(default); } catch (UsageProbeException) { /* the answer doesn't matter here */ }
        Assert.Equal([true], _factory.Backgrounds);
    }

    // ---- parsers --------------------------------------------------------------------------------

    [Fact]
    public void Claude_usage_text_gives_two_windows()
    {
        var result = JsonDocument.Parse(Fixture("claude-usage.json")).RootElement.GetProperty("result").GetString()!;
        var r = UsageText.Claude(result, Now)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(Strings.Usage_FiveHour, r.Windows[0].Label);
        Assert.Equal(0.35, r.Windows[0].Fraction!.Value, 6);
        Assert.Equal(Strings.Usage_Weekly, r.Windows[1].Label);
        Assert.Equal(0.42, r.Windows[1].Fraction!.Value, 6);
        // "Dec 10, 5:10am (Europe/Paris)": 04:10 UTC on 10 December
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 4, 10, 0, TimeSpan.Zero), r.Windows[0].ResetsAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 11, 0, 0, TimeSpan.Zero), r.Windows[1].ResetsAt);
    }

    [Fact]
    public void Claude_reset_text_that_cannot_be_read_stays_as_detail()
    {
        var w = UsageText.Claude("Current session: 10% used · resets after lunch (Mars/Base)", Now)!.Windows.Single();
        Assert.Null(w.ResetsAt);
        Assert.Contains("after lunch", w.Detail);
    }

    [Fact]
    public void Claude_reset_early_next_year_is_next_year()
    {
        var w = UsageText.Claude("Current week (all models): 5% used · resets Jan 2, 9am (UTC)", new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero))!.Windows.Single();
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 9, 0, 0, TimeSpan.Zero), w.ResetsAt);
    }

    [Fact]
    public void Claude_text_without_usage_lines_gives_null() => Assert.Null(UsageText.Claude("Please run /login", Now));

    [Fact]
    public void Agy_groups_json_gives_windows_per_group()
    {
        var r = UsageText.Agy(Fixture("agy-usage.json"), Now)!;
        Assert.Equal(4, r.Windows.Count);
        var gemWeek = r.Windows.Single(w => w.Label.StartsWith("Gemini", StringComparison.Ordinal) && w.Label.EndsWith(Strings.Usage_Weekly, StringComparison.Ordinal));
        Assert.Equal(1 - 0.12505115568637848, gemWeek.Fraction!.Value, 6);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 21, 51, 55, TimeSpan.Zero), gemWeek.ResetsAt);
        Assert.Contains(r.Windows, w => w.Label.StartsWith("Claude and GPT", StringComparison.Ordinal) && w.Label.EndsWith(Strings.Usage_FiveHour, StringComparison.Ordinal));
        Assert.DoesNotContain(r.Windows, w => w.Label.Contains("Models", StringComparison.Ordinal));
    }

    [Fact]
    public void Agy_tab_lines_give_remaining_as_used()
    {
        var json = JsonSerializer.Serialize(new { response = "Gemini Models\tWeekly Limit Remaining\t13%\t2026-12-13T21:51:55Z\nGemini Models\tFive Hour Limit Remaining\t100%\t2026-12-10T11:14:20Z\n" });
        var r = UsageText.Agy(json, Now)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(0.87, r.Windows.Single(w => w.Label.EndsWith(Strings.Usage_Weekly, StringComparison.Ordinal)).Fraction!.Value, 6);
        Assert.Equal(0, r.Windows.Single(w => w.Label.EndsWith(Strings.Usage_FiveHour, StringComparison.Ordinal)).Fraction);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"command":{"data":{"groups":"x"}}}""")]
    [InlineData("""{"command":{"data":{"groups":[{"name":"G","buckets":[{"window":"5h","remaining_fraction":"lots"}]}]}}}""")]
    public void Agy_unreadable_gives_null(string json) => Assert.Null(UsageText.Agy(json, Now));

    [Fact]
    public void Codex_live_reply_gives_windows()
    {
        var reply = JsonDocument.Parse(Fixture("codex-ratelimits.jsonl")).RootElement.GetProperty("result");
        var r = UsageText.CodexLive(reply, Now)!;
        Assert.Equal(2, r.Windows.Count);
        Assert.Equal(0, r.Windows[0].Fraction);
        Assert.Equal(0.89, r.Windows[1].Fraction!.Value, 6);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796936875), r.Windows[1].ResetsAt);
    }

    // ---- probes ---------------------------------------------------------------------------------

    [Fact]
    public async Task Claude_probe_runs_usage_without_a_session_and_reads_the_result()
    {
        Prints(Fixture("claude-usage.json").Trim());
        var r = await Probe(BackendType.ClaudeCode).ReadAsync(default);
        Assert.Equal(2, r.Windows.Count);
        var (_, args, _, _) = Assert.Single(_factory.Started);
        Assert.Equal(["-p", "/usage", "--no-session-persistence", "--output-format", "json"], args);
    }

    [Fact]
    public async Task Agy_probe_passes_AGY_CLI_DISABLE_AUTO_UPDATE_true_even_with_auto_update_on()
    {
        Prints(Fixture("agy-usage.json").Trim());
        await Probe(BackendType.Antigravity, autoUpdate: true).ReadAsync(default);
        Assert.Equal("true", _factory.Environments.Single()!["AGY_CLI_DISABLE_AUTO_UPDATE"]);
        Assert.Equal(["-p", "/usage", "--output-format", "json"], _factory.Started.Single().Args);
    }

    [Fact]
    public async Task Codex_probe_asks_app_server_for_rate_limits()
    {
        var reply = Fixture("codex-ratelimits.jsonl").Trim();
        _factory.Create = () => new FakeLineProcess
        {
            Respond = line => line.Contains("\"initialize\"", StringComparison.Ordinal) ? ["""{"id":0,"result":{}}"""]
                : line.Contains("account/rateLimits/read", StringComparison.Ordinal) ? ["""{"method":"account/rateLimits/updated","params":{}}""", reply]
                : [],
        };
        var r = await Probe(BackendType.Codex).ReadAsync(default);
        Assert.Equal(0.89, r.Windows[1].Fraction!.Value, 6);
        Assert.Equal(["app-server"], _factory.Started.Single().Args);
    }

    [Fact]
    public async Task Missing_cli_throws_with_reason()
    {
        var ex = await Assert.ThrowsAsync<UsageProbeException>(() => Probe(BackendType.ClaudeCode, exists: false).ReadAsync(default));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.Empty(_factory.Started);
    }

    [Fact]
    public async Task Not_signed_in_text_throws_the_sign_in_reason()
    {
        Prints("""{"is_error":true,"subtype":"success","result":"Invalid API key · Please run /login"}""");
        var ex = await Assert.ThrowsAsync<UsageProbeException>(() => Probe(BackendType.ClaudeCode).ReadAsync(default));
        Assert.Equal(L.F(Strings.Usage_NotSignedIn, "Claude Code"), ex.Message);
    }

    [Fact]
    public async Task Unparseable_output_throws_the_unreadable_reason()
    {
        Prints("hello there");
        var ex = await Assert.ThrowsAsync<UsageProbeException>(() => Probe(BackendType.Antigravity).ReadAsync(default));
        Assert.Equal(L.F(Strings.Usage_Unreadable, "agy"), ex.Message);
    }

    [Fact]
    public async Task Silent_process_is_ended_at_the_timeout()
    {
        FakeLineProcess? silent = null;
        _factory.Create = () => silent = new FakeLineProcess();
        var ex = await Assert.ThrowsAsync<UsageProbeException>(() => Probe(BackendType.ClaudeCode).ReadAsync(default));
        Assert.Equal(L.F(Strings.Usage_TimedOut, "Claude Code"), ex.Message);
        Assert.True(silent!.Disposed);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_a_failure()
    {
        _factory.Create = () => new FakeLineProcess();
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Probe(BackendType.ClaudeCode).ReadAsync(cts.Token));
    }

    [Fact]
    public async Task Output_over_64_KB_is_cut_and_throws()
    {
        Prints(new string('x', 70_000));
        var ex = await Assert.ThrowsAsync<UsageProbeException>(() => Probe(BackendType.ClaudeCode).ReadAsync(default));
        Assert.Equal(L.F(Strings.Usage_Unreadable, "Claude Code"), ex.Message);
    }

    [Theory]
    [InlineData(BackendType.Anthropic)]
    [InlineData(BackendType.OpenAiCompatible)]
    [InlineData(BackendType.Gemini)]
    [InlineData(BackendType.Local)]
    public void Create_returns_null_for_api_and_local_types(BackendType type) =>
        Assert.Null(UsageProbes.Create(new ConnectionProfile { Id = "c", Type = type }, Deps(), () => Now));
}
