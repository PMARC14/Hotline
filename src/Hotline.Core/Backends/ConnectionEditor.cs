using System.Text;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends;

/// <summary>Add / duplicate / remove / set-default operations on the configured connections.</summary>
public static class ConnectionEditor
{
    public static ConnectionProfile Add(ChatSettings chat, BackendType type, ISecretStore? secrets = null)
    {
        var info = ConnectionTypes.Of(type);
        return Add(chat, type, info.DefaultName, info.DefaultEndpoint, secrets);
    }

    public static ConnectionProfile Add(ChatSettings chat, LocalServer server, ISecretStore? secrets = null) =>
        Add(chat, BackendType.Local, server.Name, server.Endpoint.AbsoluteUri, secrets);

    public static ConnectionProfile? FindLocal(ChatSettings chat, LocalServer server) =>
        chat.Connections.FirstOrDefault(p => p.Type == BackendType.Local && !p.EndpointHasWrongType &&
            LocalServers.LoopbackEndpoint(Api.ApiCommon.Endpoint(p))?.AbsoluteUri == server.Endpoint.AbsoluteUri);

    private static ConnectionProfile Add(ChatSettings chat, BackendType type, string name, string? endpoint, ISecretStore? secrets)
    {
        var slug = Slug(name);
        var profile = new ConnectionProfile
        {
            Id = UniqueId(chat, slug[..Math.Min(slug.Length, 58)], secrets: secrets), // Leaves room for a numeric suffix.
            Type = type,
            Name = UniqueName(chat, name),
            Endpoint = endpoint,
            Agent = type == BackendType.Antigravity ? AgyProtocol.DefaultAgent : null,
        };
        chat.Connections.Add(profile);
        return profile;
    }

    /// <param name="secrets">When given, an id whose Credential Locker entry holds a key (or can't be read) is skipped, as in Add.</param>
    public static ConnectionProfile Duplicate(ChatSettings chat, string id, IEnumerable<string>? reservedIds = null, ISecretStore? secrets = null)
    {
        var source = Find(chat, id);
        // The copy would lose the invalid value and fall back to the type's default (public) endpoint with the source's key.
        if (source.EndpointHasWrongType)
            throw new InvalidOperationException(L.F(Strings.Api_BadEndpoint, Api.ApiCommon.Name(source), "(not text)"));
        var copy = new ConnectionProfile
        {
            Id = UniqueId(chat, source.Id, reservedIds, secrets), Type = source.Type, Name = UniqueName(chat, source.Name + " (copy)"),
            Model = source.Model, Effort = source.Effort, Endpoint = source.Endpoint, CliPath = source.CliPath,
            Agent = source.Agent, ExtraArgs = source.ExtraArgs is null ? null : [.. source.ExtraArgs], Args = source.Args is null ? null : [.. source.Args], KeepCliSessions = source.KeepCliSessions, KeepInHotline = source.KeepInHotline, AutoUpdate = source.AutoUpdate, MaxTokens = source.MaxTokens, ContextWindow = source.ContextWindow, Temperature = source.Temperature, Images = source.Images, RefusalFallback = source.RefusalFallback, Tools = source.Tools, // ApproveAllTools is never copied: it needs its own confirmation
            WorkingDirectory = source.WorkingDirectory, Prompt = source.Prompt,
            ContinueIn = source.ContinueIn?.Select(target => target with
            {
                ExtensionData = target.ExtensionData is { } data ? new(data, data.Comparer) : null,
            }).ToList(),
        };
        chat.Connections.Insert(chat.Connections.IndexOf(source) + 1, copy);
        return copy;
    }

    /// <summary>
    /// Removes a connection. The default moves to the first remaining one; removing the last leaves none chosen (the
    /// panel then asks for one, as on first run).
    /// </summary>
    public static bool Remove(ChatSettings chat, string id)
    {
        if (chat.Connections.RemoveAll(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        if (string.Equals(chat.DefaultBackend, id, StringComparison.OrdinalIgnoreCase)) chat.DefaultBackend = chat.Connections.FirstOrDefault()?.Id ?? "";
        return true;
    }

    public static void SetDefault(ChatSettings chat, string id) => chat.DefaultBackend = Find(chat, id).Id;

    /// <summary>Moves a connection up (-1) or down (+1) in the Provider dropdown; saved as chat.order. False at either end.</summary>
    public static bool Move(ChatSettings chat, string id, int delta)
    {
        var index = chat.Connections.FindIndex(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        var target = index + delta;
        if (index < 0 || target < 0 || target >= chat.Connections.Count) return false;
        (chat.Connections[index], chat.Connections[target]) = (chat.Connections[target], chat.Connections[index]);
        chat.Order = chat.Connections.Select(b => b.Id).ToList();
        return true;
    }

    private static ConnectionProfile Find(ChatSettings chat, string id) =>
        chat.Connections.FirstOrDefault(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? throw new KeyNotFoundException($"No connection '{id}'.");

    private static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
            sb.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        var slug = string.Join('-', sb.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "connection" : slug;
    }

    private static string UniqueId(ChatSettings chat, string baseId, IEnumerable<string>? reservedIds = null, ISecretStore? secrets = null)
    {
        var used = chat.Connections.Select(b => b.Id).Concat(reservedIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        const int maxFailedLookups = 8;
        var failedLookups = 0;
        for (var i = 1; ; i++)
        {
            var id = i == 1 ? baseId : $"{baseId}-{i}";
            if (used.Contains(id)) continue;
            if (secrets is null) return id;
            if (secrets.TryGet(SecretKeys.ApiKey(id), out var key))
            {
                if (string.IsNullOrEmpty(key)) return id;
                continue;
            }
            // An unreadable entry could contain a key. Stop if the Locker keeps returning failures.
            if (++failedLookups == maxFailedLookups)
                throw new IOException("Could not verify a free connection ID in Credential Locker.");
        }
    }

    private static string UniqueName(ChatSettings chat, string baseName)
    {
        var name = baseName;
        for (var i = 2; chat.Connections.Any(b => b.Name == name); i++) name = $"{baseName} {i}";
        return name;
    }
}
