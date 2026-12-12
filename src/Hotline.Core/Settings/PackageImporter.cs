using Hotline.Core.Files;
using Hotline.Core.State;
using Hotline.Core.Text.Localization;
using Hotline.Core.Windowing;

namespace Hotline.Core.Settings;

internal static class PackageImporter
{
    internal static ImportResult Import(PreparedImport plan, bool executionConfirmed, DateTimeOffset? now,
        IFileSystem? fileSystem, StateStore? state)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Error is { } error) return Failed(error);
        if (plan.RequiresExecutionConfirmation && !executionConfirmed)
            return Failed(Strings.Backup_ExecutionConfirmationRequired);

        var skipped = plan.Skipped.ToList();
        var files = fileSystem ?? new RealFileSystem();
        // Executable settings or a connection's saved key may have changed while the review was open.
        if (ImportReview.EndpointReviewChanged(plan, files) || ImportReview.PluginReviewChanged(plan))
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

        if (ImportReview.PluginReviewChanged(plan)) return Failed(Strings.Backup_ExecutionConfirmationRequired);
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
            var reviewedData = path == SettingsStore.FileName ? ImportReview.ReviewedPluginSettings(plan, data) : data;
            var result = writer.Replace(full, reviewedData, backup, version);
            if (result is SafeFileResult.Written or SafeFileResult.Unchanged)
            {
                written.Add(path);
                if (result == SafeFileResult.Written) state?.SetLastWritten(path, SafeFile.Hash(reviewedData));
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
}
