namespace Hotline.Core.Backends;

/// <summary>
/// What a pick in the bar's model and effort pickers, or the connection editor's model box, saves. The "Default" entry is the
/// list's first item and is known by its place, never by its (translated) text: a model named like it is still that model.
/// Only typed text can say "default" in words: blank, the shown label, or English "Default".
/// </summary>
public static class ModelSelection
{
    /// <summary>Typed text (the editable model box) that means "no override".</summary>
    public static bool IsDefaultText(string? text, string defaultLabel) =>
        string.IsNullOrWhiteSpace(text) || text == defaultLabel || text == "Default";

    /// <summary>
    /// The model and effort a pick in the bar's model picker saves: the default entry clears the model; a family name picks its
    /// model (where effort is part of the model id, the variant nearest the current level, and the separate effort is
    /// cleared); anything else is a typed model id.
    /// </summary>
    public static (string? Model, string? Effort) ForModelPick(bool defaultEntry, string text, IReadOnlyList<ModelFamily> families,
        string? currentModel, string? currentEffort, bool effortInModelId)
    {
        if (defaultEntry || string.IsNullOrWhiteSpace(text)) return (null, currentEffort);
        if (families.FirstOrDefault(f => f.Name == text) is not { } family) return (text.Trim(), currentEffort);
        if (!effortInModelId) return (family.Variants[0].Id, currentEffort); // effort is a separate setting (e.g. Claude Code --effort)
        // Keep the current effort level when switching models (nearest level the new model has).
        var level = ModelFamilies.Locate(families, currentModel)?.Level is { Length: > 0 } l ? l : currentEffort;
        return (ModelFamilies.Resolve(family, level), null); // the level is part of the model id
    }

    /// <summary>The effort level a pick in the effort picker means: null for the default entry.</summary>
    public static string? EffortForPick(bool defaultEntry, string level) => defaultEntry ? null : level;
}
