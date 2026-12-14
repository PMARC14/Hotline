using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Settings;

public enum UpdateSource { Settings, Automatic }

/// <summary>
/// The single way to change settings at runtime: mutate, normalize, save, notify. Components keep references to
/// the same settings objects, so most changes apply live; Changed lets the UI re-apply appearance.
/// </summary>
public sealed class SettingsService(SettingsStore store, HotlineSettings settings, FileLog log)
{
    public HotlineSettings Current { get; } = settings;
    public IReadOnlyList<string> EnabledPlugins { get; private set; } = Array.AsReadOnly(settings.Plugins.Enabled.ToArray());

    /// <summary>What reading settings.json and the connection files ignored (see <see cref="SettingsStore.SettingsProblems"/>).</summary>
    public IReadOnlyList<string> Problems => store.SettingsProblems;

    /// <summary>Set while settings.json as a whole can't be used; the settings in force are then kept.</summary>
    public string? FileError => store.SettingsError;

    public event Action? Changed;
    public event Action? EnabledPluginsChanged;
    /// <summary>After a save that left something undone (a file that couldn't be backed up or written, two connections for one file): the problems.</summary>
    public event Action<IReadOnlyList<string>>? SaveFailed;
    /// <summary>After a reload from disk: ids of connections whose settings changed or that were removed (their backends restart).</summary>
    public event Action<IReadOnlyList<string>>? ConnectionsChanged;

    /// <summary>
    /// Settings › Advanced › Reset (see <see cref="SettingsReset"/>), applied live. Never throws for a file problem: what could
    /// not be backed up, deleted or written is listed in <see cref="ResetResult.Failed"/>.
    /// </summary>
    public ResetResult Reset(bool everything)
    {
        ResetResult result;
        try { result = SettingsReset.Reset(store, Path.GetDirectoryName(store.FilePath)!, Current, everything, DateTimeOffset.Now); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Error("settings reset failed", ex);
            result = new ResetResult("", [], [ex.GetType().Name]);
        }
        Reload(store.TryRead() ?? store.Load(), force: true); // Load when a scanner held the file a moment
        log.Info($"settings reset ({(everything ? "everything" : "settings")}); backup in {result.Backup}"
                 + (result.Failed.Count > 0 ? $"; {result.Failed.Count} file(s) could not be handled" : ""));
        return result;
    }

    /// <summary>
    /// After Settings › Backup imported files: discards edits a failed save left pending (and queued automatic ones), so they
    /// aren't replayed over the import, and takes the imported files in. When settings.json can't be read yet, the file
    /// watcher's next reload takes them.
    /// </summary>
    public bool TakeImported()
    {
        _importing = false;
        DiscardPending();
        return store.TryRead() is { } read && Reload(read, force: true);
    }

    /// <summary>
    /// Settings › Backup is about to write imported files: until <see cref="TakeImported"/> or <see cref="EndImport"/>, a
    /// reload (the file watcher's) is deferred, so edits a failed save left pending and queued automatic ones aren't replayed
    /// over files the import is still writing.
    /// </summary>
    public void BeginImport() => _importing = true;

    /// <summary>
    /// After an import that was refused, failed or wrote no settings files: resumes reloads and runs the one deferred, keeping
    /// pending edits. Returns false when nothing changed or the import was already taken in.
    /// </summary>
    public bool EndImport()
    {
        if (!_importing) return false;
        _importing = false;
        return store.TryRead() is { } read && Reload(read);
    }

    private void DiscardPending()
    {
        _unsaved = false; _pendingBase = null; _automaticBase = null;
        _automatic.Clear(); _automaticRemoved.Clear(); _pendingRemoved.Clear();
    }

    /// <summary>
    /// Takes settings re-read from disk (the user edited settings.json) into the live objects other components hold.
    /// Returns false (and raises nothing) when nothing changed, e.g. for Hotline's own saves. Always called on the UI thread
    /// (the file watcher's timer, <see cref="Update"/> from Settings, <see cref="Reset"/>), which is why the live connection
    /// list is changed in place. Pending automatic edits replay after a valid read. After a failed save the edits only in
    /// memory replay onto the fresh disk settings (see <see cref="PendingSettings"/>): hand edits are taken in, a pending edit
    /// wins a conflict except over a more restrictive permission, and a connection whose permissions changed is reported in
    /// <see cref="ConnectionsChanged"/> at once. Reset uses force to discard pending edits and take the reset files. Between
    /// <see cref="BeginImport"/> and the import's end it returns false and changes nothing.
    /// </summary>
    public bool Reload(HotlineSettings fromDisk, bool force = false)
    {
        return (!_importing || force) && ReloadNow(fromDisk, force); // during an import: taken in by TakeImported or EndImport
    }

