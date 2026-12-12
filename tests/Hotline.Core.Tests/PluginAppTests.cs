using System.Text;
using Hotline.Core.Chat;
using Hotline.Core.Plugins;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests;

public sealed class PluginAppTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static PluginEntry Entry(string id, int refreshSeconds, params string[] provides) =>
        new(id, id, new(id, "unused.exe", [], provides, refreshSeconds), null);

    [Fact]
    public async Task Meter_attempts_are_global_throttled_per_plugin_and_keep_failures()
    {
        var clock = DateTimeOffset.UnixEpoch;
        var calls = new List<string>();
        var entries = new[] { Entry("fast", 5, "meters"), Entry("slow", 300, "meters"), Entry("text", 60, "text") };
        var session = new PluginSession(() => entries, () => clock, (p, _) =>
        {
            calls.Add(p.Id);
            return Task.FromResult<MeterAnswer>(p.Id == "fast"
                ? new([], "bad output") : new([new("Good", 0.5, "", null)], null));
        });

        Assert.True(session.HasMeters);
        Assert.Empty(calls);
        await session.RefreshMetersAsync(Ct);
        clock += TimeSpan.FromSeconds(59);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(["fast", "slow"], calls);
        Assert.Equal("bad output", session.LastError("FAST"));
        Assert.Equal("bad output", session.Meters()[0].Answer?.Problem);
        clock += TimeSpan.FromSeconds(1);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(["fast", "slow", "fast"], calls);
        clock += TimeSpan.FromSeconds(240);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(["fast", "slow", "fast", "fast", "slow"], calls);
        entries = [];
        Assert.False(session.HasMeters);
        Assert.Empty(session.Meters());
    }

    [Fact]
    public async Task Inflight_and_cancelled_meter_attempts_count_toward_the_refresh_interval()
    {
        var clock = DateTimeOffset.UnixEpoch;
        using var hidden = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = new TaskCompletionSource<MeterAnswer>();
        var calls = 0;
        var session = new PluginSession(() => [Entry("meter", 60, "meters")], () => clock, (_, ct) =>
        {
            calls++;
            return waiting.Task.WaitAsync(ct);
        });

        var first = session.RefreshMetersAsync(hidden.Token);
        clock += TimeSpan.FromSeconds(60);
        await session.RefreshMetersAsync(Ct);
        Assert.Equal(1, calls);
        await hidden.CancelAsync();
        await first;
        Assert.Null(session.Meters()[0].Answer);
        Assert.Null(session.LastError("meter"));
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

        Assert.Equal(["Alpha", "Zulu"], session.TextChoices().Select(p => p.Id));
        Assert.Empty(calls);
        var attachment = Assert.IsType<TextAnswer.Success>(await session.RequestTextAsync("alpha", Ct)).ToAttachment();
        Assert.Equal("Plugin title.png", attachment.Name);
        Assert.Equal(AttachmentKind.Text, attachment.Kind);
        Assert.Equal("text/plain", attachment.MimeType);
        Assert.Equal("A\nB", Encoding.UTF8.GetString(attachment.Data));
        Assert.Equal(L.F(Strings.Plugin_ReadFailed, "Zulu", "offline"),
            PluginSession.TextNotice("Zulu", await session.RequestTextAsync("Zulu", Ct)));
        Assert.Equal("offline", session.LastError("zulu"));
        entries = [];
        Assert.Equal(L.F(Strings.Plugin_TextUnavailable, "Alpha"),
            PluginSession.TextNotice("Alpha", await session.RequestTextAsync("Alpha", Ct)));
        Assert.Equal(["Alpha", "Zulu"], calls);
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
