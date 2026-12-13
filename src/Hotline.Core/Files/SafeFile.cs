using System.Security.Cryptography;

namespace Hotline.Core.Files;

public enum SafeFileResult { Written, Unchanged, NewerVersion, BackupFailed, WriteFailed, UnverifiableVersion, ChangedOnDisk }

/// <summary>Checks the disk version and preserves the original before publishing complete config bytes.</summary>
public sealed class SafeFile(IFileSystem? fileSystem = null)
{
    private readonly IFileSystem _files = fileSystem ?? new RealFileSystem();

    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>The explicit unbacked-write exception applies only to an Upgrade backup set.</summary>
    /// <param name="expectedHash">The required disk hash, empty for a missing file, or null to skip the comparison.</param>
    public SafeFileResult Replace(string path, byte[] bytes, BackupSet backupSet, int version,
        string? lastWrittenHash = null, bool allowUnbackedUpgrade = false, string? expectedHash = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(backupSet);
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        path = Path.GetFullPath(path);
        backupSet.RelativePath(path);
        try
        {
            var original = ReadExisting(path);
            var originalHash = original is null ? "" : Hash(original);
            var unbacked = false; // an explicit unbacked upgrade: the displaced original itself becomes the only copy
            if (expectedHash is not null && expectedHash != originalHash) return SafeFileResult.ChangedOnDisk;
            if (original is not null)
            {
                if (JsonFile.CheckVersion(original, version, out _) is { } blocked) return blocked;
                if (original.AsSpan().SequenceEqual(bytes)) return SafeFileResult.Unchanged;
                if (!string.Equals(originalHash, lastWrittenHash, StringComparison.OrdinalIgnoreCase) && !backupSet.TryBackup(path))
                {
                    if (!(allowUnbackedUpgrade && backupSet.Reason == BackupReason.Upgrade))
                        return MatchesOriginal(path, originalHash) ? SafeFileResult.BackupFailed : SafeFileResult.ChangedOnDisk;
                    unbacked = true;
                }
            }
            _files.CreateDirectory(Path.GetDirectoryName(path)!);
            bool Publish(string stagingDirectory, string? displaced) =>
                _files.WriteDurable(path, bytes, stagingDirectory, displaced, () => MatchesOriginal(path, originalHash));

            if (original is null)
                return Publish(backupSet.StagingDirectory, null) ? SafeFileResult.Written : SafeFileResult.ChangedOnDisk;

            var published = false;
            try
            {
                return backupSet.PublishReplacement(path, original, displaced =>
                    published = Publish(Path.GetDirectoryName(displaced)!, displaced), keepDisplaced: unbacked);
            }
            catch (Exception ex) when (!published && ex is (IOException or UnauthorizedAccessException))
            {
                return MatchesOriginal(path, originalHash) ? SafeFileResult.WriteFailed : SafeFileResult.ChangedOnDisk;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return SafeFileResult.WriteFailed; }
    }

    private bool MatchesOriginal(string path, string hash)
    {
        var current = ReadExisting(path);
        return (current is null ? "" : Hash(current)) == hash;
    }

    private byte[]? ReadExisting(string path)
    {
        try { return _files.FileExists(path) ? _files.ReadAllBytes(path) : null; }
        catch (FileNotFoundException) { return null; }
    }
}
