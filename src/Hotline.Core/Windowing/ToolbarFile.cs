using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Diagnostics;
using Hotline.Core.Files;
using Hotline.Core.State;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Windowing;

public sealed record ToolbarLoad(ToolbarModel Model, string? Error);

/// <summary>Read-only loading and lossless, backed-up saves of toolbar.json v3.</summary>
public static class ToolbarFile
{
    public static ToolbarLoad Load(string path, IFileSystem? fileSystem = null) => Load(path, fileSystem, out _);

    internal static ToolbarLoad Load(string path, IFileSystem? fileSystem, out string? fingerprint)
    {
        fingerprint = null;
        var files = fileSystem ?? new RealFileSystem();
        try
        {
            var (bytes, hash) = ReadSnapshot(files, path);
            fingerprint = hash;
            if (bytes is null) return new(ToolbarModel.Defaults, null);
            var warnings = new List<ConfigWarning>();
            var root = ToolbarModel.Parse(Encoding.UTF8.GetString(bytes), warnings);
            return root is JsonObject obj ? new(ToolbarModel.Resolve(obj, warnings), null) : Unreadable("the file isn't a JSON object");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return Unreadable(ex.Message); }
    }

    private static ToolbarLoad Unreadable(string reason) => new(ToolbarModel.Defaults, L.F(Strings.Bar_Unreadable, reason));

