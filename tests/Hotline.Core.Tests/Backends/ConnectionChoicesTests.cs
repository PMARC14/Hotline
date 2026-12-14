using Hotline.Core.Backends;
using Hotline.Core.Settings;

namespace Hotline.Core.Tests.Backends;

public class ConnectionChoicesTests
{
    [Fact]
    public void First_run_detection_checks_only_local_drive_candidates()
    {
        if (!OperatingSystem.IsWindows()) return;
        var probed = new List<string>();
        var installed = ConnectionChoices.DetectInstalled(path =>
        {
            probed.Add(path);
            return path == @"C:\tools\codex.exe";
        }, @"\\server\home", @"Z:\appdata", @"\\server\tools;Z:\tools;C:\tools", "x64",
            drive => drive == "Z" ? DriveType.Network : DriveType.Fixed);

        Assert.Equal([BackendType.Codex], installed);
        Assert.NotEmpty(probed);
        Assert.All(probed, path => Assert.StartsWith(@"C:\tools\", path));
    }
    [Fact]
    public void The_card_always_lists_all_three_CLIs_in_a_fixed_order()
    {
        Assert.Equal([BackendType.ClaudeCode, BackendType.Codex, BackendType.Antigravity], ConnectionChoices.Plan([]).Select(c => c.Type));
        Assert.Equal(ConnectionChoices.Plan([]).Select(c => c.Type), ConnectionChoices.Plan([BackendType.Antigravity, BackendType.Codex]).Select(c => c.Type));
    }

    [Fact]
    public void Each_CLI_is_marked_installed_or_not()
    {
        var plan = ConnectionChoices.Plan([BackendType.Antigravity, BackendType.ClaudeCode]);
        Assert.Equal([(BackendType.ClaudeCode, true), (BackendType.Codex, false), (BackendType.Antigravity, true)], plan);
        Assert.All(ConnectionChoices.Plan([]), c => Assert.False(c.Installed));
        Assert.All(ConnectionChoices.Plan(ConnectionChoices.Clis), c => Assert.True(c.Installed));
    }

    [Fact]
    public void Only_CLI_connections_are_offered()
        => Assert.All(ConnectionChoices.Clis, t => Assert.True(ConnectionTypes.IsCli(t)));

    [Fact]
    public void An_api_key_can_be_for_each_cloud_service_and_never_a_cli()
    {
        Assert.Equal([BackendType.Anthropic, BackendType.Gemini, BackendType.OpenAiCompatible], ConnectionChoices.ApiKeys);
        Assert.All(ConnectionChoices.ApiKeys, t => Assert.False(ConnectionTypes.IsCli(t)));
        Assert.All(ConnectionChoices.ApiKeys, t => Assert.True(ConnectionTypes.Of(t).Has(ConnectionField.ApiKey) && !ConnectionTypes.Of(t).ApiKeyOptional));
    }
}
