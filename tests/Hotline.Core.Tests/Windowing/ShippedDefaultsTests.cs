using Hotline.Core.Settings;
using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Windowing;

/// <summary>The shipped toolbar and window defaults.</summary>
public sealed class ShippedDefaultsTests
{
    [Fact]
    public void Default_button_rows_are_the_shipped_layout()
    {
        var d = ToolbarModel.Defaults;
        Assert.Equal(["effort"], d.Items(Quadrant.TopLeft));
        Assert.Equal(["model"], d.Items(Quadrant.TopCenter));
        Assert.Equal(["provider"], d.Items(Quadrant.TopRight));
        Assert.Equal(["pin", "copyLastAnswer", "captureWindow", "captureScreen", "captureRegion"], d.Items(Quadrant.BottomLeft));
        Assert.Equal(["prompt", "continueIn"], d.Items(Quadrant.BottomCenter));
        Assert.Equal(["recent", "newChat", "settings"], d.Items(Quadrant.BottomRight));
        Assert.Equal(new ButtonStyle(1, false, false, Fill: true), d.Style);
        Assert.Empty(d.Overrides);
        Assert.All(ToolbarModel.BuiltIn.Where(id => !ToolbarPlan.IsPicker(id)), id => Assert.Equal(1, d.EffectiveStyle(id).Width));
        Assert.Equal((3, 4, 5), (d.EffectiveSpan("effort"), d.EffectiveSpan("model"), d.EffectiveSpan("provider")));
        Assert.Empty(d.Buttons);
        Assert.Equal(3, ToolbarModel.CurrentVersion);
    }

    [Fact]
    public void Default_window_sizes_are_the_shipped_ones()
    {
        var w = new HotlineSettings().Window;
        Assert.Equal((new PanelWidth(40, true), 60.0, 320, 800), (w.Width, w.MaxHeightPercent, w.MinWidth, w.MaxWidth));
        Assert.Equal((0.5, 0.8), (w.Anchor.X, w.Anchor.Y));
    }
}
