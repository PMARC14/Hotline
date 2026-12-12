using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Files;
using Hotline.Core.State;
using Hotline.Core.Tools;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Settings;

public static partial class SettingsPackage
{
    /// <summary>
    /// Reads and validates the ticked categories of <paramref name="package"/> without touching the disk, keeping private
    /// copies of the planned bytes and building the execution review for any programs or tool permissions.
    /// </summary>
    public static PreparedImport PrepareImport(string dataDirectory, Stream package, IEnumerable<SettingsCategory> categories,
        ISecretStore secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        var loaded = Read(package);
        if (!loaded.Info.IsValid) return new(secrets, [], [], "", string.Join(" ", loaded.Info.Problems.Take(3)));

        var ticked = categories.ToHashSet();
        var skipped = new List<SkippedFile>();
        var plan = new List<(string Path, string Full, byte[] Data)>();
        string root;
        try { root = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return new(secrets, [], [], "", Strings.Backup_Err_BadFolder); }

        foreach (var (path, data) in loaded.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var known = Classify(path)!.Value; // checked by Read
            if (!ticked.Contains(known.Category)) continue;
            if (Validate(dataDirectory, known.Category, path, data) is { } why) { skipped.Add(new(path, why)); continue; }
            string full;
            try { full = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar))); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { skipped.Add(new(path, "not a usable path")); continue; }
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { skipped.Add(new(path, "outside the settings folder")); continue; }
            // A folder that is really a link could lead anywhere; its files are the user's to place, not an import's.
            if (Path.GetDirectoryName(full) is { } dir && Directory.Exists(dir) && new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
            { skipped.Add(new(path, "its folder is a link")); continue; }
            plan.Add((path, full, data.ToArray()));
        }

