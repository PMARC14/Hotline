using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hotline.Core.Files;
using Hotline.Core.State;

namespace Hotline.Core.Settings;

/// <summary>Read-only loading and lossless, backed-up edits of settings and connection v1 files.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json", ConnectionsFolder = "connections";
    private readonly string _directory;
    private readonly SettingsReader _reader;
    private readonly SettingsWriter _writer;
    private readonly object _gate = new();
    private sealed record TrackedBaseline(SettingsBaseline Baseline, long WriteVersion = 0);
    private readonly ConditionalWeakTable<HotlineSettings, TrackedBaseline> _baselines = new();
    private SettingsBaseline _latest = SettingsBaseline.Empty;
    // A source stays owned until a deletion succeeds, even when a reload cannot see it.
    private Dictionary<string, string> _sources = new(StringComparer.OrdinalIgnoreCase);
    private ImmutableArray<string> _mainProblems = [], _connectionProblems = [], _writeProblems = [];

    public SettingsStore(string directory, IFileSystem? fileSystem = null, StateStore? state = null)
    {
        _directory = Path.GetFullPath(directory);
        var files = fileSystem ?? new RealFileSystem();
        State = state ?? new StateStore(Path.Combine(_directory, StateStore.FileName)); // the app passes its one instance
        _reader = new SettingsReader(FilePath, ConnectionsDirectory, files);
        _writer = new SettingsWriter(_directory, FilePath, ConnectionsDirectory, files, State);
    }

    /// <summary>The <c>state.json</c> store this settings store records <c>lastWritten</c> hashes in; reset and import use the same one.</summary>
    public StateStore State { get; }

    public string FilePath => Path.Combine(_directory, FileName);
    public string ConnectionsDirectory => Path.Combine(_directory, ConnectionsFolder);
    public IReadOnlyList<string> BrokenConnectionFiles => _latest.Snapshot.BrokenConnections;
    public int? NewerVersionFile { get; private set; }
    public string? SettingsError { get; private set; }
    public bool SettingsFileDamaged => SettingsError is not null || _mainProblems.Length > 0;
    public IReadOnlyList<string> SettingsProblems => [.. _mainProblems, .. _connectionProblems, .. _writeProblems];
    public IReadOnlyList<string> WriteProblems => _writeProblems;
    public IReadOnlyCollection<string> KnownConnectionIds => [.. _sources.Keys];
    public string? SourcePath(string id) => _sources.GetValueOrDefault(id);
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    internal static readonly JsonSerializerOptions Options = CreateOptions();
    internal static readonly JsonSerializerOptions ConnectionOptions = CreateOptions(omitNull: true);
    private static JsonSerializerOptions CreateOptions(bool omitNull = false) => new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        DefaultIgnoreCondition = omitNull ? JsonIgnoreCondition.WhenWritingNull : JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) },
    };

    public HotlineSettings Load() => Read(keepOnFailure: false)!;
    public HotlineSettings? TryRead() => Read(keepOnFailure: true);

    private HotlineSettings? Read(bool keepOnFailure)
    {
        lock (_gate)
        {
            var read = _reader.Read(keepOnFailure, _sources.Values);
            _mainProblems = read.MainProblems;
            SettingsError = read.Error;
            NewerVersionFile = null;
            if (read.Settings is not { } settings || read.Baseline is not { } baseline) return null;

            NewerVersionFile = settings.SchemaVersion > HotlineSettings.CurrentSchemaVersion ? settings.SchemaVersion : null;
            _connectionProblems = read.ConnectionProblems;
            foreach (var (id, path) in baseline.Snapshot.Sources) _sources[id] = path;
            _latest = baseline with { Models = _latest.Models.SetItems(baseline.Models) };
            _baselines.Add(settings, new(_latest));
            return settings;
        }
    }

    internal SettingsBaseline BaselineFor(HotlineSettings? settings)
    {
        lock (_gate) return TrackedBaselineFor(settings)?.Baseline ?? _latest;
    }

    internal long WriteVersionFor(HotlineSettings settings)
    {
        lock (_gate) return TrackedBaselineFor(settings)?.WriteVersion ?? 0;
    }

    internal void AcceptBaseline(HotlineSettings settings, SettingsBaseline baseline)
    {
        lock (_gate) _baselines.AddOrUpdate(settings, new(baseline, TrackedBaselineFor(settings)?.WriteVersion ?? 0));
    }

    private TrackedBaseline? TrackedBaselineFor(HotlineSettings? settings) =>
        settings is not null && _baselines.TryGetValue(settings, out var tracked) ? tracked : null;

    public void Save(HotlineSettings settings, IEnumerable<string>? removed = null)
    {
        lock (_gate) Save(settings, BaselineFor(settings), removed, out _);
    }

    /// <param name="writtenConnections">Connection id to the model its file now holds, for each connection file this save wrote
    /// (or found already equal), also when another file then failed.</param>
    internal IReadOnlyList<string> Save(HotlineSettings settings, SettingsBaseline baseline, IEnumerable<string>? removed,
        out IReadOnlyDictionary<string, JsonElement> writtenConnections, long? expectedWriteVersion = null)
    {
        lock (_gate)
        {
            var tracked = TrackedBaselineFor(settings);
            // A nested save to this object advances its merge base. Reads keep the update's original base.
            if (tracked is not null && expectedWriteVersion is { } expected && tracked.WriteVersion != expected)
                baseline = tracked.Baseline;
            _writeProblems = [];
            var changes = SettingsChangeSet.Create(settings, baseline, removed ?? _sources.Keys);
            var result = _writer.Write(changes, baseline, _sources, _latest.Snapshot.BrokenConnections, Clock);
            _writeProblems = result.Problems;
            writtenConnections = result.Sources
                .Where(source => result.Models.TryGetValue(source.Value, out var model) && model is not null)
                .ToDictionary(source => source.Key, source => result.Models[source.Value]!.Value, StringComparer.OrdinalIgnoreCase);
            _sources = result.Sources;
            _latest = result.Advance(_latest);
            var writeVersion = tracked?.WriteVersion ?? 0;
            if (result.Models.Count > 0) writeVersion++;
            _baselines.AddOrUpdate(settings, new(result.Advance(baseline), writeVersion));
            if (result.SettingsSaved) SettingsError = null;
            if (result.NewerVersion is { } version) NewerVersionFile = version;
            return result.Problems;
        }
    }

    internal static (HotlineSettings? Settings, List<ConnectionProfile>? Legacy, string? Failure) ParseSettings(
        string text, ReadProblems problems) => SettingsReader.ParseSettings(text, problems);

    internal static ConnectionProfile? ParseConnection(string text, string label, string fileStem, ReadProblems problems,
        out string? failure, bool allowLegacyId = true) =>
        SettingsReader.ParseConnection(text, label, fileStem, problems, out failure, allowLegacyId);

    public static string Serialize(HotlineSettings settings) => JsonSerializer.Serialize(settings, Options);

    public string ConnectionPath(string id) => ValidConnectionId(id) ? Path.Combine(ConnectionsDirectory, id + ".json")
        : throw new ArgumentException("Invalid connection id.", nameof(id));

    public static bool ValidConnectionId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || id is "." or ".." || id.EndsWith('.')
            || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '.' and not '_' and not '-')) return false;
        var stem = id.Split('.')[0];
        return !new[] { "CON", "PRN", "AUX", "NUL" }.Contains(stem, StringComparer.OrdinalIgnoreCase)
            && !(stem.Length == 4 && stem[3] is >= '1' and <= '9'
                && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)));
    }

    public static HotlineSettings Normalize(HotlineSettings s)
    {
        s.General ??= new(); s.Activation ??= new(); s.Window ??= new(); s.Diagnostics ??= new(); s.Chat ??= new(); s.Tools ??= new(); s.Plugins ??= new();
        s.Chat.Connections = (s.Chat.Connections ?? []).Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Id)).DistinctBy(b => b.Id, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var b in s.Chat.Connections)
        {
            if (string.IsNullOrWhiteSpace(b.Name)) b.Name = b.Id;
            if (b.MaxTokens is { } max) b.MaxTokens = max < 1 ? null : Math.Min(max, 1_000_000);
            if (b.ContextWindow is { } window) b.ContextWindow = window < 1_000 ? null : Math.Min(window, 100_000_000);
            if (b.Temperature is { } t) b.Temperature = double.IsFinite(t) ? Math.Clamp(t, 0, 2) : null;
        }
        s.Chat.Order ??= [];
        s.Chat.DefaultBackend ??= SettingsDefaults.Get<string>("chat", "defaultConnection");
        s.Chat.DefaultBackend = s.Chat.Connections.FirstOrDefault(b => b.Id.Equals(s.Chat.DefaultBackend, StringComparison.OrdinalIgnoreCase))?.Id ?? s.Chat.DefaultBackend;
        s.Tools.Approvals ??= [];
        s.Plugins.Enabled = (s.Plugins.Enabled ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
        s.Window.Anchor ??= new();
        foreach (var section in new object[] { s.Chat, s.Window, s.Window.Anchor })
            foreach (var property in section.GetType().GetProperties().Where(p => p.CanWrite))
                if (SettingsRanges.All.TryGetValue($"{section.GetType().Name}.{property.Name}", out var range) && property.GetValue(section) is { } value)
                {
                    if (value is int i) property.SetValue(section, range.Clamp(i));
                    else if (value is double d) property.SetValue(section, range.ClampFinite(d));
                }
        s.Window.MaxWidth = Math.Max(s.Window.MinWidth, s.Window.MaxWidth);
        return s;
    }
}
