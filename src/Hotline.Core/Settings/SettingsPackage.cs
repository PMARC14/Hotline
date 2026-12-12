using Hotline.Core.Backends;
using Hotline.Core.Diagnostics;
using Hotline.Core.Files;
using Hotline.Core.State;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Settings;

/// <summary>
/// Settings export and import: one .zip holding the ticked parts of the data folder plus <c>hotline-export.json</c> (format,
/// app version, date, and every file's size and SHA-256). Never exported: state, logs, history, memory, backups, the .defaults copies,
/// .bak/.old files, and API keys (they live in the Credential Locker, not in a file). An import adds and replaces; it never
/// deletes, and copies every file it replaces to backups\&lt;time&gt;-import first.
/// </summary>
public static class SettingsPackage
{
    public const int CurrentFormat = 1, MaxEntries = 400;
    public const int MaxEntryBytes = 8 * 1024 * 1024;
    public const long MaxTotalBytes = 64L * 1024 * 1024;
    public const string ManifestName = "hotline-export.json";

    public static IReadOnlyList<SettingsCategory> All { get; } = Enum.GetValues<SettingsCategory>();

    public static string Name(SettingsCategory category) => category switch
    {
        SettingsCategory.Settings => Strings.Backup_Cat_Settings,
        SettingsCategory.Toolbar => Strings.Backup_Cat_Toolbar,
        SettingsCategory.Mcp => Strings.Backup_Cat_Mcp,
        SettingsCategory.Sounds => Strings.Backup_Cat_Sounds,
        SettingsCategory.Connections => Strings.Backup_Cat_Connections,
        SettingsCategory.Actions => Strings.Backup_Cat_Actions,
        _ => Strings.Backup_Cat_Prompts,
    };

    /// <summary>The default file name: <c>hotline-settings-20261022-1530.zip</c> (local time).</summary>
    public static string FileName(DateTimeOffset now) => $"hotline-settings-{now.ToLocalTime():yyyyMMdd-HHmm}.zip";

    /// <summary>A package file name made safe for the log: clean, one line, short. Names are the only package text ever logged.</summary>
    public static string LogName(string? name)
    {
        var text = LogText.Clean(name).ReplaceLineEndings(" ");
        return text.Length > 80 ? text[..80] + "..." : text;
    }

    /// <summary>
    /// Writes the ticked categories of <paramref name="dataDirectory"/> to <paramref name="output"/> (a writable stream; left
    /// open). Files that couldn't be imported again (a name or size outside the limits, a link, an unreadable file) are left out
    /// and listed in the result.
    /// </summary>
    public static ExportResult Export(string dataDirectory, IEnumerable<SettingsCategory> categories, Stream output,
        DateTimeOffset? now = null, string? appVersion = null) =>
        PackageExporter.Export(dataDirectory, categories, output, now, appVersion);

    /// <summary>
    /// Checks a package without writing anything: the manifest against the zip (every file listed with its size and SHA-256,
    /// nothing unlisted), every name against the allowed shapes, and the size limits. Never throws for a bad file.
    /// </summary>
    public static PackageInfo Inspect(Stream package) => PackageReader.Read(package).Info;

    /// <summary>
    /// Reads and validates the ticked categories of <paramref name="package"/> without touching the disk, keeping private
    /// copies of the planned bytes and building the execution review for any programs or tool permissions.
    /// </summary>
    public static PreparedImport PrepareImport(string dataDirectory, Stream package, IEnumerable<SettingsCategory> categories,
        ISecretStore secrets) =>
        PackageValidator.PrepareImport(dataDirectory, package, categories, secrets);

    /// <summary>
    /// Commits a <see cref="PreparedImport"/> using its validated private bytes. Refuses without writing when
    /// <see cref="PreparedImport.RequiresExecutionConfirmation"/> is true and <paramref name="executionConfirmed"/> is false.
    /// </summary>
    public static ImportResult Import(PreparedImport plan, string backupDirectory,
        bool executionConfirmed = false, DateTimeOffset? now = null, IFileSystem? fileSystem = null, StateStore? state = null) =>
        PackageImporter.Import(plan, executionConfirmed, now, fileSystem, state);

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
    public static IReadOnlyList<string> ConnectionsNeedingKey(string dataDirectory, ImportResult result, ISecretStore secrets) =>
        ImportReview.ConnectionsNeedingKey(dataDirectory, result, secrets);

    /// <summary>Checks only the selected package's secret references. Never resolves them into the review or files.</summary>
    public static IReadOnlyList<string> ServersNeedingSecrets(PreparedImport plan, ISecretStore secrets) =>
        ImportReview.ServersNeedingSecrets(plan, secrets);
}
