using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Files;

namespace Hotline.Core.Settings;

/// <summary>
/// Edits a failed save left in memory only, relative to the disk state they were made on. A later read replays them onto the
/// fresh disk settings, so hand edits survive; where both changed one value the edit in memory wins, except permissions,
/// where the more restrictive value wins at once. A connection file the failed save did write counts at what it wrote.
/// </summary>
internal sealed class PendingSettings
{
    private readonly JsonObject _settings;
    private readonly Dictionary<string, JsonObject> _connections;

    private PendingSettings(JsonObject settings, Dictionary<string, JsonObject> connections) =>
        (_settings, _connections) = (settings, connections);

    /// <summary>The state pending edits are measured from: what memory held before them, or the disk just read.</summary>
    internal static PendingSettings Capture(HotlineSettings settings) =>
        new(Model(settings), settings.Chat.Connections.ToDictionary(p => p.Id, Model, StringComparer.OrdinalIgnoreCase));

    /// <summary>Records what a failed save wrote to a connection's file: only edits since then are pending for it.</summary>
    internal void Written(string id, JsonElement model) => _connections[id] = JsonNode.Parse(model.GetRawText())!.AsObject();

    /// <summary>Fresh disk settings with the edits memory made since this base replayed onto them.</summary>
    internal HotlineSettings Replay(HotlineSettings memory, HotlineSettings disk)
    {
        var merged = JsonSerializer.Deserialize<HotlineSettings>(
            JsonMerge.Apply(Model(disk), (JsonObject)_settings.DeepClone(), Model(memory)), SettingsStore.Options)!;
        var connections = new List<ConnectionProfile>();
        var inMemory = memory.Chat.Connections.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var onDisk in disk.Chat.Connections)
        {
            var known = _connections.TryGetValue(onDisk.Id, out var before);
            var live = inMemory.GetValueOrDefault(onDisk.Id);
            if (live is null) { if (!known) connections.Add(onDisk); continue; } // removed in memory, or added by hand
            var profile = JsonSerializer.Deserialize<ConnectionProfile>(
                JsonMerge.Apply(Model(onDisk), (JsonObject)(before ?? new JsonObject()).DeepClone(), Model(live)), SettingsStore.ConnectionOptions)!;
            profile.Id = live.Id;
            if (before is null && onDisk.EndpointHasWrongType) profile.Endpoint = null; // a hand-broken endpoint isn't replaced unseen
            profile.EndpointHasWrongType = onDisk.EndpointHasWrongType && profile.Endpoint == onDisk.Endpoint;
            // Not in the base (the failed save did not write this file, so a hand made it): every restrictive value on disk counts as a hand edit.
            Restrict(profile, onDisk, before is null ? Unrestricted : Profile(before));
            connections.Add(profile);
        }
        // Added in memory and not yet on disk; one that was known but is gone from the disk was deleted by hand.
        connections.AddRange(memory.Chat.Connections.Where(p => !_connections.ContainsKey(p.Id)
            && !disk.Chat.Connections.Any(d => d.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))));
        merged.Chat.Connections = connections;
        Restrict(merged, disk, JsonSerializer.Deserialize<HotlineSettings>(_settings, SettingsStore.Options)!);
        return SettingsStore.Normalize(merged);
    }

    /// <summary>
    /// Applies the permissions restricted on disk since this base to settings that were changed in place (queued automatic
    /// edits re-run onto a fresh read).
    /// </summary>
    internal void RestrictTo(HotlineSettings merged, HotlineSettings disk)
    {
        var onDisk = disk.Chat.Connections.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var profile in merged.Chat.Connections)
            if (onDisk.TryGetValue(profile.Id, out var read))
                Restrict(profile, read, _connections.TryGetValue(profile.Id, out var before) ? Profile(before) : Unrestricted);
        Restrict(merged, disk, JsonSerializer.Deserialize<HotlineSettings>(_settings, SettingsStore.Options)!);
    }

    private static readonly ConnectionProfile Unrestricted = new() { ApproveAllTools = true, Tools = ToolMode.Inherit };

    private static ConnectionProfile Profile(JsonObject model) =>
        JsonSerializer.Deserialize<ConnectionProfile>(model, SettingsStore.ConnectionOptions)!;

    private static JsonObject Model(HotlineSettings s) => JsonSerializer.SerializeToNode(s, SettingsStore.Options)!.AsObject();

    private static JsonObject Model(ConnectionProfile p) => JsonSerializer.SerializeToNode(p, SettingsStore.ConnectionOptions)!.AsObject();

    // A permission changed by hand takes effect even over a pending edit of the same value when it is more restrictive.
    private static void Restrict(ConnectionProfile merged, ConnectionProfile disk, ConnectionProfile before)
    {
        if (disk.ApproveAllTools != before.ApproveAllTools && !disk.ApproveAllTools) merged.ApproveAllTools = false;
        if (disk.Tools != before.Tools && disk.Tools == ToolMode.ChatOnly) merged.Tools = ToolMode.ChatOnly;
    }

    private static void Restrict(HotlineSettings merged, HotlineSettings disk, HotlineSettings before)
    {
        if (disk.Chat.MemoryTool != before.Chat.MemoryTool && Rank(disk.Chat.MemoryTool) > Rank(merged.Chat.MemoryTool))
            merged.Chat.MemoryTool = disk.Chat.MemoryTool;
        // A plugin disabled by hand stays disabled (arrays merge whole, so a pending list would bring it back).
        merged.Plugins.Enabled.RemoveAll(id => before.Plugins.Enabled.Contains(id, StringComparer.OrdinalIgnoreCase)
                                               && !disk.Plugins.Enabled.Contains(id, StringComparer.OrdinalIgnoreCase));
        var rules = merged.Tools.Approvals ??= [];
        foreach (var key in disk.Tools.Approvals.Keys.Union(before.Tools.Approvals?.Keys ?? Enumerable.Empty<string>()).ToArray())
        {
            var now = disk.Tools.Approvals.GetValueOrDefault(key);
            if (now == before.Tools.Approvals?.GetValueOrDefault(key)) continue;
            if (now is null)
            {
                // A rule removed by hand stays removed (no rule asks) unless the pending edit denies.
                if (!rules.TryGetValue(key, out var kept) || Rank(kept) <= Rank("ask")) rules.Remove(key);
            }
            else if (!rules.TryGetValue(key, out var pending) || Rank(now) > Rank(pending)) rules[key] = now;
        }
    }

    private static int Rank(MemoryToolMode mode) => mode switch { MemoryToolMode.Allow => 0, MemoryToolMode.Ask => 1, _ => 2 };

    // As ToolRules reads them: an unknown value denies.
    private static int Rank(string? rule) => rule?.Trim().ToLowerInvariant() switch { "allow" => 0, "ask" => 1, _ => 2 };
}
