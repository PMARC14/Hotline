using System.Collections.Immutable;
using System.Text.Json;
using Hotline.Core.Files;
using Hotline.Core.Text.Localization;
using static Hotline.Core.Settings.SettingsStore;

namespace Hotline.Core.Settings;

internal sealed record SettingsRead(HotlineSettings? Settings, SettingsBaseline? Baseline, string? Error,
    ImmutableArray<string> MainProblems, ImmutableArray<string> ConnectionProblems);

/// <summary>Loads settings and connections without writing.</summary>
internal sealed class SettingsReader(string filePath, string connectionsDirectory, IFileSystem files)
{
    internal SettingsRead Read(bool keepOnFailure, IEnumerable<string> knownPaths)
    {
        var problems = new ReadProblems();
        var snapshots = SettingsSnapshot.Empty.Files.ToBuilder();
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? error = null;
        HotlineSettings? settings = null;
        try
        {
            if (files.FileExists(filePath))
            {
                var snapshot = SettingsFileSnapshot.Capture(files.ReadAllBytes(filePath));
                snapshots[filePath] = snapshot;
                var parsed = ParseSettings(snapshot.Text, problems);
                settings = keepOnFailure && parsed.Failure is not null ? null : parsed.Settings;
                error = parsed.Failure;
            }
            else if (keepOnFailure) error = L.F(Strings.Settings_ProblemUnreadable, FileName, nameof(FileNotFoundException));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { error = L.F(Strings.Settings_ProblemUnreadable, FileName, ex.GetType().Name); }

        if (settings is null && keepOnFailure) return new(null, null, error, [.. problems.All], []);
        settings ??= new HotlineSettings();
        var broken = ImmutableArray.CreateBuilder<string>();
        var connectionProblems = new ReadProblems();
        settings.Chat.Connections = ReadConnections(settings.Chat.Order, knownPaths, snapshots, sources, broken, connectionProblems);
        Normalize(settings);

        var models = SettingsBaseline.Empty.Models.ToBuilder();
        models[filePath] = JsonSerializer.SerializeToElement(settings, Options);
        foreach (var profile in settings.Chat.Connections)
            models[sources[profile.Id]] = JsonSerializer.SerializeToElement(profile, ConnectionOptions);
        var snapshotRead = new SettingsSnapshot(snapshots.ToImmutable(), [.. sources], broken.ToImmutable());
        var baseline = new SettingsBaseline(snapshotRead, models.ToImmutable(), [.. settings.Chat.Connections.Select(p => p.Id)]);
        return new(settings, baseline, error, [.. problems.All], [.. connectionProblems.All]);
    }

    internal static (HotlineSettings? Settings, List<ConnectionProfile>? Legacy, string? Failure) ParseSettings(string text, ReadProblems problems)
    {
        if (!LenientReader.TryParse(text, FileName, out var document, out var failure)) return (null, null, failure);
        using (document)
        {
            var settings = new HotlineSettings();
            var number = ReadVersion(document!.RootElement);
            if (number == 0)
            {
                problems.Add(Strings.Settings_PreFreeze);
                return (settings, null, Strings.Settings_PreFreeze);
            }
            LenientReader.Populate(document.RootElement, settings, FileName, "", problems);
            settings.SchemaVersion = number;
            return (Normalize(settings), null, null);
        }
    }

    internal static ConnectionProfile? ParseConnection(string text, string label, string fileStem, ReadProblems problems,
        out string? failure, bool allowLegacyId = true)
    {
        failure = null;
        if (!ValidConnectionId(fileStem)) { failure = L.F(Strings.Settings_InvalidConnectionId, LenientReader.Quote(fileStem)); return null; }
        if (!LenientReader.TryParse(text, label, out var document, out failure)) return null;
        using (document)
        {
            var root = document!.RootElement;
            var number = ReadVersion(root);
            if (number == 0 || (!allowLegacyId && root.EnumerateObject().Any(p => p.Name.Equals("id", StringComparison.OrdinalIgnoreCase))))
            { failure = Strings.Settings_PreFreeze; return null; }
            var profile = LenientReader.ReadProfile(root, label, problems);
            if (profile is null) { failure = problems.All.LastOrDefault() ?? label; return null; }
            profile.Id = fileStem;
            profile.Version = number;
            if (string.IsNullOrWhiteSpace(profile.Name)) profile.Name = fileStem;
            return profile;
        }
    }

    // A ceiling capped at int32 preserves the newer/current/pre-freeze classification in the typed model.
    internal static int ReadVersion(JsonElement root) => Files.JsonFile.VersionValue(root) is { } number && number >= 1
        ? (int)Math.Min(int.MaxValue, Math.Ceiling(number)) : 0;

    private List<ConnectionProfile> ReadConnections(List<string> order, IEnumerable<string> knownPaths,
        ImmutableDictionary<string, SettingsFileSnapshot>.Builder snapshots, Dictionary<string, string> sources,
        ImmutableArray<string>.Builder broken, ReadProblems problems)
    {
        var profiles = new List<ConnectionProfile>();
        try
        {
            if (files.DirectoryExists(connectionsDirectory))
                foreach (var path in files.EnumerateFiles(connectionsDirectory, "*.json").Order(StringComparer.OrdinalIgnoreCase))
                {
                    var label = $"{ConnectionsFolder}/{Path.GetFileName(path)}";
                    try
                    {
                        var bytes = files.ReadAllBytes(path);
                        var profile = ParseConnection(SettingsFileSnapshot.Decode(bytes), label, Path.GetFileNameWithoutExtension(path), problems, out var failure);
                        if (profile is null || profiles.Any(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase)))
                        {
                            if (failure is not null)
                            { if (!problems.All.Contains(failure)) problems.Add(failure); }
                            else problems.Add(L.F(Strings.Settings_ProblemDuplicateId, label, LenientReader.Quote(profile!.Id)));
                            broken.Add(path);
                            continue;
                        }
                        profiles.Add(profile);
                        sources[profile.Id] = path;
                        snapshots[path] = SettingsFileSnapshot.Capture(bytes);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { problems.Add(L.F(Strings.Settings_ProblemUnreadable, label, ex.GetType().Name)); broken.Add(path); }
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(L.F(Strings.Settings_ProblemUnreadable, ConnectionsFolder, ex.GetType().Name));
            broken.AddRange(knownPaths);
        }
        var rank = order.Select((id, i) => (id, i)).Where(x => !string.IsNullOrWhiteSpace(x.id))
            .GroupBy(x => x.id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        return profiles.OrderBy(p => rank.GetValueOrDefault(p.Id, int.MaxValue)).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
