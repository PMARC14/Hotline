using Hotline.Core.Activation;

namespace Hotline.Core.Tests.Activation;

/// <summary>hotline://selftest: any web page can open the link, so options that start programs or read other apps need a marker file.</summary>
public class SelfTestOptionsTests
{
    private static Uri Link(string query) => new("hotline://selftest" + query);

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("?selection", new[] { "selection" })]
    [InlineData("?tools&voice", new[] { "tools", "voice" })]
    [InlineData("?TOOLS=1&Tools&x=y", new[] { "tools", "x" })]
    public void Options_are_read_from_the_query(string query, string[] expected) => Assert.Equal(expected, SelfTestOptions.Requested(Link(query)));

    [Fact]
    public void Without_the_marker_file_tools_and_selection_are_refused_but_voice_and_the_plain_test_run()
    {
        var (allowed, refused) = SelfTestOptions.Resolve(Link("?selection&tools&voice"), extrasAllowed: false);
        Assert.Equal(["voice"], allowed);
        Assert.Equal(["selection", "tools"], refused);
        Assert.Empty(SelfTestOptions.Resolve(Link(""), extrasAllowed: false).Refused);
        Assert.Empty(SelfTestOptions.Resolve(null, extrasAllowed: false).Refused);
    }

    [Theory]
    [InlineData("", false, true)]
    [InlineData("?voice", false, true)]
    [InlineData("?tools", false, false)]
    [InlineData("?voice&memory", false, false)]
    [InlineData("?tools&memorykinds", true, true)]
    public void A_link_with_a_refused_option_runs_nothing_else(string query, bool extrasAllowed, bool shouldRun) =>
        Assert.Equal(shouldRun, SelfTestOptions.ShouldRun(SelfTestOptions.Resolve(Link(query), extrasAllowed).Refused));

    [Fact]
    public void With_the_marker_file_everything_runs()
    {
        var (allowed, refused) = SelfTestOptions.Resolve(Link("?selection&tools&voice"), extrasAllowed: true);
        Assert.Equal(["selection", "tools", "voice"], allowed);
        Assert.Empty(refused);
    }

    [Fact]
    public void The_marker_lives_in_the_data_folder() =>
        Assert.Equal(Path.Combine("home", ".hotline", ".allow-selftest-extras"), SelfTestOptions.MarkerPath(Path.Combine("home", ".hotline")));

    // The memory measurements run for minutes and reset the open chat: a web page must not start them.
    [Theory]
    [InlineData("memory")]
    [InlineData("memorykinds")]
    public void Without_the_marker_memory_is_refused_and_other_options_are_unchanged(string option)
    {
        var uri = Link($"?{option}&voice");
        var (allowed, refused) = SelfTestOptions.Resolve(uri, extrasAllowed: false);
        Assert.Equal(SelfTestOptions.Resolve(Link("?voice"), extrasAllowed: false).Allowed, allowed);
        Assert.Equal([option], refused);
        Assert.Equal([option, "voice"], SelfTestOptions.Resolve(uri, extrasAllowed: true).Allowed);
    }
}
