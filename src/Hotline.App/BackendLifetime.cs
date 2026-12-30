using Hotline.App.Chat;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.Tools;

namespace Hotline.App;

internal sealed class BackendLifetime(BackendCache backends, Func<bool> isBusy, FileLog log)
{
    private readonly HashSet<string> _pendingInvalidations = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Stops an idle claude or agy once the panel has been hidden, with no answer under way, for chat.cliIdleMinutes.</summary>
    public void WatchIdle(PopupWindow popup, ChatPresenter presenter, Func<int> idleMinutes)
    {
        var timer = popup.DispatcherQueue.CreateTimer();
        timer.IsRepeating = false;
        timer.Tick += async (_, _) =>
        {
            if (popup.IsShown || isBusy()) return; // the next hide, or the end of the answer, starts the wait again
            try { await backends.StopIdleClisAsync(); }
            catch (Exception ex) { log.Error("stopping idle CLIs failed", ex); }
        };
        void Restart()
        {
            timer.Stop();
            if (popup.IsShown || idleMinutes() is not (> 0 and var minutes)) return;
            timer.Interval = TimeSpan.FromMinutes(minutes);
            timer.Start();
        }
        popup.Shown += timer.Stop;
        popup.Hidden += Restart;
        presenter.BusyChanged += busy => { if (!busy) Restart(); };
    }

    public void WatchChanges(ChatController chat, SettingsService settings, ChatPresenter presenter, ProviderBar providerBar)
    {
        // Don't keep an idle CLI session (claude/agy) around after New chat or switching provider.
        var lastBackend = chat.BackendId;
        chat.Event += e => { if (e is ConversationReset) _ = InvalidateBackend(chat.BackendId).AsTask(); };
        settings.Changed += () =>
        {
            if (string.Equals(chat.BackendId, lastBackend, StringComparison.OrdinalIgnoreCase)) return;
            _ = InvalidateBackend(lastBackend).AsTask();
            lastBackend = chat.BackendId;
        };
        presenter.BusyChanged += busy =>
        {
            providerBar.SetEnabled(!busy);
            if (!busy) _ = FlushInvalidationsAsync();
        };
    }

    public ValueTask StopForHandoffAsync(string id) => backends.InvalidateAsync(id);

    /// <summary>
    /// Restarts a connection's backend after its settings change, but never mid-answer: while an answer streams the
    /// restart waits until it finishes (changes apply to the next message).
    /// </summary>
    public ValueTask InvalidateBackend(string id)
    {
        if (isBusy()) { lock (_pendingInvalidations) _pendingInvalidations.Add(id); return ValueTask.CompletedTask; }
        return backends.InvalidateAsync(id);
    }

    private async Task FlushInvalidationsAsync()
    {
        string[] ids;
        lock (_pendingInvalidations) { ids = [.. _pendingInvalidations]; _pendingInvalidations.Clear(); }
        // Start every invalidation before awaiting any: each takes its backend out of the cache at once, so a send right
        // after the answer can't reuse a process launched with permissions since revoked while another one shuts down.
        var stopping = ids.Select(id => (id, task: backends.InvalidateAsync(id).AsTask())).ToList();
        foreach (var (id, task) in stopping)
        {
            try { await task; }
            catch (Exception ex) { log.Error($"restarting backend {id} failed", ex); }
        }
    }

    public void StopToolServers(McpToolHost? toolHost)
    {
        try { if (toolHost is { } host) Task.Run(async () => await host.DisposeAsync()).Wait(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { log.Error("stopping MCP servers failed", ex); }
    }

    public void DisposeForQuit(McpToolHost? toolHost)
    {
        // Both at once: a slow backend shutdown must not use up the time the MCP servers need (they're not in the job).
        try
        {
            Task.Run(() => Task.WhenAll(
                toolHost is null ? Task.CompletedTask : toolHost.DisposeAsync().AsTask(),
                backends.DisposeAllAsync().AsTask())).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) { log.Error("shutdown cleanup failed", ex); } // still exit
    }
}
