using System.Diagnostics;
using Hotline.Core.Text;

namespace Hotline.Core.Tests;

/// <summary>
/// Answers are parsed on the UI thread at every streamed update, so no text a model can write may take seconds (E1). Measured
/// before the fix in Release: 200 k characters of unclosed links 13.6 s, 80,000 short lines 10.5 s. The time bounds are
/// generous (a busy Debug run) and far below the old quadratic times.
/// </summary>
public sealed class MarkdownSpeedTests
{
    private static long Ms(string markdown)
    {
        var sw = Stopwatch.StartNew();
        MarkdownModel.Parse(markdown);
        return sw.ElapsedMilliseconds;
    }

    [Fact]
    public void Links_that_never_close_parse_quickly_as_text()
    {
        var md = string.Concat(Enumerable.Repeat("[a](", 50_000));
        Assert.False(MarkdownModel.ParsesLinks(md));
        Assert.True(Ms(md) < 3000);
    }

    [Fact]
    public void Many_link_openings_for_the_texts_length_parse_without_links()
    {
        var md = string.Concat(Enumerable.Repeat("[a](b ", 16_000)) + new string(')', 16_000); // closed, but not links
        Assert.False(MarkdownModel.ParsesLinks(md));
        Assert.True(Ms(md) < 3000);
    }

    [Fact]
    public void A_real_answer_keeps_its_links()
    {
        var md = string.Concat(Enumerable.Repeat("See [the docs](https://example.com/a) for more about this part of it.\n\n", 1000));
        Assert.True(MarkdownModel.ParsesLinks(md));
        Assert.Equal(1000, MarkdownModel.Parse(md).OfType<MdParagraph>().Count(p => p.Inlines.Any(i => i is MdLink { Url: "https://example.com/a" })));
    }

    [Fact]
    public void A_paragraph_of_many_short_lines_is_joined_in_linear_time()
    {
        var md = string.Concat(Enumerable.Repeat("word\n", 160_000));
        Assert.True(Ms(md) < 3000);
        var text = Assert.IsType<MdText>(Assert.Single(Assert.IsType<MdParagraph>(Assert.Single(MarkdownModel.Parse("a\nb\nc"))).Inlines));
        Assert.Equal("a b c", text.Text);
    }
}
