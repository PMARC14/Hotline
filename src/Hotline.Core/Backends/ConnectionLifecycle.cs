using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends;

/// <summary>
/// Duplicates and removes connections. Credentials are copied to a free Locker entry or deleted after a clean save.
/// </summary>
public static class ConnectionLifecycle
{
    /// <param name="update">Applies a change to the settings and saves them (SettingsService.Update); returns the save's problems.</param>
    /// <returns>The copy's id.</returns>
    public static string Duplicate(Func<Action<HotlineSettings>, IReadOnlyList<string>> update, ISecretStore secrets, string sourceId,
        string dataDirectory) => DuplicateWithKey(update, secrets, sourceId, dataDirectory).Id;

    /// <summary><see cref="Duplicate"/>, also saying when the source had an API key the copy didn't get (the save reported a
    /// problem, or a key was already stored under the copy's id), so the person can add it.</summary>
    public static (string Id, bool KeyNotCopied) DuplicateWithKey(Func<Action<HotlineSettings>, IReadOnlyList<string>> update,
        ISecretStore secrets, string sourceId, string dataDirectory)
    {
        string? copyId = null;
        var problems = update(s => copyId = ConnectionEditor.Duplicate(s.Chat, sourceId, ConnectionFileIds(dataDirectory), secrets).Id);
        if (copyId is null || secrets.Get(SecretKeys.ApiKey(sourceId)) is not { } key) return (copyId!, false);
        var destination = SecretKeys.ApiKey(copyId);
        if (problems.Count == 0 && secrets.TryGet(destination, out var existing) && existing is null)
        {
            secrets.Set(destination, key);
            return (copyId, false);
        }
        return (copyId, true);
    }

    private static IEnumerable<string> ConnectionFileIds(string dataDirectory)
    {
        try
        {
            return Directory.GetFiles(Path.Combine(dataDirectory, SettingsStore.ConnectionsFolder), "*.json")
                .Where(path => Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                .Select(path => Path.GetFileNameWithoutExtension(path));
        }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new IOException(L.F(Strings.Settings_ProblemUnreadable, SettingsStore.ConnectionsFolder, ex.GetType().Name)); }
    }

    /// <returns>The save's problems (empty when it went through).</returns>
    public static IReadOnlyList<string> Remove(Func<Action<HotlineSettings>, IReadOnlyList<string>> update, ISecretStore secrets, string id)
    {
        var problems = update(s => ConnectionEditor.Remove(s.Chat, id));
        if (problems.Count == 0) secrets.Set(SecretKeys.ApiKey(id), null);
        return problems;
    }
}
