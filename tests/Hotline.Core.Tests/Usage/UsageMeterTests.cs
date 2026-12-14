using System.Runtime.CompilerServices;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Usage;

namespace Hotline.Core.Tests.Usage;

public sealed class UsageMeterTests : TempDirTest
{
    private DateTimeOffset _now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private bool _auto = true, _visible = true, _placed = true;
    private readonly Dictionary<string, BackendType> _types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude"] = BackendType.ClaudeCode, ["agy"] = BackendType.Antigravity, ["codex"] = BackendType.Codex,
        ["key"] = BackendType.Anthropic, ["oa"] = BackendType.OpenAiCompatible, ["gem"] = BackendType.Gemini, ["local"] = BackendType.Local,
    };
    private readonly Dictionary<string, FakeProbe> _probes = new(StringComparer.OrdinalIgnoreCase);
    private UsageStore? _store;

    private sealed class FakeProbe : IUsageProbe
    {
        public int Calls;
        public TaskCompletionSource<UsageReading> Next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken LastToken;
        /// <summary>Ignores cancellation (a process that takes a while to end).</summary>
        public bool SlowToDie;
        public async Task<UsageReading> ReadAsync(CancellationToken ct)
        {
            Calls++;
            LastToken = ct;
            var pending = Next;
            using var _ = SlowToDie ? default : ct.Register(() => pending.TrySetCanceled(ct));
            return await pending.Task;
        }
    }

    private readonly List<string> _logged = [];

    private UsageMeter Meter()
    {
        _store = new UsageStore(() => _now);
        return new UsageMeter(_store, id => _probes.GetValueOrDefault(id), id => _types.TryGetValue(id, out var t) ? t : null,
            () => _auto, () => _visible, () => _now) { Log = _logged.Add, Placed = () => _placed };
    }

    private FakeProbe Probe(string id) => _probes[id] = new FakeProbe();
    private UsageReading Reading(double f = 0.5) => new([new UsageWindow("5 hours", f, null)], _now);

    [Fact]
    public void Answer_limits_are_stored_without_a_check()
    {
        var m = Meter();
        var p = Probe("claude");
        string? changed = null;
        m.Changed += id => changed = id;
        m.OnAnswer("claude", Reading(0.3));
        Assert.Equal(0.3, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
        Assert.Equal(0, p.Calls);
        Assert.Equal("claude", changed);
    }

    [Fact]
    public async Task Refresh_checks_when_missing_or_older_than_two_minutes_only()
    {
        var m = Meter();
        var p = Probe("claude");
        p.Next.SetResult(Reading());
        await m.RefreshAsync("claude", force: false, default);
        Assert.Equal(1, p.Calls);
        await m.RefreshAsync("claude", force: false, default);
        Assert.Equal(1, p.Calls); // fresh
        _now = _now.AddMinutes(3);
        p.Next = new(); p.Next.SetResult(Reading());
        await m.RefreshAsync("claude", force: false, default);
        Assert.Equal(2, p.Calls);
    }

    [Fact]
    public async Task Refresh_force_checks_even_when_fresh_and_when_auto_checks_are_off()
    {
        var m = Meter();
        var p = Probe("claude");
        m.OnAnswer("claude", Reading());
        _auto = false;
        p.Next.SetResult(Reading(0.9));
        await m.RefreshAsync("claude", force: true, default);
        Assert.Equal(1, p.Calls);
        Assert.Equal(0.9, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
    }

    [Fact]
    public async Task Auto_checks_off_skips_the_unforced_check()
    {
        var m = Meter();
        var p = Probe("claude");
        _auto = false;
        await m.RefreshAsync("claude", force: false, default);
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task Two_refreshes_share_one_check()
    {
        var m = Meter();
        var p = Probe("claude");
        var a = m.RefreshAsync("claude", force: true, default);
        var b = m.RefreshAsync("claude", force: true, default);
        p.Next.SetResult(Reading());
        await Task.WhenAll(a, b);
        Assert.Equal(1, p.Calls);
    }

    [Fact]
    public async Task Fifth_agy_answer_starts_a_check_when_visible_and_stale()
    {
        var m = Meter();
        var p = Probe("agy");
        p.Next.SetResult(Reading());
        for (var i = 0; i < 4; i++) m.OnAnswer("agy", null);
        Assert.Equal(0, p.Calls);
        m.OnAnswer("agy", null);
        await m.WhenIdleAsync();
        Assert.Equal(1, p.Calls);
        for (var i = 0; i < 5; i++) m.OnAnswer("agy", null); // fresh now: no check
        await m.WhenIdleAsync();
        Assert.Equal(1, p.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refresh_while_the_panel_is_hidden_starts_no_check(bool force)
    {
        var m = Meter();
        var p = Probe("claude");
        _visible = false;
        await m.RefreshAsync("claude", force, default).WaitAsync(TimeSpan.FromSeconds(5));
        await m.WhenIdleAsync();
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task Fifth_agy_answer_while_hidden_is_dropped()
    {
        var m = Meter();
        var p = Probe("agy");
        _visible = false;
        for (var i = 0; i < 5; i++) m.OnAnswer("agy", null);
        await m.WhenIdleAsync();
        Assert.Equal(0, p.Calls);
        _visible = true;
        m.OnAnswer("agy", null); // the 6th: not a 5th, nothing deferred
        await m.WhenIdleAsync();
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task Answers_of_other_backends_never_start_a_check()
    {
        var m = Meter();
        var p = Probe("claude");
        for (var i = 0; i < 10; i++) m.OnAnswer("claude", null);
        await m.WhenIdleAsync();
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task PanelHidden_cancels_and_stores_nothing()
    {
        var m = Meter();
        var p = Probe("claude");
        var check = m.RefreshAsync("claude", force: true, default);
        m.PanelHidden();
        await check;
        Assert.True(p.LastToken.IsCancellationRequested);
        Assert.Null(_store!.Get("claude"));
    }

    [Fact]
    public async Task A_check_after_hiding_and_showing_again_works()
    {
        var m = Meter();
        m.PanelHidden();
        var p = Probe("claude");
        p.Next.SetResult(Reading());
        await m.RefreshAsync("claude", force: true, default);
        Assert.NotNull(_store!.Get("claude")!.Reading);
    }

    [Fact]
    public async Task Check_result_goes_to_the_connection_that_started_it()
    {
        var m = Meter();
        var p = Probe("claude");
        Probe("codex");
        var check = m.RefreshAsync("claude", force: true, default);
        // the person switches to Codex while Claude's check runs
        p.Next.SetResult(Reading(0.7));
        await check;
        Assert.Equal(0.7, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
        Assert.Null(_store.Get("codex"));
    }

    [Fact]
    public async Task Failure_keeps_the_last_reading_with_the_reason()
    {
        var m = Meter();
        var p = Probe("claude");
        m.OnAnswer("claude", Reading(0.2));
        p.Next.SetException(new UsageProbeException("Claude Code isn't signed in."));
        await m.RefreshAsync("claude", force: true, default);
        var state = _store!.Get("claude")!;
        Assert.Equal(0.2, state.Reading!.Windows[0].Fraction);
        Assert.Equal("Claude Code isn't signed in.", state.LastError);
        Assert.True(state.OutOfDate);
    }

    [Fact]
    public async Task An_unexpected_error_is_a_quiet_failure_too()
    {
        var m = Meter();
        var p = Probe("claude");
        p.Next.SetException(new InvalidOperationException("boom"));
        await m.RefreshAsync("claude", force: true, default);
        Assert.False(string.IsNullOrEmpty(_store!.Get("claude")!.LastError));
    }

    [Fact]
    public async Task No_probe_means_no_check()
    {
        var m = Meter();
        await m.RefreshAsync("key", force: true, default);
        Assert.Null(_store!.Get("key"));
    }

    [Fact]
    public void Shows_hides_local_gemini_and_headerless_api()
    {
        var m = Meter();
        Assert.True(m.Shows("claude"));
        Assert.True(m.Shows("codex"));
        Assert.True(m.Shows("agy"));
        Assert.False(m.Shows("local"));
        Assert.False(m.Shows("gem"));
        Assert.False(m.Shows("key")); // no headers seen yet
        Assert.False(m.Shows("unknown"));
        m.OnAnswer("key", Reading());
        Assert.True(m.Shows("key"));
        m.OnAnswer("local", Reading()); // a local server that sends headers still hides
        Assert.False(m.Shows("local"));
    }

    // ---- ChatController ----------------------------------------------------------------------------

    private sealed class Backend(string id, params ChatDelta[] deltas) : IChatBackend
    {
        public string Id => id;
        public string DisplayName => id;
        public BackendCapabilities Capabilities { get; } = new(Images: false, TextFiles: true);
        public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            foreach (var d in deltas) yield return d;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Controller_passes_the_turns_last_limits_to_the_meter()
    {
        var m = Meter();
        var backend = new Backend("claude", new ChatDelta("Hi"), new ChatDelta("", Limits: Reading(0.1)), new ChatDelta("", Limits: Reading(0.4)));
        var c = new ChatController(_ => backend, null, TimeProvider.System, new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = "claude", UsageMeter = m };
        await c.SendAsync("hello", []);
        Assert.Equal(0.4, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
        Assert.Equal("Hi", c.Messages[^1].Text); // a limits delta adds no text
    }

    // ---- review fixes (2026-12-10) -----------------------------------------------------------------

    private sealed class FailingBackend(string id, Exception failure, params ChatDelta[] deltas) : IChatBackend
    {
        public string Id => id;
        public string DisplayName => id;
        public BackendCapabilities Capabilities { get; } = new(Images: false, TextFiles: true);
        public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            foreach (var d in deltas) yield return d;
            throw failure;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private ChatController Controller(IChatBackend backend, UsageMeter m) =>
        new(_ => backend, null, TimeProvider.System, new FileLog(Path.Combine(_dir, "h.log"))) { BackendId = backend.Id, UsageMeter = m };

    [Fact]
    public async Task A_turn_refused_for_its_limit_still_reports_the_limits()
    {
        var m = Meter();
        var backend = new FailingBackend("claude", new BackendException(BackendErrorKind.RateLimited, "limit"), new ChatDelta("", Limits: Reading(1.0)));
        await Controller(backend, m).SendAsync("hello", []);
        Assert.Equal(1.0, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
    }

    private sealed class HangingBackend(string id, params ChatDelta[] deltas) : IChatBackend
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Id => id;
        public string DisplayName => id;
        public BackendCapabilities Capabilities { get; } = new(Images: false, TextFiles: true);
        public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            foreach (var d in deltas) yield return d;
            Reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_stopped_turn_still_reports_the_limits()
    {
        var m = Meter();
        var backend = new HangingBackend("claude", new ChatDelta("partial"), new ChatDelta("", Limits: Reading(0.6)));
        var c = Controller(backend, m);
        var send = c.SendAsync("hello", []);
        await backend.Reached.Task;
        c.Cancel();
        await send;
        Assert.Equal(0.6, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
    }

    [Fact]
    public async Task Failed_agy_turns_do_not_count_toward_the_fifth_answer()
    {
        var m = Meter();
        var p = Probe("agy");
        for (var i = 0; i < 5; i++) await Controller(new FailingBackend("agy", new BackendException(BackendErrorKind.Failed, "x")), m).SendAsync("hi", []);
        await m.WhenIdleAsync();
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task A_failed_check_is_logged_with_its_reason_only()
    {
        var m = Meter();
        var p = Probe("claude");
        p.Next.SetException(new UsageProbeException("Claude Code isn't signed in."));
        await m.RefreshAsync("claude", force: true, default);
        var line = Assert.Single(_logged);
        Assert.Contains("claude", line, StringComparison.Ordinal);
        Assert.Contains("isn't signed in", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unexpected_error_is_logged_by_type_without_its_message()
    {
        var m = Meter();
        var p = Probe("claude");
        p.Next.SetException(new InvalidOperationException("secret output"));
        await m.RefreshAsync("claude", force: true, default);
        var line = Assert.Single(_logged);
        Assert.Contains(nameof(InvalidOperationException), line, StringComparison.Ordinal);
        Assert.DoesNotContain("secret output", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Showing_again_while_a_hidden_check_is_still_ending_starts_a_new_check()
    {
        var m = Meter();
        var p = Probe("claude");
        p.SlowToDie = true;
        var old = p.Next;
        var dying = m.RefreshAsync("claude", force: true, default);
        await Task.Delay(20);
        m.PanelHidden(); // the old check's process takes a while to end
        p.Next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        p.Next.SetResult(Reading(0.3));
        await m.RefreshAsync("claude", force: true, default); // shown again: a fresh check, not the dying one
        Assert.Equal(2, p.Calls);
        Assert.Equal(0.3, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
        old.SetResult(Reading(0.9)); // the old one ends late: stores nothing
        await dying;
        Assert.Equal(0.3, _store.Get("claude")!.Reading!.Windows[0].Fraction);
    }

    // ---- the item not on the bar: the meter does nothing (owner, 2026-12-10) -------------------------

    [Fact]
    public async Task Not_placed_the_meter_keeps_nothing_and_checks_nothing()
    {
        var m = Meter();
        var p = Probe("agy");
        _placed = false;
        Assert.False(m.Active);
        m.OnAnswer("claude", Reading());
        m.OnLimits("claude", Reading());
        for (var i = 0; i < 5; i++) m.OnAnswer("agy", null);
        await m.RefreshAsync("agy", force: false, default);
        await m.RefreshAsync("agy", force: true, default);
        await m.WhenIdleAsync();
        Assert.Equal(0, p.Calls);
        Assert.Null(_store!.Get("claude"));
    }

    [Fact]
    public async Task Placed_again_it_works_again()
    {
        var m = Meter();
        _placed = false;
        m.OnAnswer("claude", Reading());
        _placed = true;
        Assert.True(m.Active);
        m.OnAnswer("claude", Reading(0.2));
        Assert.Equal(0.2, _store!.Get("claude")!.Reading!.Windows[0].Fraction);
        var p = Probe("agy");
        p.Next.SetResult(Reading());
        await m.RefreshAsync("agy", force: true, default);
        Assert.Equal(1, p.Calls);
    }
}
