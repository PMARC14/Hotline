using Hotline.Core.Backends;
using Hotline.Core.Plugins;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Settings;

/// <summary>What a backup package can hold (Settings › Backup). Each is a tick box.</summary>
public enum SettingsCategory { Settings, Toolbar, Mcp, Sounds, Connections, Actions, Prompts }

/// <summary>A file left out of an export or import, with the reason (a plain English note, never the file's content).</summary>
public sealed record SkippedFile(string Path, string Reason)
{
    /// <summary>The reason in the interface language (<see cref="Reason"/> stays English: it is what the log gets).</summary>
    public string Text => SkipReasons.Keys.TryGetValue(Reason, out var key) ? L.Get(key) : Reason;
}

/// <summary>The skip reasons and their resource keys.</summary>
public static class SkipReasons
{
    public const string FolderUnreadable = "couldn't be listed";

    public static readonly Dictionary<string, string> Keys = new()
    {
        ["too many files"] = nameof(Strings.Backup_Why_TooMany),
        ["a link, not a file"] = nameof(Strings.Backup_Why_Link),
        ["larger than 8 MB"] = nameof(Strings.Backup_Why_Big),
        ["the backup would pass 64 MB"] = nameof(Strings.Backup_Why_Total),
        ["couldn't be read"] = nameof(Strings.Backup_Why_Unreadable),
        ["not a name a backup can hold"] = nameof(Strings.Backup_Why_BadName),
        [FolderUnreadable] = nameof(Strings.Backup_Why_Folder),
        ["not a usable path"] = nameof(Strings.Backup_Why_BadPath),
        ["outside the settings folder"] = nameof(Strings.Backup_Why_Outside),
        ["its folder is a link"] = nameof(Strings.Backup_Why_FolderLink),
        ["couldn't be written (in use or read-only)"] = nameof(Strings.Backup_Why_Locked),
        ["not a .wav sound"] = nameof(Strings.Backup_Why_NotWav),
        ["not a usable picture (PNG, 16-256 px)"] = nameof(Strings.Backup_Why_NotPng),
        ["not a text file"] = nameof(Strings.Backup_Why_NotText),
        ["not readable as settings"] = nameof(Strings.Backup_Why_NotSettings),
        ["not a JSON object"] = nameof(Strings.Backup_Why_NotObject),
        ["not readable"] = nameof(Strings.Backup_Why_NotReadable),
        ["larger than a quick action can be (64 KB)"] = nameof(Strings.Backup_Why_ActionBig),
        ["not readable as a connection"] = nameof(Strings.Backup_Why_NotConnection),
        ["newer version left untouched"] = nameof(Strings.Backup_NewerFile),
    };
}

public sealed record ExportEnvEntry(string Server, string EnvKey);
public sealed record ExportResult(int FileCount, IReadOnlyList<SkippedFile> Skipped)
{
    public IReadOnlyList<ExportEnvEntry> PlaintextEnv { get; init; } = [];
}

/// <summary>What a package says it is. <see cref="Problems"/> are the reasons it can't be imported at all.</summary>
public sealed record PackageInfo(int Format, string? AppVersion, DateTimeOffset? Created,
    IReadOnlyDictionary<SettingsCategory, int> Counts, IReadOnlyList<string> Problems)
{
    public bool IsValid => Problems.Count == 0;
}

/// <param name="Written">Relative paths (forward slashes) of the files now in the data folder.</param>
/// <param name="BackupFolder">Where the files that were replaced were copied; null when nothing was replaced.</param>
/// <param name="Error">Set when nothing was imported at all (an unusable package, or the backup could not be made).</param>
public sealed record ImportResult(IReadOnlyList<string> Written, IReadOnlyList<SkippedFile> Skipped, string? BackupFolder, string? Error);

/// <summary>
/// A validated import plan holding private copies of the selected files and the plain-text summary of any executable
/// configuration that requires confirmation before writing.
/// </summary>
public sealed class PreparedImport
{
    internal IReadOnlyList<(string Path, string Full, byte[] Data)> Files { get; }
    internal IReadOnlyList<SkippedFile> Skipped { get; }
    internal string? Error { get; }
    internal string RootDirectory { get; }
    internal ISecretStore Secrets { get; }
    internal IReadOnlyDictionary<string, string> EndpointReview { get; }
    internal IReadOnlyDictionary<string, PluginExecution?> PluginReview { get; }
    public string ExecutionReview { get; }
    public bool RequiresExecutionConfirmation => ExecutionReview.Length > 0;

    internal PreparedImport(ISecretStore secrets, IReadOnlyList<(string Path, string Full, byte[] Data)> files,
        IReadOnlyList<SkippedFile> skipped, string executionReview, string? error = null, string rootDirectory = "",
        IReadOnlyDictionary<string, string>? endpointReview = null,
        IReadOnlyDictionary<string, PluginExecution?>? pluginReview = null)
    {
        Secrets = secrets;
        Files = files;
        Skipped = skipped;
        ExecutionReview = executionReview;
        Error = error;
        RootDirectory = rootDirectory;
        EndpointReview = endpointReview ?? new Dictionary<string, string>();
        PluginReview = pluginReview ?? new Dictionary<string, PluginExecution?>();
    }
}
