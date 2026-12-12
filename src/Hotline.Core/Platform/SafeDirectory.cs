namespace Hotline.Core.Platform;

/// <summary>
/// Is a path from stored data or a link on this PC's own drives? Windows connects to a share the moment a UNC path
/// is touched (even Directory.Exists), sending the user's NetNTLM hash, so such paths are refused before any
/// filesystem call.
/// </summary>
public static class SafeDirectory
{
    /// <summary>A rooted path on a drive letter (C:\… or C:/…): never a share, device path, relative or drive-relative path.</summary>
    public static bool IsLocal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0')) return false;
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) return false;
        return Path.IsPathFullyQualified(path);
    }

    /// <summary>Checks the drive before probing a path, then checks each component without following reparse points.</summary>
    internal static bool IsUnlinkedLocalPath(string path, bool directory)
    {
        if (!IsLocal(path)) return false;
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full)!;
            if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
                return false; // mapped and unavailable drives must never be probed

            var current = root;
            var attributes = FileAttributes.Directory;
            foreach (var component in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                // Windows can trim a trailing dot or space differently in an intermediate component and a probe of its own.
                if (component[^1] is '.' or ' ' || component.Contains(':')) return false;
                current = Path.Join(current, component);
                attributes = File.GetAttributes(current);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            return attributes.HasFlag(FileAttributes.Directory) == directory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>A share or device path (\\server\…, //server/…, \\?\…): probing one makes Windows connect to it.</summary>
    public static bool IsShareOrDevice(string? path)
    {
        var t = path?.TrimStart();
        return t is { Length: >= 2 } && t[0] is '\\' or '/' && t[1] is '\\' or '/';
    }
}
