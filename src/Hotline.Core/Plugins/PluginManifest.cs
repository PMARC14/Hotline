using System.Text.Json;

namespace Hotline.Core.Plugins;

/// <summary>
/// A plugin's <c>plugin.json</c>: what it is called, the program Hotline starts for each request (run in the plugin's folder)
/// and what it provides. Read leniently: a broken file gives a problem to show, never an exception.
/// </summary>
public sealed record PluginManifest(string Name, string Command, IReadOnlyList<string> Args, IReadOnlyList<string> ProvidesList, int RefreshSeconds)
{
    public const int CurrentVersion = 1;
    public const int MinRefreshSeconds = 60, DefaultRefreshSeconds = 120;

    public bool Provides(string what) => ProvidesList.Contains(what, StringComparer.OrdinalIgnoreCase);

    public static (PluginManifest? Manifest, string? Problem) Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "plugin.json is not an object");
            var version = root.TryGetProperty("version", out var v) && v.TryGetInt32(out var n) ? n : 0;
            if (version != CurrentVersion) return (null, $"plugin.json version {version} is not {CurrentVersion}");
            var command = Text(root, "command");
            if (string.IsNullOrWhiteSpace(command)) return (null, "plugin.json has no command");
            var name = Text(root, "name") is { Length: > 0 } given ? given : command;
            var refresh = root.TryGetProperty("refreshSeconds", out var r) && r.TryGetInt32(out var seconds) ? seconds : DefaultRefreshSeconds;
            return (new PluginManifest(Cut(name, 64), command.Trim(), Strings(root, "args"), Strings(root, "provides"),
                Math.Clamp(refresh, MinRefreshSeconds, 24 * 3600)), null);
        }
        catch (JsonException ex) { return (null, $"plugin.json can't be read: {ex.Message}"); }
    }

    private static string? Text(JsonElement o, string key) =>
        o.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static IReadOnlyList<string> Strings(JsonElement o, string key) =>
        o.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>An enabled plugin's folder: its manifest, or why it can't be used.</summary>
public sealed record PluginEntry(string Id, string Folder, PluginManifest? Manifest, string? Problem);

public static class PluginCatalog
{
    /// <summary>
    /// The plugins listed in <c>plugins.enabled</c> that have a folder under <paramref name="pluginsDir"/> (an id is a folder
    /// name, never a path). Nothing else in the folder runs.
    /// </summary>
    public static IReadOnlyList<PluginEntry> Find(string pluginsDir, IEnumerable<string> enabled)
    {
        var found = new List<PluginEntry>();
        foreach (var id in enabled.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id is "." or "..") continue;
            var folder = Path.Combine(pluginsDir, id);
            var file = Path.Combine(folder, "plugin.json");
            if (!File.Exists(file)) continue;
            string json;
            try { json = File.ReadAllText(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { found.Add(new(id, folder, null, $"plugin.json can't be read: {ex.Message}")); continue; }
            var (manifest, problem) = PluginManifest.Parse(json);
            found.Add(new(id, folder, manifest, problem));
        }
        return found;
    }
}
