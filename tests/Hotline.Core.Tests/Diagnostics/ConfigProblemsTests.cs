using System.Globalization;
using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Tests.Diagnostics;

public class ConfigProblemsTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("a; b; c", new[] { "a", "b", "c" })]
    [InlineData("a; b; c (and 2 more)", new[] { "a", "b", "c", "d", "e" })] // the first three and a count
    public void Summary_lists_up_to_three_problems_and_counts_the_rest(string expected, string[] problems)
        => Assert.Equal(expected, ConfigProblems.Summary(problems));

    [Fact]
    public void A_chosen_number_are_shown_then_the_translated_count()
        => Assert.Equal("a; b (and 3 more)", ConfigProblems.Summary(["a", "b", "c", "d", "e"], 2, "(and {0} more)"));

    [Fact]
    public void Each_problem_is_cleaned_like_a_log_line_and_cut()
    {
        var text = ConfigProblems.Summary(["one\nINFO forged", new string('x', 500)]);
        Assert.DoesNotContain('\n', text);
        Assert.True(text.Length < 400);
        Assert.Contains("…", text);
    }

    [Fact]
    public void The_key_changes_with_the_problems_and_not_with_their_order_of_arrival()
    {
        Assert.Equal(ConfigProblems.Key(null, ["a", "b"]), ConfigProblems.Key(null, ["a", "b"]));
        Assert.NotEqual(ConfigProblems.Key(null, ["a", "b"]), ConfigProblems.Key(null, ["a", "c"]));
        Assert.NotEqual(ConfigProblems.Key(null, new string[0]), ConfigProblems.Key("couldn't be read", new string[0]));
        Assert.Equal("", ConfigProblems.Key(null, new string[0]));
    }

    [Fact]
    public void Warnings_are_keyed_by_code_and_values_so_a_language_change_raises_nothing_new()
    {
        IReadOnlyList<ConfigWarning> problems = [ConfigWarning.Of(nameof(Strings.BarW_Unknown), "bogus"), ConfigWarning.Of(nameof(Strings.BarW_NoItems))];
        var english = ConfigProblems.Key(null, problems);
        Assert.NotEqual(english, ConfigProblems.Key(null, [ConfigWarning.Of(nameof(Strings.BarW_Unknown), "other")]));
        Assert.Equal("", ConfigProblems.Key(null, (IReadOnlyList<ConfigWarning>)[]));
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ja");
            Assert.Equal(english, ConfigProblems.Key(null, problems));
            Assert.Contains(problems[0].Text(), ConfigProblems.Summary(problems)); // shown in the language of the moment
        }
        finally { CultureInfo.CurrentUICulture = before; }
        Assert.Equal($"{problems[0].English}; {problems[1].English}", ConfigProblems.Summary(problems));
    }

    [Fact]
    public void Four_warnings_in_German_are_one_German_notice_with_a_German_count()
    {
        IReadOnlyList<ConfigWarning> problems = [.. Enumerable.Range(1, 4).Select(i => ConfigWarning.Of(nameof(Strings.BarW_Unknown), "x" + i))];
        var before = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de");
            var text = ConfigProblems.Summary(problems);
            Assert.DoesNotContain("(and", text);
            Assert.EndsWith("(und 1 weitere)", text);
        }
        finally { (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = before; }
    }

    [Fact]
    public void Keys_never_collide_whatever_characters_the_values_hold()
    {
        const string Key = nameof(Strings.BarW_TooMany);
        Assert.NotEqual(ConfigWarning.Of(Key, "a\u001fb").Key, ConfigWarning.Of(Key, "a", "b").Key);
        Assert.NotEqual(ConfigWarning.Of(Key, "a\u001fb", "c").Key, ConfigWarning.Of(Key, "a", "b\u001fc").Key);
        var one = ConfigWarning.Of(nameof(Strings.BarW_Unknown), "a");
        var two = ConfigWarning.Of(nameof(Strings.BarW_NoItems));
        Assert.NotEqual(ConfigProblems.Key(null, [one, two]), ConfigProblems.Key(null, [ConfigWarning.Of(nameof(Strings.BarW_Unknown), "a\n" + two.Key)]));
        Assert.NotEqual(ConfigProblems.Key("a\nb", new string[0]), ConfigProblems.Key("a", ["b"]));
        Assert.NotEqual(ConfigWarning.Of(Key, (object?)null).Key, ConfigWarning.Of(Key, "").Key);
    }
}
