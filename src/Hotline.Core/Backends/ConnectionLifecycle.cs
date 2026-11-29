using Hotline.Core.Settings;

namespace Hotline.Core.Backends;

/// <summary>
/// Duplicating and removing a connection together with its API key (Credential Locker), moved out of Settings unchanged:
/// a copy gets the source's key under its own id; a removed connection's key is deleted only once settings.json was saved
/// without problems (a failed backup or write keeps the credential for the connection that is still on disk).
/// </summary>
public static class ConnectionLifecycle
{
    /// <param name="update">Applies a change to the settings and saves them (SettingsService.Update); returns the save's problems.</param>
    /// <returns>The copy's id.</returns>
    public static string Duplicate(Func<Action<HotlineSettings>, IReadOnlyList<string>> update, ISecretStore secrets, string sourceId)
    {
        string? copyId = null;
        update(s => copyId = ConnectionEditor.Duplicate(s.Chat, sourceId).Id);
        if (secrets.Get(SecretKeys.ApiKey(sourceId)) is { } key) secrets.Set(SecretKeys.ApiKey(copyId!), key);
        return copyId!;
    }

    /// <returns>The save's problems (empty when it went through).</returns>
    public static IReadOnlyList<string> Remove(Func<Action<HotlineSettings>, IReadOnlyList<string>> update, ISecretStore secrets, string id)
    {
        var problems = update(s => ConnectionEditor.Remove(s.Chat, id));
        if (problems.Count == 0) secrets.Set(SecretKeys.ApiKey(id), null);
        return problems;
    }
}
