using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Files;
using Hotline.Core.State;
using Hotline.Core.Text.Localization;
using static Hotline.Core.Settings.SettingsStore;

namespace Hotline.Core.Settings;

internal sealed record SettingsWriteResult(Dictionary<string, string> Sources,
    ImmutableDictionary<string, JsonElement?> Models, ImmutableArray<string> Problems,
    ImmutableArray<string>? Order, int? NewerVersion)
{
    internal bool SettingsSaved => Order.HasValue;

    internal SettingsBaseline Advance(SettingsBaseline baseline)
    {
        var models = baseline.Models.ToBuilder();
        foreach (var (path, model) in Models)
            if (model is { } value) models[path] = value;
            else models.Remove(path);
        return baseline with { Models = models.ToImmutable(), Order = Order ?? baseline.Order };
    }
}

/// <summary>Publishes a settings change with one backup set and checks the expected disk hash on each replacement.</summary>
internal sealed class SettingsWriter(string directory, string filePath, string connectionsDirectory, IFileSystem files, StateStore state)
{
    private readonly SafeFile _writer = new(files);

    internal SettingsWriteResult Write(SettingsChangeSet changes, SettingsBaseline baseline,
        Dictionary<string, string> knownSources, ImmutableArray<string> brokenConnections, Func<DateTime> clock)
    {
        var sources = new Dictionary<string, string>(knownSources, StringComparer.OrdinalIgnoreCase);
        var models = ImmutableDictionary.CreateBuilder<string, JsonElement?>(StringComparer.OrdinalIgnoreCase);
        var problems = ImmutableArray.CreateBuilder<string>();
        var backup = new BackupSet(directory, BackupReason.Save, files, clock);
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int? newerVersion = null;
        bool Broken(string path) => brokenConnections.Contains(path, StringComparer.OrdinalIgnoreCase);

        bool SaveFile(string path, JsonElement model, bool main)
        {
            var before = baseline.Models.TryGetValue(path, out var original) ? ModelTree(original) : null;
            var observed = baseline.Snapshot.Files.GetValueOrDefault(path);
            var result = WriteFile(path, before, model, observed, backup, main);
            if (result.Problem is { } problem) problems.Add(problem);
            if (result.ModelSaved) models[path] = model;
            if (main) newerVersion = result.NewerVersion;
            return result.Problem is null;
        }

        foreach (var profile in changes.Connections)
        {
            var id = profile.Id;
            if (!ValidConnectionId(id))
            { problems.Add(L.F(Strings.Settings_InvalidConnectionId, LenientReader.Quote(id))); continue; }
            var path = sources.GetValueOrDefault(id) ?? Path.Combine(connectionsDirectory, id + ".json");
            if (!claimed.Add(path))
            { problems.Add(L.F(Strings.Settings_ProblemDuplicateId, Path.GetFileName(path), LenientReader.Quote(id))); continue; }
            if (Broken(path))
            { problems.Add(L.F(Strings.Settings_ProblemWriteFailed, Path.GetFileName(path), nameof(InvalidDataException))); continue; }
            if (SaveFile(path, JsonSerializer.SerializeToElement(profile, ConnectionOptions), main: false)) sources[id] = path;
        }

        foreach (var id in changes.Removed)
        {
            if (!sources.TryGetValue(id, out var path)) continue;
            if (DeleteConnection(path, Broken(path), backup) is { } problem) problems.Add(problem);
            else
            {
                sources.Remove(id);
                models[path] = null;
                state.SetLastWritten(Path.GetRelativePath(directory, path), null);
            }
        }

        var saved = problems.Count == 0 && SaveFile(filePath, JsonSerializer.SerializeToElement(changes.Settings, Options), main: true);
        return new(sources, models.ToImmutable(), problems.ToImmutable(), saved ? changes.Order : null, newerVersion);
    }

