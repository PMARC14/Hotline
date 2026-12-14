using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Text;
using Off = Hotline.Core.Text.MarkdownModel.ParsersOff;

namespace Hotline.Core.Tests.Text;

/// <summary>
/// Answers are parsed on the UI thread at every streamed update, so no text a model can write may take seconds (E1). Measured
/// before the fix in Release at about 300 k characters: "&lt;?" 19 s, unclosed links 13.6 s, short lines 10.5 s, "&lt;!A "
/// 9.5 s, "(http://a" 8.6 s, "(www.a_" 6 s. The time bounds are generous (a busy Debug run) and far below the old times.
/// </summary>
[Collection(nameof(TimingTests))]
public sealed class MarkdownSpeedTests
{
    private static string R(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    // CPU time of the parsing thread, not wall-clock time: a busy PC must not fail the bound (see CpuTime).
    private static double Ms(string markdown) => CpuTime.Of(() => MarkdownModel.Parse(markdown)).TotalMilliseconds;

    public static TheoryData<string, string, Off> Adversarial => new()
    {
        { "unclosed links", R("[a](", 50_000), Off.Links },
        { "closed but not links", R("[a](b ", 16_000) + new string(')', 16_000), Off.Links },
        { "processing instructions", "x " + R("<?", 150_000), Off.Html },
        { "declarations", "x " + R("<!A ", 75_000), Off.Html },
        { "tags", "x" + R("<b>", 100_000), Off.Html },
        { "bare urls", R("(http://a", 30_000), Off.BareUrls },
        { "www", R("(www.a_", 40_000), Off.BareUrls },
    };

    [Theory]
    [MemberData(nameof(Adversarial))]
    public void Openings_that_make_a_parser_rescan_turn_it_off_and_parse_quickly(string shape, string markdown, Off off)
    {
        Assert.True(MarkdownModel.Guard(markdown).HasFlag(off), shape);
        Assert.True(Ms(markdown) < 3000, shape);
    }

    [Fact]
    public void A_real_answer_keeps_its_links_tags_and_urls()
    {
        var md = R("See [the docs](https://example.com/a), <kbd>Ctrl</kbd> and www.example.com for more about it.\n\n", 1000);
        Assert.Equal(Off.None, MarkdownModel.Guard(md));
        var paragraphs = MarkdownModel.Parse(md).OfType<MdParagraph>().ToList();
        Assert.Equal(1000, paragraphs.Count(p => p.Inlines.Any(i => i is MdLink { Url: "https://example.com/a" })));
        Assert.All(paragraphs, p => Assert.Contains(p.Inlines, i => i is MdText { Text: "Ctrl", Style: MdStyle.Code }));
    }

    [Fact]
    public void A_paragraph_of_many_short_lines_is_joined_in_linear_time()
    {
        Assert.True(Ms(R("word\n", 160_000)) < 3000);
        var text = Assert.IsType<MdText>(Assert.Single(Assert.IsType<MdParagraph>(Assert.Single(MarkdownModel.Parse("a\nb\nc"))).Inlines));
        Assert.Equal("a b c", text.Text);
    }

    [Fact]
    public void Nested_known_tags_still_style_their_text_and_a_stray_close_does_not_unbalance_them()
    {
        var inlines = Assert.IsType<MdParagraph>(Assert.Single(MarkdownModel.Parse("x </b><b><i>both</i> bold</b> plain"))).Inlines;
        Assert.Contains(inlines, i => i is MdText { Text: "both", Style: MdStyle.Bold | MdStyle.Italic });
        Assert.Contains(inlines, i => i is MdText { Text: " bold", Style: MdStyle.Bold });
        Assert.Contains(inlines, i => i is MdText { Text: " plain", Style: MdStyle.None });
    }

    [Fact]
    public void Malformed_wrapper_html_parses_quickly()
    {
        var md = "<div>" + string.Concat(Enumerable.Repeat(" <p> \n", 3000)) + "<!-- never closed " + new string(' ', 5000) + "x";
        var took = CpuTime.Of(() => MarkdownModel.Parse(md));
        Assert.True(took < TimeSpan.FromSeconds(2), $"took {took}");
    }
}
