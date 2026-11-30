namespace Hotline.Core.Chat;

/// <summary>
/// What the history list shows (the 🕘 button, Ctrl+↑ and "/resume words" all open it): pinned chats at the top, then the
/// saved chats oldest to newest, the newest next to the message bar. The search words filter it: a chat matches when every
/// word is in its title (any case) or, from the full-text search, in its messages (then the row shows where). It opens on
/// the newest unpinned chat other than the open one.
/// </summary>
public static class HistoryList
{
    /// <param name="Items">Pinned first, then oldest first.</param>
    /// <param name="Selected">Index into <paramref name="Items"/>; -1 when the list is empty.</param>
    /// <param name="Snippets">For chats that matched by their messages only: where (chat id → one line).</param>
    public sealed record View(IReadOnlyList<HistoryStore.Summary> Items, int Selected, IReadOnlyDictionary<string, string> Snippets);

    /// <param name="textMatches">The full-text search's hits for <paramref name="query"/> (HistoryStore.Search), when it has run.</param>
    public static View Build(IEnumerable<HistoryStore.Summary> newestFirst, string? currentId, string query,
        IReadOnlyDictionary<string, string>? textMatches = null)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var snippets = new Dictionary<string, string>();
        var matching = new List<HistoryStore.Summary>();
        foreach (var c in newestFirst)
        {
            if (words.All(w => c.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase))) matching.Add(c);
            else if (textMatches is not null && textMatches.TryGetValue(c.Id, out var snippet))
            {
                matching.Add(c);
                snippets[c.Id] = snippet;
            }
        }
        matching.Reverse();
        var items = matching.Where(c => c.Pinned).Concat(matching.Where(c => !c.Pinned)).ToList();
        var selected = items.FindLastIndex(c => c.Id != currentId && !c.Pinned);
        if (selected < 0) selected = items.FindLastIndex(c => c.Id != currentId);
        if (selected < 0) selected = items.Count - 1; // only the open chat matched (or the list is empty: -1)
        return new View(items, selected, snippets);
    }
}
