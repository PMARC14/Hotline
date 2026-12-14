using Hotline.Core.Text;

namespace Hotline.Core.Tests.Text;

public sealed class SvgSizeTests
{
    [Theory]
    [InlineData("<svg width=\"40\" height=\"40\" viewBox=\"0 0 10 10\">", 40, 40)] // its own size wins
    [InlineData("<svg width='120px' height='60px'>", 120, 60)]
    [InlineData("<svg viewBox=\"0 0 400 200\">", 400, 200)]
    [InlineData("<svg width=\"200\" viewBox=\"0 0 400 100\">", 200, 50)] // the other side from the viewBox's ratio
    [InlineData("<svg height=\"50\" viewBox=\"0,0,400,100\">", 200, 50)]
    [InlineData("<svg width=\"100%\" viewBox=\"0 0 400 200\">", 400, 200)] // % is left to the viewBox
    [InlineData("<svg>", 300, 150)] // the browser default
    [InlineData("<svg width=\"-5\" height=\"abc\">", 300, 150)]
    public void A_drawing_shows_at_its_own_size(string tag, double width, double height) =>
        Assert.Equal((width, height), SvgSize.Display(tag + "</svg>", 1000, 1000));

    [Fact]
    public void A_large_drawing_is_shrunk_uniformly_to_the_box_and_never_enlarged()
    {
        Assert.Equal((600.0, 300.0), SvgSize.Display("<svg viewBox=\"0 0 1200 600\"></svg>", 600, 360));
        Assert.Equal((360.0, 360.0), SvgSize.Display("<svg width=\"5000\" height=\"5000\"></svg>", 600, 360));
        Assert.Equal((40.0, 40.0), SvgSize.Display("<svg width=\"40\" height=\"40\"></svg>", 600, 360));
    }

    [Fact]
    public void It_rasterizes_at_the_shown_size_times_the_scale_so_a_huge_one_stays_small_in_memory()
    {
        Assert.Equal((60, 60), SvgSize.Pixels((40, 40), 1.5));
        var biggest = SvgSize.Pixels(SvgSize.Display("<svg width=\"99999\" height=\"99999\"></svg>", 800, 360), 2);
        Assert.True((long)biggest.Width * biggest.Height * 4 < 5 * 1024 * 1024); // under 5 MB at 200 %
    }

    [Theory]
    [InlineData("width='1e308' viewBox='0 0 1e308 1e308'", 720, 720)]
    [InlineData("height='1e308' viewBox='0 0 1e308 1e308'", 720, 720)]
    [InlineData("width='1e308' viewBox='0 0 1e-308 1e308'", 2, 720)]
    [InlineData("height='1e308' viewBox='0 0 1e308 1e-308'", 1200, 2)]
    [InlineData("height='1e-308' viewBox='0 0 1e308 1e-308'", 1200, 2)]
    public void Extreme_finite_dimensions_rasterize_within_the_display_budget(string attributes, int width, int height)
    {
        var display = SvgSize.Display($"<svg {attributes}></svg>", 600, 360);
        Assert.Equal((width, height), SvgSize.Pixels(display, 2));
    }

    [Fact]
    public void Only_the_svg_tags_own_attributes_count() =>
        Assert.Equal((300.0, 150.0), SvgSize.Display("<svg><rect width=\"900\" height=\"900\"/></svg>", 1000, 1000));
}
