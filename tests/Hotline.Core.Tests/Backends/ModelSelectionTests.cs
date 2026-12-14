using Hotline.Core.Backends;

namespace Hotline.Core.Tests.Backends;

public sealed class ModelSelectionTests
{
    private static readonly ModelFamily Flash = new("Gemini Flash", [("low", "flash-low"), ("high", "flash-high")]);
    private static readonly ModelFamily Named = new("Standard", [("", "standard-1")]); // named like German "Default"
    private static readonly IReadOnlyList<ModelFamily> Families = [Flash, Named];

    [Fact]
    public void The_default_entry_is_known_by_its_place_not_its_text()
    {
        Assert.Equal((null, "high"), ModelSelection.ForModelPick(true, "Standard", Families, "flash-low", "high", false));
        Assert.Equal(("standard-1", "high"), ModelSelection.ForModelPick(false, "Standard", Families, "flash-low", "high", false));
    }

    [Fact]
    public void A_family_keeps_the_current_level_where_effort_is_part_of_the_model_id()
    {
        var families = new List<ModelFamily> { Flash, new("Gemini Pro", [("low", "pro-low"), ("high", "pro-high")]) };
        Assert.Equal(("pro-high", null), ModelSelection.ForModelPick(false, "Gemini Pro", families, "flash-high", null, true));
        Assert.Equal(("pro-low", null), ModelSelection.ForModelPick(false, "Gemini Pro", families, "typed", "low", true));
    }

    [Fact]
    public void Other_text_is_a_typed_model_id_and_blank_is_default()
    {
        Assert.Equal(("my-model", "low"), ModelSelection.ForModelPick(false, " my-model ", Families, null, "low", false));
        Assert.Equal((null, "low"), ModelSelection.ForModelPick(false, " ", Families, "x", "low", false));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("Standard", true)] // the shown label
    [InlineData("Default", true)] // English, typed in any language
    [InlineData("gpt-5", false)]
    public void Typed_text_can_say_default(string text, bool isDefault) =>
        Assert.Equal(isDefault, ModelSelection.IsDefaultText(text, "Standard"));

    [Fact]
    public void The_effort_default_entry_clears_the_level()
    {
        Assert.Null(ModelSelection.EffortForPick(true, "high"));
        Assert.Equal("high", ModelSelection.EffortForPick(false, "high"));
    }
}