    public static string? Fingerprint(string path, IFileSystem? fileSystem = null)
    {
        var files = fileSystem ?? new RealFileSystem();
        try { return ReadSnapshot(files, path).Hash; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static (byte[]? Bytes, string? Hash) ReadSnapshot(IFileSystem files, string path)
    {
        if (!files.FileExists(path)) return (null, null);
        var bytes = files.ReadAllBytes(path);
        return (bytes, SafeFile.Hash(bytes));
    }

    /// <summary>Applies only typed differences to the disk tree. A no-op preserves the original bytes, including whitespace.</summary>
    /// <param name="backup">The operation's backup set, when the caller writes more files in the same operation (pictures);
    /// otherwise a new one.</param>
    public static string? Save(string path, ToolbarModel model, IFileSystem? fileSystem = null, StateStore? state = null, BackupSet? backup = null) =>
        SaveChecked(path, model, fileSystem, state, backup, expectedHash: null, out _).Error;

    internal static ToolbarSaveResult SaveChecked(string path, ToolbarModel model, IFileSystem? fileSystem, StateStore? state,
        BackupSet? backup, string? expectedHash, out string? savedHash)
    {
        try { return SaveCore(path, model, fileSystem, state, backup, expectedHash, out savedHash); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            savedHash = null;
            return new(ToolbarSaveStatus.Failed, Strings.Bar_WriteFailed);
        }
    }

    /// <summary>The notice for a toolbar.json newer than this version (read as far as understood, never written, and nor are
    /// its pictures); null when it isn't newer or can't be read.</summary>
    public static string? NewerVersionError(string path, IFileSystem? fileSystem = null) => NewerVersionError(path, fileSystem, out _);

    internal static string? NewerVersionError(string path, IFileSystem? fileSystem, out string? fingerprint)
    {
        fingerprint = null;
        var files = fileSystem ?? new RealFileSystem();
        try
        {
            var (bytes, hash) = ReadSnapshot(files, path);
            fingerprint = hash;
            return bytes is not null && JsonFile.ReadVersion(bytes) is { } version && version > ToolbarModel.CurrentVersion
                ? L.F(Strings.Toolbar_NewerVersion, version) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static ToolbarSaveResult SaveCore(string path, ToolbarModel model, IFileSystem? fileSystem, StateStore? state,
        BackupSet? backup, string? expectedHash, out string? savedHash)
    {
        savedHash = null;
        path = Path.GetFullPath(path);
        var files = fileSystem ?? new RealFileSystem();
        var folder = Path.GetDirectoryName(path)!;
        var (original, originalHash) = ReadSnapshot(files, path);
        if (expectedHash is not null && expectedHash != (originalHash ?? ""))
            return new(ToolbarSaveStatus.ChangedOnDisk, Strings.Bar_WriteFailed);
        var bytes = Encoding.UTF8.GetBytes(model.ToJson());
        if (original is not null)
        {
            JsonObject? tree = null;
            try { tree = ToolbarModel.Parse(Encoding.UTF8.GetString(original), []) as JsonObject; }
            catch (JsonException) { }
            if (tree is not null)
            {
                var version = Files.JsonFile.VersionValue(tree);
                if (version > ToolbarModel.CurrentVersion) return new(ToolbarSaveStatus.Failed, L.F(Strings.Toolbar_NewerVersion, version));
                if (version is null || version < ToolbarModel.CurrentVersion) return new(ToolbarSaveStatus.Failed, Strings.Bar_OldVersionUnsupported);
                var before = JsonNode.Parse(ToolbarModel.Resolve(tree, []).ToJson())!.AsObject();
                var after = JsonNode.Parse(model.ToJson())!.AsObject();
                PreserveIdSpelling(tree, before, after);
                var cleared = new List<string>();
                foreach (var (id, value) in before["overrides"]!.AsObject())
                    if (!after["overrides"]!.AsObject().ContainsKey(id) && value is JsonObject)
                    {
                        // Remove the known fields through the merge while retaining any extension fields.
                        after["overrides"]![id] = new JsonObject();
                        cleared.Add(id);
                    }
                var merged = JsonMerge.Apply((JsonObject)tree.DeepClone(), before, after);
                foreach (var id in cleared)
                    if (merged["overrides"]![id] is JsonObject { Count: 0 }) merged["overrides"]!.AsObject().Remove(id);
                bytes = JsonNode.DeepEquals(tree, merged) ? original : Encoding.UTF8.GetBytes(merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        var relative = Path.GetFileName(path);
        var result = new SafeFile(files).Replace(path, bytes, backup ?? new BackupSet(folder, BackupReason.Save, files),
            ToolbarModel.CurrentVersion, state?.GetLastWritten(relative), expectedHash: expectedHash);
        if (result is SafeFileResult.Written or SafeFileResult.Unchanged)
        {
            savedHash = SafeFile.Hash(bytes);
            if (result == SafeFileResult.Written) state?.SetLastWritten(relative, savedHash);
            return new(ToolbarSaveStatus.Saved);
        }
        return result switch
        {
            SafeFileResult.ChangedOnDisk => new(ToolbarSaveStatus.ChangedOnDisk, Strings.Bar_WriteFailed),
            SafeFileResult.NewerVersion => new(ToolbarSaveStatus.Failed, L.F(Strings.Toolbar_NewerVersion, ToolbarModel.CurrentVersion + 1)),
            SafeFileResult.BackupFailed => new(ToolbarSaveStatus.Failed, L.F(Strings.Bar_SaveBackupFailed, Strings.Bar_BackupFailed)),
            _ => new(ToolbarSaveStatus.Failed, Strings.Bar_WriteFailed),
        };
    }

    private static void PreserveIdSpelling(JsonObject tree, JsonObject before, JsonObject after)
    {
        foreach (var section in new[] { "shortcuts", "overrides", "buttons" })
        {
            if (tree[section] is not JsonObject disk) continue;
            foreach (var model in new[] { before, after })
            {
                if (model[section] is not JsonObject map) continue;
                foreach (var (id, value) in map.ToArray())
                {
                    var matches = disk.Select(p => p.Key).Where(k => k.Equals(id, StringComparison.OrdinalIgnoreCase));
                    var spelling = section == "shortcuts" ? matches.LastOrDefault() : matches.FirstOrDefault();
                    if (spelling is null || spelling == id) continue;
                    map.Remove(id);
                    map[spelling] = value;
                }
            }
        }
    }
}
