using System.Text;
using Hotline.Core.Chat;
using Hotline.Core.Plugins;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Plugins;

public sealed class PluginAppTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static PluginEntry Entry(string id, int refreshSeconds, params string[] provides) =>
        new(id, id, new(id, "unused.exe", [], provides, refreshSeconds), null);

    [Fact]
    public async Task Meter_attempts_are_global_throttled_per_plugin_and_keep_failures()
    {
        var clock = new PluginClock();
        var calls = new List<string>();
        var entries = new[] { Entry("fast", 5, "meters"), Entry("slow", 300, "meters"), Entry("text", 60, "text") };
        var session = new PluginSession(() => entries, clock, (p, _) =>
        {
            calls.Add(p.Id);
            return Task.FromResult<MeterAnswer>(p.Id == "fast"
                ? new([], "bad output") : new([new("Good", 0.5, "", null)], null));
        });

        await session.DiscoverAsync(Ct);
        Assert.True(session.HasMeters);
        Assert.Empty(calls);
        await session.RefreshMetersAsync(Ct);
        clock.Elapsed += TimeSpan.FromSeconds(59);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(["fast", "slow"], calls);
        Assert.Equal("bad output", session.LastError(entries[0]));
        Assert.Equal("bad output", session.Meters()[0].Answer?.Problem);
        clock.Elapsed += TimeSpan.FromSeconds(1);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(["fast", "slow", "fast"], calls);
        clock.Elapsed += TimeSpan.FromSeconds(240);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(["fast", "slow", "fast", "fast", "slow"], calls);
        entries = [];
        await session.DiscoverAsync(Ct);
        Assert.False(session.HasMeters);
        Assert.Empty(session.Meters());
    }

    [Fact]
    public async Task A_later_successful_read_clears_the_last_error()
    {
        var clock = new PluginClock();
        var fail = true;
        var entries = new[] { Entry("both", 60, "meters", "text") };
        var session = new PluginSession(() => entries, clock,
            (_, _) => Task.FromResult<MeterAnswer>(fail ? new([], "offline") : new([new("Good", 0.5, "", null)], null)),
            (_, _) => Task.FromResult<TextAnswer>(fail ? new TextAnswer.Failure(new(PluginErrorKind.ReportedError, "offline"))
                : new TextAnswer.Success("t.txt", "ok")));
        await session.DiscoverAsync(Ct);
        await session.RefreshMetersAsync(Ct);
        await session.RequestTextAsync("both", Ct);
        Assert.Equal("offline", session.LastError(entries[0]));
        fail = false;
        await session.RequestTextAsync("both", Ct);
        Assert.Null(session.LastError(entries[0]));
        fail = true;
        await session.RequestTextAsync("both", Ct);
        Assert.Equal("offline", session.LastError(entries[0]));
        fail = false;
        clock.Elapsed += TimeSpan.FromSeconds(60);
        await session.RefreshMetersAsync(Ct);
        Assert.Null(session.LastError(entries[0]));
    }

    [Fact]
    public async Task Inflight_and_cancelled_meter_attempts_count_toward_the_refresh_interval()
    {
        var clock = new PluginClock();
        using var hidden = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = new TaskCompletionSource<MeterAnswer>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var session = new PluginSession(() => [Entry("meter", 60, "meters")], clock, (_, ct) =>
        {
            calls++;
            started.TrySetResult();
            return waiting.Task.WaitAsync(ct);
        });

        var first = session.RefreshMetersAsync(hidden.Token);
        await started.Task.WaitAsync(Ct);
        clock.Elapsed += TimeSpan.FromSeconds(60);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(1, calls);
        await hidden.CancelAsync();
        await first;
        Assert.Null(session.Meters()[0].Answer);
        Assert.Null(session.LastError(session.Meters()[0].Plugin));
        waiting.SetResult(new([], null));
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Text_choices_require_the_capability_and_each_request_checks_enablement_again()
    {
        var entries = new[] { Entry("Zulu", 60, "TEXT"), Entry("Alpha", 60, "text"), Entry("meters", 60, "meters") };
        var calls = new List<string>();
        var session = new PluginSession(() => entries, readText: (p, _) =>
        {
            calls.Add(p.Id);
            return Task.FromResult<TextAnswer>(p.Id == "Alpha" ? new TextAnswer.Success("Plugin title.png", "A\nB")
                : new TextAnswer.Failure(new(PluginErrorKind.ReportedError, "offline")));
        });

        await session.DiscoverAsync(Ct);
        Assert.Equal(["Alpha", "Zulu"], session.TextChoices().Select(p => p.Id));
        Assert.Empty(calls);
        var attachment = Assert.IsType<TextAnswer.Success>((await session.RequestTextAsync("alpha", Ct))?.Answer).ToAttachment();
        Assert.Equal("Plugin title.png", attachment.Name);
        Assert.Equal(AttachmentKind.Text, attachment.Kind);
        Assert.Equal("text/plain", attachment.MimeType);
        Assert.Equal("A\nB", Encoding.UTF8.GetString(attachment.Data));
        Assert.Equal(L.F(Strings.Plugin_ReadFailed, "Zulu", "offline"),
            PluginSession.TextNotice("Zulu", (await session.RequestTextAsync("Zulu", Ct))?.Answer));
        Assert.Equal("offline", session.LastError(entries[0]));
        entries = [];
        Assert.Equal(L.F(Strings.Plugin_TextUnavailable, "Alpha"),
            PluginSession.TextNotice("Alpha", (await session.RequestTextAsync("Alpha", Ct))?.Answer));
        Assert.Equal(["Alpha", "Zulu"], calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_revoked_text_request_cancels_and_discards_its_result(bool disable)
    {
        var entries = new[] { Entry("text", 60, "text") };
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<TextAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new PluginSession(() => entries, readText: (_, ct) =>
        {
            started.SetResult(ct);
            return reply.Task;
        });

        var pending = session.RequestTextAsync("text", Ct);
        var token = await started.Task.WaitAsync(Ct);
        using var registration = token.Register(() => cancelled.TrySetResult());
        if (disable)
        {
            session.SetEnabled([]);
            Assert.True(token.IsCancellationRequested);
        }
        else entries = [];
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        reply.SetResult(new TextAnswer.Success("Too late", "text"));
        Assert.Null(await pending);
        Assert.True(token.IsCancellationRequested);
        Assert.Null((await session.RequestTextAsync("text", Ct))?.Answer);
    }

    [Fact]
    public async Task A_removed_meter_cannot_cache_an_inflight_result()
    {
        var entries = new[] { Entry("meter", 60, "meters") };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<MeterAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new PluginSession(() => entries, readMeters: (_, _) =>
        {
            started.SetResult();
            return reply.Task;
        });

        var pending = session.RefreshMetersAsync(Ct);
        await started.Task.WaitAsync(Ct);
        var removed = entries;
        entries = [];
        reply.SetResult(new([], "late error"));
        await pending;
        entries = removed;
        await session.DiscoverAsync(Ct);
        Assert.Null(session.Meters()[0].Answer);
        Assert.Null(session.LastError(removed[0]));
    }

    [Fact]
    public async Task Meter_throttle_ignores_wall_clock_jumps()
    {
        var clock = new PluginClock();
        var calls = 0;
        var session = new PluginSession(() => [Entry("meter", 60, "meters")], clock, (_, _) =>
        {
            calls++;
            return Task.FromResult<MeterAnswer>(new([], null));
        });

        await session.RefreshMetersAsync(Ct);
        clock.Utc += TimeSpan.FromHours(4);
        clock.Elapsed += TimeSpan.FromSeconds(59);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(1, calls);
        clock.Utc -= TimeSpan.FromHours(8);
        clock.Elapsed += TimeSpan.FromSeconds(1);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_replacement_loses_cached_readings_and_errors_but_keeps_the_throttle()
    {
        var entries = new[] { Entry("meter", 60, "meters") };
        var clock = new PluginClock();
        var calls = 0;
        var session = new PluginSession(() => entries, clock, (_, _) =>
        {
            calls++;
            return Task.FromResult<MeterAnswer>(new([], "from the old plugin"));
        });

        await session.RefreshMetersAsync(Ct);
        Assert.NotNull(session.Meters()[0].Answer);
        Assert.NotNull(session.LastError(entries[0]));
        entries = [entries[0] with { Manifest = entries[0].Manifest! with { Name = "New plugin", Args = ["new"] } }];

        await session.DiscoverAsync(Ct);
        Assert.Null(session.Meters()[0].Answer);
        Assert.Null(session.LastError(entries[0]));
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_text_request_discovers_and_starts_off_the_calling_thread()
    {
        var caller = 0;
        var discoveryThread = 0;
        var launchThread = 0;
        var session = new PluginSession(() =>
        {
            discoveryThread = Environment.CurrentManagedThreadId;
            return [Entry("text", 60, "text")];
        }, readText: (_, _) =>
        {
            launchThread = Environment.CurrentManagedThreadId;
            return Task.FromResult<TextAnswer>(new TextAnswer.Success("Title", "text"));
        });

        await Task.Factory.StartNew(() =>
        {
            caller = Environment.CurrentManagedThreadId;
            session.RequestTextAsync("text", Ct).GetAwaiter().GetResult();
        }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.NotEqual(caller, discoveryThread);
        Assert.NotEqual(caller, launchThread);
    }

    private sealed class PluginClock : TimeProvider
    {
        public DateTimeOffset Utc { get; set; } = DateTimeOffset.UnixEpoch;
        public TimeSpan Elapsed { get; set; }
        public override DateTimeOffset GetUtcNow() => Utc;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }

    [Fact]
    public void Meter_failures_use_one_notice_line()
    {
        Assert.Equal(L.F(Strings.Plugin_ReadFailed, "Example", "nonsense"),
            PluginSession.MeterNotice("Example", new([], "nonsense")));
        Assert.Null(PluginSession.MeterNotice("Example", new([], null)));
        Assert.Null(PluginSession.MeterNotice("Example", null));
    }

    [Fact]
    public void Sample_plan_skips_every_existing_destination_case_insensitively()
    {
        Assert.Equal(["hello", "service-status"], PluginSamples.Plan(
            ["README.md", "hello", "HELLO", "..", "NUL", "service-status", "other"], ["OTHER"]));
    }

    [Theory]
    [InlineData("""{"meters":[{"label":"\ud800"}]}""")]
    [InlineData("""{"meters":[null, {"fraction":0.5}]}""")]
    public void Nonsense_meter_answers_are_failures(string reply)
    {
        var answer = PluginHost.ParseMeters(reply);

        Assert.Empty(answer.Meters);
        Assert.NotNull(answer.Problem);
    }

    [Fact]
    public void A_plugin_button_round_trips_and_never_sends()
    {
        var model = ToolbarModel.Resolve("""
            { "version": 3, "buttons": { "status": { "plugin": "Hello_world", "send": true } } }
            """);
        var button = Assert.Single(model.Buttons);
        Assert.Equal("Hello_world", button.Plugin);
        Assert.False(button.Send);
        Assert.Null(button.Text);
        Assert.Null(button.QuickAction);
        Assert.Equal(button, Assert.Single(ToolbarModel.Resolve(model.ToJson()).Buttons));
        Assert.Equal(CustomProblem.None, ToolbarEditorView.Check(model, button, adding: false));
    }

    [Theory]
    [InlineData("""{"plugin":"../hello"}""")]
    [InlineData("""{"plugin":"hello\n"}""")]
    [InlineData("""{"plugin":"NUL"}""")]
    [InlineData("""{"plugin":true,"text":"hi"}""")]
    [InlineData("""{"plugin":"hello","text":"hi"}""")]
    [InlineData("""{"plugin":"hello","quickAction":"summarize"}""")]
    public void An_invalid_or_conflicting_plugin_action_is_ignored(string action)
    {
        var model = ToolbarModel.Resolve($$"""{ "version": 3, "buttons": { "status": {{action}} } }""");
        Assert.Empty(model.Buttons);
        Assert.NotEmpty(model.Warnings);
    }
}