        var endpointReview = BuildEndpointReview(plan, secrets, new RealFileSystem());
        return new(secrets, plan, skipped, BuildExecutionReview(root, plan, endpointReview),
            rootDirectory: root, endpointReview: endpointReview);
    }

    /// <summary>
    /// Commits a <see cref="PreparedImport"/> using its validated private bytes. Refuses without writing when
    /// <see cref="PreparedImport.RequiresExecutionConfirmation"/> is true and <paramref name="executionConfirmed"/> is false.
    /// </summary>
    public static ImportResult Import(PreparedImport plan, string backupDirectory,
        bool executionConfirmed = false, DateTimeOffset? now = null, IFileSystem? fileSystem = null, StateStore? state = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Error is { } error) return Failed(error);
        if (plan.RequiresExecutionConfirmation && !executionConfirmed)
            return Failed(Strings.Backup_ExecutionConfirmationRequired);

        var skipped = plan.Skipped.ToList();
        var files = fileSystem ?? new RealFileSystem();
        // A key or connection may have changed while the review was open.
        if (BuildEndpointReview(plan.Files, plan.Secrets, files).Any(p => plan.EndpointReview.GetValueOrDefault(p.Key) != p.Value))
            return Failed(Strings.Backup_ExecutionConfirmationRequired);
        var root = plan.RootDirectory;
        var backup = new BackupSet(root, BackupReason.Import, files, () => (now ?? DateTimeOffset.Now).LocalDateTime);
        var writer = new SafeFile(files);
        const string newerVersion = "newer version left untouched";
        var toolbarPath = Path.Combine(root, "toolbar.json");
        var candidates = plan.Files;
        if (candidates.Any(f => IsToolbar(f.Path)) && ToolbarFile.NewerVersionError(toolbarPath, files) is not null)
        {
            skipped.AddRange(candidates.Where(f => IsToolbar(f.Path)).Select(f => new SkippedFile(f.Path, newerVersion)));
            candidates = candidates.Where(f => !IsToolbar(f.Path)).ToArray();
        }
        // Complete the backup phase before publishing any of the reviewed bytes.
        try
        {
            foreach (var (_, full, _) in candidates)
                if (files.FileExists(full) && !backup.TryBackup(full)) return Failed(Strings.Backup_Err_BackupFailed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Failed(Strings.Backup_Err_BackupFailed); }

        var written = new List<string>();
        var skipIcons = false;
        var checkedIcons = false;
        // Publish the toolbar before its pictures so a newer version detected during the write protects both.
        foreach (var (path, full, data) in candidates.OrderBy(f => f.Path == "toolbar.json" ? "icons/" : f.Path, StringComparer.Ordinal))
        {
            if (IsIcon(path))
            {
                if (!checkedIcons)
                {
                    skipIcons |= ToolbarFile.NewerVersionError(toolbarPath, files) is not null;
                    checkedIcons = true;
                }
                if (skipIcons) { skipped.Add(new(path, newerVersion)); continue; }
            }
            var version = path == "toolbar.json" ? ToolbarModel.CurrentVersion : 1;
            var result = writer.Replace(full, data, backup, version);
            if (result is SafeFileResult.Written or SafeFileResult.Unchanged)
            {
                written.Add(path);
                if (result == SafeFileResult.Written) state?.SetLastWritten(path, SafeFile.Hash(data));
            }
            else
            {
                if (path == "toolbar.json" && result == SafeFileResult.NewerVersion) skipIcons = true;
                skipped.Add(new(path, result == SafeFileResult.NewerVersion ? newerVersion : "couldn't be written (in use or read-only)"));
            }
        }
        written.Sort(StringComparer.Ordinal);
        return new ImportResult(written, skipped, backup.DirectoryPath, null);

        static bool IsIcon(string path) => path.StartsWith("icons/", StringComparison.Ordinal);
        static bool IsToolbar(string path) => path == "toolbar.json" || IsIcon(path);
        static ImportResult Failed(string error) => new([], [], null, error);
    }

    /// <summary>
    /// Writes the ticked categories of a package into <paramref name="dataDirectory"/> when no execution confirmation is
    /// required; refuses without writing when the selected files contain executable configuration.
    /// </summary>
    public static ImportResult Import(string dataDirectory, Stream package, IEnumerable<SettingsCategory> categories,
        string backupDirectory, ISecretStore secrets, DateTimeOffset? now = null) =>
        Import(PrepareImport(dataDirectory, package, categories, secrets), backupDirectory, executionConfirmed: false, now,
            state: new StateStore(Path.Combine(dataDirectory, StateStore.FileName)));

    /// <summary>
    /// The connections just imported that have no API key stored on this PC (keys are never in a package), by id. Connections
    /// that run a CLI, or whose key is optional (a local server), don't count.
    /// </summary>
    public static IReadOnlyList<string> ConnectionsNeedingKey(string dataDirectory, ImportResult result, ISecretStore secrets)
    {
        var ids = new List<string>();
        foreach (var path in result.Written.Where(p => p.StartsWith("connections/", StringComparison.Ordinal)))
        {
            try
            {
                var file = Path.Combine(dataDirectory, path.Replace('/', Path.DirectorySeparatorChar));
                var profile = SettingsStore.ParseConnection(File.ReadAllText(file), path, Path.GetFileNameWithoutExtension(path), new ReadProblems(), out _);
                if (profile is null) continue;
                var id = profile.Id;
                if (ConnectionTypes.IsCli(profile.Type) || ConnectionTypes.Of(profile.Type).ApiKeyOptional) continue;
                if (string.IsNullOrEmpty(secrets.Get(SecretKeys.ApiKey(id)))) ids.Add(id);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return [.. ids.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Checks only the selected package's secret references. Never resolves them into the review or files.</summary>
    public static IReadOnlyList<string> ServersNeedingSecrets(PreparedImport plan, ISecretStore secrets)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, _, data) in plan.Files.Where(f => f.Path == "mcp.json"))
        {
            var config = McpConfig.Parse(DecodeUtf8(data));
            foreach (var server in config.Servers)
                foreach (var value in server.Env.Values)
                    if (McpSecrets.TryParseToken(value, out var name, out _))
                    {
                        try { if (string.IsNullOrEmpty(secrets.Get(McpSecrets.LockerKey(name)))) missing.Add(server.Name); }
                        catch (Exception) { missing.Add(server.Name); }
                    }
        }
        return missing.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
