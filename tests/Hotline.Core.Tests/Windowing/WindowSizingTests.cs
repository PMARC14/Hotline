using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Windowing;

public class WindowSizingTests
{
    // A 1000×740 DIP window centred in a work area (x, y, width, height) at a display scale.
    [Theory]
    [InlineData(1366, 0, 1366, 720, 1.5, 1366, 0, 1366, 720)]   // scaled settings are clamped to the work area
    [InlineData(1366, 0, 1366, 720, 1.0, 1549, 0, 1000, 720)]   // at 100 % the height is clamped and the width centred
    [InlineData(0, 0, 1920, 1080, 1.0, 460, 170, 1000, 740)]    // centred inside a larger work area
    [InlineData(-1920, -200, 1920, 1040, 1.0, -1460, -50, 1000, 740)] // negative origins
    [InlineData(100, 100, 300, 200, 1.0, 100, 100, 300, 200)]   // a tiny work area is filled
    public void Centered_fits_the_window_into_the_work_area(int x, int y, int width, int height, double scale,
        int ex, int ey, int ewidth, int eheight)
        => Assert.Equal(new RectI(ex, ey, ewidth, eheight), WindowSizing.Centered(new RectI(x, y, width, height), 1000, 740, scale));
}