    private bool ReloadNow(HotlineSettings fromDisk, bool force = false)
    {
        var writeVersion = store.WriteVersionFor(Current);
        var baseline = store.BaselineFor(fromDisk);
        if (force) DiscardPending();
        var pending = _unsaved;
        if (pending)
        {
            // Memory already holds the automatic edits: they are replayed as data, never run again.
            var read = fromDisk;
            fromDisk = (_pendingBase ?? PendingSettings.Capture(read)).Replay(Current, read);
            _pendingBase = PendingSettings.Capture(read);
        }
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        string Snapshot(HotlineSettings s) => System.Text.Json.JsonSerializer.Serialize(new
            { Settings = s, Connections = s.Chat.Connections.Select(p => new { p.Id, p.EndpointHasWrongType, Profile = p }) }, options);
        var previous = Snapshot(Current);
        if ((pending || _automatic.Count == 0) && Snapshot(fromDisk) == previous)
        {
            store.AcceptBaseline(Current, baseline);
            if (pending && _automatic.Count > 0) SaveCurrent(_automaticRemoved, baseline, writeVersion);
            PublishPluginEnablement(fromDisk.Plugins.Enabled);
            return false;
        }
        string Connection(ConnectionProfile b) => System.Text.Json.JsonSerializer.Serialize(new { b.EndpointHasWrongType, Profile = b }, options);
        var connections = Current.Chat.Connections.ToDictionary(b => b.Id, Connection, StringComparer.OrdinalIgnoreCase);
        CopyInto(fromDisk.Activation, Current.Activation);
        CopyInto(fromDisk.Diagnostics, Current.Diagnostics);
        CopyInto(fromDisk.Window, Current.Window);
        CopyInto(fromDisk.General, Current.General);
        CopyInto(fromDisk.Tools, Current.Tools);
        CopyInto(fromDisk.Plugins, Current.Plugins);
        PublishPluginEnablement(Current.Plugins.Enabled);
        MergeChat(fromDisk.Chat, Current.Chat);
        Current.SchemaVersion = fromDisk.SchemaVersion;
        store.AcceptBaseline(Current, baseline);
        if (pending) { if (_automatic.Count > 0) SaveCurrent(_automaticRemoved, baseline, writeVersion); }
        else if (_automatic.Count > 0)
        {
            var before = PendingSettings.Capture(Current);
            foreach (var change in _automatic) ApplyAutomatic(change);
            _automaticBase?.RestrictTo(Current, fromDisk); // a permission restricted by hand meanwhile beats a queued grant
            SettingsStore.Normalize(Current);
            SaveCurrent(_automaticRemoved, baseline, writeVersion, before);
        }
        if (Snapshot(Current) == previous) return false;
        var changed = connections.Where(kv => Current.Chat.Connections.FirstOrDefault(b => b.Id.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)) is not { } now
                                         || Connection(now) != kv.Value)
            .Select(kv => kv.Key).ToList();
        Changed?.Invoke();
        if (changed.Count > 0) ConnectionsChanged?.Invoke(changed);
        return true;
    }

    /// <summary>
    /// Chat settings: connections are matched by id and updated in place, so backends, the bottom bar and an open
    /// settings window keep pointing at the live objects. New ones are added, missing ones removed, disk order kept.
    /// </summary>
    private static void MergeChat(ChatSettings from, ChatSettings to)
    {
        var existing = to.Connections.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
        var merged = new List<ConnectionProfile>();
        foreach (var profile in from.Connections)
        {
            if (existing.TryGetValue(profile.Id, out var live))
            {
                CopyInto(profile, live);
                live.EndpointHasWrongType = profile.EndpointHasWrongType; // internal: CopyInto copies public properties only
                merged.Add(live);
            }
            else merged.Add(profile);
        }
        var backends = to.Connections;
        CopyInto(from, to);
        to.Connections = backends; // keep the list instance
        backends.Clear();
        backends.AddRange(merged);
    }

    /// <summary>Copies every property, keeping the target instance (and the same list instance for lists).</summary>
    private static void CopyInto<T>(T from, T to) where T : class
    {
        foreach (var prop in typeof(T).GetProperties().Where(p => p.CanRead && p.CanWrite))
        {
            var value = prop.GetValue(from);
            if (value is System.Collections.IList source && prop.GetValue(to) is System.Collections.IList target)
            {
                target.Clear();
                foreach (var item in source) target.Add(item);
            }
            else prop.SetValue(to, value);
        }
    }

    private bool _importing; // a backup import is writing files: reloads wait for it
    private bool _unsaved; // the last save failed: memory holds edits the disk doesn't, measured from _pendingBase
    private PendingSettings? _pendingBase;
    private PendingSettings? _automaticBase; // memory before the first queued automatic edit
    private readonly List<Action<HotlineSettings>> _automatic = [];
    private readonly HashSet<string> _automaticRemoved = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingRemoved = new(StringComparer.OrdinalIgnoreCase); // removals not yet done on disk

    private void ApplyAutomatic(Action<HotlineSettings> change)
    {
        var before = Current.Chat.Connections.Select(b => b.Id).ToList();
        change(Current);
        SettingsStore.Normalize(Current);
        var kept = Current.Chat.Connections.Select(b => b.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _automaticRemoved.UnionWith(before.Where(id => !kept.Contains(id)));
    }

    /// <summary>
    /// Applies the change in memory and saves it. Returns what the save could not do (empty when all went well); the same list is
    /// raised as <see cref="SaveFailed"/>. Changes apply in memory, except plugin additions that could not be saved.
    /// Automatic changes queue without writing
    /// while settings.json is unreadable; explicit Settings edits retain the backed-up replacement path.
    /// </summary>
    public IReadOnlyList<string> Update(Action<HotlineSettings> change, UpdateSource source = UpdateSource.Settings)
    {
        // A hand edit saved moments ago (settings.json or a connection file) may not have been reloaded yet (the file watcher
        // debounces): take a fresh snapshot in first, so this save doesn't overwrite it or delete a file that was just added.
        var fromDisk = store.TryRead(); // once: it re-reads every connection file
        if ((fromDisk is null || _importing) && source == UpdateSource.Automatic) // an import's files are taken in first
        {
            _automaticBase ??= PendingSettings.Capture(Current);
            ApplyAutomatic(change);
            RevokeDisabledPlugins();
            RemoveUnpublishedPlugins();
            _automatic.Add(change);
            IReadOnlyList<string> deferred = [Strings.Settings_SaveDeferred];
            Changed?.Invoke();
            SaveFailed?.Invoke(deferred);
            return deferred;
        }
        var writeVersion = store.WriteVersionFor(Current);
        var baseline = store.BaselineFor(fromDisk);
        if (fromDisk is not null) ReloadNow(fromDisk);
        var pendingBase = _unsaved ? null : PendingSettings.Capture(Current);
        var before = Current.Chat.Connections.Select(b => b.Id).ToList();
        var endpoints = Current.Chat.Connections.Select(p => (Profile: p, p.Endpoint)).ToList();
        change(Current);
        SettingsStore.Normalize(Current);
        // An endpoint set here replaces one of the wrong type at once, not only after the file watcher re-reads it.
        foreach (var (profile, endpoint) in endpoints)
            if (profile.EndpointHasWrongType && profile.Endpoint != endpoint) profile.EndpointHasWrongType = false;
        // Only a connection the change removed loses its file; one that merely isn't in memory yet is never deleted.
        var kept = Current.Chat.Connections.Select(b => b.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = before.Where(id => !kept.Contains(id)).ToList();
        var problems = SaveCurrent(removed.Concat(_automaticRemoved), baseline, writeVersion, pendingBase);
        Changed?.Invoke();
        return problems;
    }

    /// <param name="pendingBase">What memory held before the edits being saved, kept as the base of pending edits if the save fails.</param>
    private IReadOnlyList<string> SaveCurrent(IEnumerable<string> removed, SettingsBaseline baseline, long writeVersion,
        PendingSettings? pendingBase = null)
    {
        RevokeDisabledPlugins();
        IReadOnlyList<string> problems;
        IReadOnlyDictionary<string, System.Text.Json.JsonElement> written = new Dictionary<string, System.Text.Json.JsonElement>();
        // A removal that failed is retried with every later save until it succeeds; a connection added back stays.
        var alive = Current.Chat.Connections.Select(b => b.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _pendingRemoved.UnionWith(removed);
        _pendingRemoved.RemoveWhere(alive.Contains);
        try
        {
            // A file that differs from its last-written hash is backed up before replacement.
            problems = store.Save(Current, baseline, _pendingRemoved, out written, writeVersion);
            _unsaved = problems.Count > 0; // something was skipped: memory is ahead of the disk
            if (!_unsaved)
            {
                PublishPluginEnablement(Current.Plugins.Enabled);
                _pendingBase = null; _automaticBase = null;
                _automatic.Clear(); _automaticRemoved.Clear(); _pendingRemoved.Clear();
            }
            foreach (var problem in problems) log.Info($"settings: {problem}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unsaved = true;
            log.Error("saving settings failed", ex);
            problems = [ex.GetType().Name];
        }
        if (problems.Count > 0)
        {
            _pendingBase ??= pendingBase;
            // A connection file this save did write holds no pending edit: a hand edit to it from now on is taken in.
            foreach (var (id, model) in written) _pendingBase?.Written(id, model);
            RemoveUnpublishedPlugins();
            SaveFailed?.Invoke(problems);
        }
        return problems;
    }

    private void RevokeDisabledPlugins() =>
        PublishPluginEnablement(EnabledPlugins.Intersect(Current.Plugins.Enabled, StringComparer.OrdinalIgnoreCase));

    private void RemoveUnpublishedPlugins() =>
        Current.Plugins.Enabled.RemoveAll(id => !EnabledPlugins.Contains(id, StringComparer.OrdinalIgnoreCase));

    private void PublishPluginEnablement(IEnumerable<string> enabled)
    {
        var ids = enabled.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (EnabledPlugins.SequenceEqual(ids, StringComparer.OrdinalIgnoreCase)) return;
        EnabledPlugins = Array.AsReadOnly(ids);
        EnabledPluginsChanged?.Invoke();
    }
}
