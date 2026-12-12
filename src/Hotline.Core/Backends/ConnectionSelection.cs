using Hotline.Core.Settings;

namespace Hotline.Core.Backends;

/// <summary>Chooses the connection to show when the settings list is rebuilt.</summary>
public static class ConnectionSelection
{
    public static string? Resolve(ChatSettings chat, string? selectedId)
    {
        if (chat.Connections.Any(p => string.Equals(p.Id, selectedId, StringComparison.OrdinalIgnoreCase))) return selectedId;
        return chat.Connections.FirstOrDefault(p => string.Equals(p.Id, chat.DefaultBackend, StringComparison.OrdinalIgnoreCase))?.Id
            ?? chat.Connections.FirstOrDefault()?.Id;
    }
}