    private string? DeleteConnection(string path, bool broken, BackupSet backup)
    {
        try
        {
            if (!broken && DiskVersion(path) <= 1)
            {
                if (files.FileExists(path) && !backup.TryBackup(path))
                    return L.F(Strings.Settings_ProblemBackupFailed, Path.GetFileName(path), nameof(IOException));
                files.DeleteFile(path);
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return L.F(Strings.Settings_ProblemDeleteFailed, Path.GetFileName(path));
    }

    private int DiskVersion(string path)
    {
        if (!files.FileExists(path)) return 1;
        using var document = JsonDocument.Parse(SettingsFileSnapshot.Decode(files.ReadAllBytes(path)), SettingsFileSnapshot.ReadOptions);
        return SettingsReader.ReadVersion(document.RootElement);
    }

    private sealed record FileWrite(bool ModelSaved, string? Problem = null, int? NewerVersion = null);

    private FileWrite WriteFile(string path, JsonObject? before, JsonElement model, SettingsFileSnapshot? observed,
        BackupSet backup, bool main)
    {
        var options = main ? Options : ConnectionOptions;
        var after = ModelTree(model);
        var relative = Path.GetRelativePath(directory, path);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                byte[]? original;
                try { original = files.FileExists(path) ? files.ReadAllBytes(path) : null; }
                catch (FileNotFoundException) { original = null; }
                var current = original is null ? null : SettingsFileSnapshot.Capture(original, observed);
                var tree = current?.Tree is { ValueKind: JsonValueKind.Object } root ? ObjectTree(root) : null;
                if (attempt == 0 && before is null && tree is not null) before = InferModel(path, current!.Text, main);

                var unchanged = tree is not null && before is not null && JsonNode.DeepEquals(before, after);
                if (tree is not null)
                {
                    var version = current!.Version;
                    if (version == 0) return new(false, Strings.Settings_PreFreeze);
                    if (version > 1)
                    {
                        // An unedited newer file must not block saving the other files.
                        return new(false, unchanged ? null : L.F(Strings.Settings_NewerVersion, version, 1), version);
                    }
                }

                var bytes = unchanged ? original! : Encoding.UTF8.GetBytes(Merge(tree, before, after, main).ToJsonString(options));
                var result = _writer.Replace(path, bytes, backup, 1, state.GetLastWritten(relative), expectedHash: current?.Hash ?? "");
                if (result == SafeFileResult.ChangedOnDisk && attempt == 0) continue;
                if (result is SafeFileResult.Written or SafeFileResult.Unchanged)
                {
                    if (result == SafeFileResult.Written) state.SetLastWritten(relative, SafeFile.Hash(bytes));
                    return new(true);
                }
                if (result == SafeFileResult.NewerVersion)
                {
                    var version = JsonFile.ReadVersion(original!) ?? 2;
                    return new(false, L.F(Strings.Settings_NewerVersion, version, 1), version);
                }
                return new(false, L.F(result == SafeFileResult.BackupFailed ? Strings.Settings_ProblemBackupFailed : Strings.Settings_ProblemWriteFailed,
                    Path.GetFileName(path), result.ToString()));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(false, L.F(Strings.Settings_ProblemWriteFailed, Path.GetFileName(path), ex.GetType().Name)); }
    }

    private static JsonObject? InferModel(string path, string text, bool main)
    {
        var problems = new ReadProblems();
        if (main) return ModelTree(JsonSerializer.SerializeToElement(ParseSettings(text, problems).Settings ?? new HotlineSettings(), Options));
        var profile = ParseConnection(text, path, Path.GetFileNameWithoutExtension(path), problems, out _);
        return profile is null ? null : ModelTree(JsonSerializer.SerializeToElement(profile, ConnectionOptions));
    }

    private static JsonObject ModelTree(JsonElement model) => JsonNode.Parse(model.GetRawText())!.AsObject();

    private static JsonObject Merge(JsonObject? tree, JsonObject? before, JsonObject after, bool main)
    {
        tree = tree is null ? (JsonObject)after.DeepClone() : JsonMerge.Apply(tree, MatchKeys(before ?? new JsonObject(), tree), MatchKeys(after, tree));
        // A removed approval rule must be absent from the map.
        if (main && before?["tools"]?["approvals"] is JsonObject oldRules && after["tools"]?["approvals"] is JsonObject newRules
            && tree.LastOrDefault(p => p.Key.Equals("tools", StringComparison.OrdinalIgnoreCase)).Value is JsonObject tools
            && tools.LastOrDefault(p => p.Key.Equals("approvals", StringComparison.OrdinalIgnoreCase)).Value is JsonObject rules)
            foreach (var key in oldRules.Select(p => p.Key).Where(key => !newRules.ContainsKey(key)).ToArray()) rules.Remove(key);
        return tree;
    }

    private static JsonNode? RetainedTree(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ObjectTree(element),
        JsonValueKind.Array => new JsonArray(element.EnumerateArray().Select(RetainedTree).ToArray()),
        _ => JsonNode.Parse(element.GetRawText()),
    };

    internal static JsonObject ObjectTree(JsonElement element)
    {
        var tree = new JsonObject();
        foreach (var member in element.EnumerateObject()) tree[member.Name] = RetainedTree(member.Value);
        return tree;
    }

    // Match the reader's field spelling without changing case-sensitive map keys such as tool rules.
    private static JsonObject MatchKeys(JsonObject model, JsonObject tree)
    {
        var matched = new JsonObject();
        foreach (var (key, value) in model)
        {
            var actual = tree.LastOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Key ?? key;
            matched[actual] = key != "approvals" && value is JsonObject child && tree[actual] is JsonObject original
                ? MatchKeys(child, original) : value?.DeepClone();
        }
        return matched;
    }
}
