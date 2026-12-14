using Hotline.Core.Text;

namespace Hotline.Core.Tests.Text;

public class NotificationTextTests
{
    [Fact]
    public void Snippet_drops_markdown_code_and_math()
    {
        var text = "## Answer\n\n**Yes** — use `git rebase`:\n\n```bash\ngit rebase main\n```\n\n- see [the docs](https://git-scm.com)\n$$x^2$$";
        Assert.Equal("Answer Yes — use git rebase: see the docs", NotificationText.Snippet(text));
    }

    [Fact]
    public void Snippet_keeps_underscores_inside_words_but_drops_emphasis()
    {
        Assert.Equal("set notify_when_done in config_file.json, it matters", NotificationText.Snippet("set `notify_when_done` in config_file.json, _it matters_"));
    }

    [Theory]
    [InlineData("aaaaaaaaaa", 4, "aaaa…")]                 // cut at the limit with an ellipsis
    [InlineData("short", 5, "short")]
    [InlineData("ab\U0001F600cd", 3, "ab…")]              // never cuts an emoji in half
    public void Snippet_is_cut_at_the_limit(string text, int max, string expected)
        => Assert.Equal(expected, NotificationText.Snippet(text, max: max));

    [Fact]
    public void Spoken_keeps_the_words_and_the_code_but_no_marks_or_addresses()
    {
        var text = "## Answer\n\n**Yes**, use `git rebase`:\n\n```bash\ngit rebase main\n```\n\n- see [the docs](https://git-scm.com)";
        Assert.Equal("Answer. Yes, use git rebase: git rebase main. see the docs", NotificationText.Spoken(text, 2000, "(more)"));
    }

    [Fact]
    public void Spoken_keeps_code_as_written_and_pauses_between_lines()
    {
        var text = "Use this:\n\n~~~js\nconst y = a * b || c;\nfns[i](x);\n~~~\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nCall `__init__` then *done*";
        Assert.Equal("Use this: const y = a * b || c; fns[i](x); a b. 1 2. Call __init__ then done",
            NotificationText.Spoken(text, 2000, "(more)"));
    }

    [Fact]
    public void Spoken_stays_fast_on_huge_blank_runs_and_handles_no_room()
    {
        var spoken = "";
        var took = CpuTime.Of(() => spoken = NotificationText.Spoken("a" + new string('\n', 20_000) + "   \n" + "b", 2000, "(more)"));
        Assert.Equal("a b", spoken.Replace(".", ""));
        Assert.True(took < TimeSpan.FromSeconds(1), $"took {took}");
        Assert.Equal("", NotificationText.Spoken("anything", 0, "(more)"));
    }

    [Fact]
    public void Spoken_is_cut_at_a_word_and_says_there_is_more()
    {
        Assert.Equal("one two (continues in the chat)", NotificationText.Spoken("one two three four", 9, "(continues in the chat)"));
        Assert.Equal("short", NotificationText.Spoken("short", 9, "(more)"));
    }

    [Fact]
    public void Snippet_of_nothing_is_empty_and_drops_control_characters()
    {
        Assert.Equal("", NotificationText.Snippet(""));
        Assert.Equal("a b", NotificationText.Snippet("a\u001b[0m b\u0000"));
    }
}
