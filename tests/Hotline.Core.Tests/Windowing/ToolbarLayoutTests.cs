using Hotline.Core.Windowing;

namespace Hotline.Core.Tests.Windowing;

public class ToolbarLayoutTests
{
    private static readonly PickerSpec[] Pickers =
    [
        new("effort", 76, 60), new("model", 160, 90), new("provider", 140, 80),
    ];
    private static readonly string[] HideOrder = ["effort", "provider", "model"];
    private const double Fixed = 5 * 36; // pin, 2 captures, prompt, new chat, settings... (any fixed total)
    private const double Gap = 4;

    private static double Used(IReadOnlyDictionary<string, double> w) => w.Values.Sum() + Gap * w.Values.Count(v => v > 0);

    [Theory]
    [InlineData(350, 100, 200, 50)]
    [InlineData(353, 101, 202, 50)]
    [InlineData(353.9, 101, 202, 50)]
    [InlineData(200, 58, 114, 28)]
    [InlineData(120, 40, 60, 20)]
    [InlineData(100, 40, 40, 20)]
    [InlineData(99, 40, 40, 20)] // the documented overshoot: minima still hold
    public void Fill_shares_room_with_floors_and_whole_DIP_remainders_from_the_left(double room, double first, double second, double third)
    {
        var widths = ToolbarLayout.Fill(room, [(1, 40), (2, 40), (0.5, 20)]);
        Assert.Equal([first, second, third], widths);
        Assert.Equal(Math.Max(100, Math.Floor(room)), widths.Sum());
    }

    [Theory]
    [InlineData(double.NaN, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    [InlineData(100, 0)] // no shares: nothing can grow
    public void Fill_keeps_finite_minima_for_bad_room_or_no_shares(double room, double shares) =>
        Assert.Equal([40.0], ToolbarLayout.Fill(room, [(shares, 40)]));

    [Fact]
    public void Fill_of_no_items_is_empty() => Assert.Empty(ToolbarLayout.Fill(500, []));

    [Fact]
    public void Wide_bar_gets_preferred_widths()
    {
        var w = ToolbarLayout.Compute(1000, Fixed, Gap, Pickers, HideOrder);
        Assert.Equal((76.0, 160.0, 140.0), (w["effort"], w["model"], w["provider"]));
    }

    [Theory]
    [InlineData(300)]
    [InlineData(420)]
    [InlineData(480)]
    [InlineData(520)]
    [InlineData(600)]
    [InlineData(560)]
    [InlineData(100)]
    public void Pickers_never_take_the_fixed_buttons_space(double bar)
    {
        var w = ToolbarLayout.Compute(bar, Fixed, Gap, Pickers, HideOrder);
        Assert.True(Used(w) <= Math.Max(0, bar - Fixed) + 0.001, $"used {Used(w)} of {bar - Fixed}");
        foreach (var p in Pickers) Assert.True(w[p.Name] == 0 || w[p.Name] >= p.Min, p.Name);
    }

    [Fact]
    public void Narrow_bar_hides_effort_first_then_provider_and_keeps_model()
    {
        var mid = ToolbarLayout.Compute(Fixed + 200, Fixed, Gap, Pickers, HideOrder);
        Assert.Equal(0, mid["effort"]);
        Assert.True(mid["model"] > 0 && mid["provider"] > 0);
        var narrow = ToolbarLayout.Compute(Fixed + 120, Fixed, Gap, Pickers, HideOrder);
        Assert.Equal((0.0, 0.0), (narrow["effort"], narrow["provider"]));
        Assert.True(narrow["model"] >= 90);
    }

    [Fact]
    public void Unavailable_picker_takes_no_space()
    {
        var specs = new[] { Pickers[0] with { Available = false }, Pickers[1], Pickers[2] };
        var w = ToolbarLayout.Compute(1000, Fixed, Gap, specs, HideOrder);
        Assert.Equal(0, w["effort"]);
        Assert.Equal(160, w["model"]);
    }

    [Fact]
    public void Shrinking_is_monotonic()
    {
        double? last = null;
        for (var bar = 1000.0; bar >= Fixed; bar -= 7)
        {
            var used = Used(ToolbarLayout.Compute(bar, Fixed, Gap, Pickers, HideOrder));
            if (last is { } l) Assert.True(used <= l + 0.001, $"grew at {bar}");
            last = used;
        }
    }

    [Fact]
    public void Spare_room_grows_pickers_up_to_their_maximum()
    {
        PickerSpec[] growing = [new("effort", 76, 60, Max: 100), new("model", 160, 90, Max: 260), new("provider", 140, 80, Max: 240)];
        var some = ToolbarLayout.Compute(Fixed + 376 + 3 * Gap + 100, Fixed, Gap, growing, HideOrder); // 100 spare
        Assert.True(some["model"] > 160 && some["provider"] > 140 && some["effort"] >= 76);
        Assert.True(Used(some) <= 376 + 100 + 3 * Gap + 0.001);
        var lots = ToolbarLayout.Compute(5000, Fixed, Gap, growing, HideOrder);
        Assert.Equal((100.0, 260.0, 240.0), (lots["effort"], lots["model"], lots["provider"]));
    }
}
