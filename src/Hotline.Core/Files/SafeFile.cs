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
            if (expectedHash is not null && expectedHash != originalHash) return SafeFileResult.ChangedOnDisk;
            if (original is not null)
            {
                if (JsonFile.CheckVersion(original, version, out _) is { } blocked) return blocked;
                if (original.AsSpan().SequenceEqual(bytes)) return SafeFileResult.Unchanged;
                if (!string.Equals(originalHash, lastWrittenHash, StringComparison.OrdinalIgnoreCase) &&
                    !backupSet.TryBackup(path) && !(allowUnbackedUpgrade && backupSet.Reason == BackupReason.Upgrade))
                    return SafeFileResult.BackupFailed;
            }
            _files.CreateDirectory(Path.GetDirectoryName(path)!);
            if (expectedHash is not null)
            {
                var current = ReadExisting(path);
                if (expectedHash != (current is null ? "" : Hash(current))) return SafeFileResult.ChangedOnDisk;
            }
            _files.WriteDurable(path, bytes);
            return SafeFileResult.Written;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return SafeFileResult.WriteFailed; }
    }

    private byte[]? ReadExisting(string path) => _files.FileExists(path) ? _files.ReadAllBytes(path) : null;
}
