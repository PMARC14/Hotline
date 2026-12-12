using System.Collections.Immutable;
using System.Text.Json;
using static Hotline.Core.Settings.SettingsStore;

namespace Hotline.Core.Settings;

/// <summary>The typed values and explicit removals to save together.</summary>
internal sealed record SettingsChangeSet(JsonElement Settings, ImmutableArray<SettingsChangeSet.ConnectionEdit> Connections,
    ImmutableArray<string> Removed, ImmutableArray<string> Order)
{
    internal sealed record ConnectionEdit(string Id, JsonElement Model);

    internal static SettingsChangeSet Create(HotlineSettings settings, SettingsBaseline baseline, IEnumerable<string> removed)
    {
        var ids = settings.Chat.Connections.Select(p => p.Id).ToList();
        if (!baseline.Order.SequenceEqual(ids, StringComparer.OrdinalIgnoreCase)) settings.Chat.Order = ids;
        var alive = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(JsonSerializer.SerializeToElement(settings, Options),
            [.. settings.Chat.Connections.Select(p => new ConnectionEdit(p.Id, JsonSerializer.SerializeToElement(p, ConnectionOptions)))],
            [.. removed.Where(id => !alive.Contains(id))], [.. ids]);
    }
}
