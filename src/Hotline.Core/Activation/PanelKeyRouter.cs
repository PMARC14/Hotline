namespace Hotline.Core.Activation;

/// <summary>What a key press in the focused panel does (see <see cref="PanelKeyRouter.Route"/>).</summary>
public abstract record PanelKeyAction
{
    /// <summary>Not a panel shortcut: the key goes on to text editing.</summary>
    public sealed record None : PanelKeyAction;
    /// <summary>Stop the answer being written (Stop has priority, also over Esc hiding the panel).</summary>
    public sealed record Stop : PanelKeyAction;
    /// <summary>Run the toolbar command or custom button with this id.</summary>
    public sealed record Invoke(string Id) : PanelKeyAction;

    public static readonly PanelKeyAction Nothing = new None();
}

/// <summary>
/// Panel shortcuts run before text editing (moved out of ChatPresenter unchanged): nothing while an IME composes (or for its
/// process key), Stop first while an answer is written (repeats included), then the first other shortcut that matches, never
/// for a repeat or with AltGr (Ctrl plus the right Alt key, which types characters on many layouts).
/// </summary>
public static class PanelKeyRouter
{
    /// <summary>VK_PROCESSKEY: the key an IME took.</summary>
    public const uint ProcessKey = 0xE5;

    /// <param name="shortcuts">Command or button id to key text, in priority order (the toolbar's effective shortcuts).</param>
    public static PanelKeyAction Route(uint key, uint originalKey, HotkeyModifiers held, bool repeat, bool rightAltDown, bool composing,
        bool answering, IEnumerable<KeyValuePair<string, string>> shortcuts)
    {
        if (composing || key == ProcessKey || originalKey == ProcessKey) return PanelKeyAction.Nothing;
        var list = shortcuts as IReadOnlyCollection<KeyValuePair<string, string>> ?? shortcuts.ToList();
        if (answering && Hotkey.TryParseShortcut(list.FirstOrDefault(p => p.Key == "stop").Value, out var stop) && stop.Matches(key, held))
            return new PanelKeyAction.Stop();
        if (repeat) return PanelKeyAction.Nothing;
        if (held.HasFlag(HotkeyModifiers.Control) && rightAltDown) return PanelKeyAction.Nothing;
        foreach (var (id, text) in list)
        {
            if (id == "stop") continue;
            if (Hotkey.TryParseToolbarShortcut(text, out var shortcut) && shortcut.Matches(key, held)) return new PanelKeyAction.Invoke(id);
        }
        return PanelKeyAction.Nothing;
    }
}
