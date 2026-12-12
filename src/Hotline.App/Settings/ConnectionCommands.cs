using Hotline.Core.Backends;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Settings;

internal sealed class ConnectionCommands(SettingsPageContext context, Func<string, ValueTask> invalidate)
{
    internal void Add(BackendType type, Action<string?> select) => Add(chat => ConnectionEditor.Add(chat, type, context.Secrets), select);

    internal void Add(LocalServer server, Action<string?> select) => Add(chat => ConnectionEditor.Add(chat, server, context.Secrets), select);

    private void Add(Func<ChatSettings, ConnectionProfile> create, Action<string?> select)
    {
        try
        {
            context.Settings.Update(s => select(create(s.Chat).Id));
            context.ShowPage("Connections");
        }
        catch (Exception ex) { context.Fail("adding a connection failed", ex); }
    }

    internal void Duplicate(string id, Action<string?> select)
    {
        try
        {
            var (copy, keyNotCopied) = ConnectionLifecycle.DuplicateWithKey(change => context.Settings.Update(change), context.Secrets, id, context.DataDirectory);
            select(copy);
            context.ShowPage("Connections");
            if (keyNotCopied) context.Banner(Strings.Conn_KeyNotCopied, InfoBarSeverity.Warning);
        }
        catch (Exception ex) { context.Fail("duplicating a connection failed", ex); }
    }

    internal async Task RemoveAsync(ChatSettings chat, string? id, Action<string?> select)
    {
        if (id is null) return;
        bool answer;
        try
        {
            // A connection that vanished during an external reload is simply not removed.
            if (chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } target) return;
            answer = await context.ConfirmAsync(Strings.Conn_RemoveTitle,
                chat.Connections.Count == 1 ? L.F(Strings.Conn_RemoveLast, target.Name) : target.Name,
                Strings.Common_Remove);
        }
        catch (Exception ex) { context.Fail("removing a connection failed", ex); return; }
        if (!answer) return;
        try
        {
            ConnectionLifecycle.Remove(change => context.Settings.Update(change), context.Secrets, id); // a failed backup/save keeps the credential
            select(null);
            context.ShowPage("Connections"); // the old buttons still point at the removed connection
            await invalidate(id);
        }
        catch (Exception ex) { context.Fail("removing a connection failed", ex); }
    }

    internal void SetDefault(string id)
    {
        try { context.Settings.Update(s => ConnectionEditor.SetDefault(s.Chat, id)); context.ShowPage("Connections"); }
        catch (Exception ex) { context.Fail("choosing the default connection failed", ex); }
    }

    internal void Move(string id, int delta)
    {
        try { context.Settings.Update(s => ConnectionEditor.Move(s.Chat, id, delta)); context.ShowPage("Connections"); }
        catch (Exception ex) { context.Fail("moving a connection failed", ex); }
    }

    internal async Task SaveAsync(ConnectionProfile profile, Action<ConnectionProfile> change)
    {
        try
        {
            context.Settings.Update(_ => change(profile));
            await invalidate(profile.Id);
        }
        catch (Exception ex) { context.Fail("saving the connection failed", ex); }
    }

    internal ValueTask InvalidateAsync(string id) => invalidate(id);
}
