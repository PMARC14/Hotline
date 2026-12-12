using System.Runtime.InteropServices;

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

    internal enum PathCheck { Unlinked, NotFound, Linked }

    // Reparse tags: bit 29 marks a "name surrogate" (symlink, mount point/junction and kin: the path names another
    // location). Everything else (OneDrive cloud placeholders, dedup, WOF, app-exec links) still reads in place.
    private const uint ReparseTagSymlink = 0xA000000C;
    private const uint ReparseTagMountPoint = 0xA0000003;
    private const uint ReparseTagNameSurrogate = 0x20000000;

    /// <summary>Does this reparse tag redirect the path to another location (symlink or junction)?</summary>
    internal static bool IsLinkReparseTag(uint tag) =>
        tag is ReparseTagSymlink or ReparseTagMountPoint || (tag & ReparseTagNameSurrogate) != 0;

    /// <summary>True for an existing path with no link in it; see <see cref="CheckLocalPath"/>.</summary>
    internal static bool IsUnlinkedLocalPath(string path, bool directory) =>
        CheckLocalPath(path, directory) == PathCheck.Unlinked;

    /// <summary>
    /// Checks the drive before probing a path, then each component without following links. Symlinks and junctions
    /// are refused; other reparse points (OneDrive Known Folder Move, dedup) are plain local files.
    /// </summary>
    internal static PathCheck CheckLocalPath(string path, bool directory)
    {
        if (!IsLocal(path)) return PathCheck.Linked;
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full)!;
            if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
                return PathCheck.Linked; // mapped and unavailable drives must never be probed

            var current = root;
            var attributes = FileAttributes.Directory;
            foreach (var component in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                // Windows can trim a trailing dot or space differently in an intermediate component and a probe of its own.
                if (component[^1] is '.' or ' ' || component.Contains(':')) return PathCheck.Linked;
                current = Path.Join(current, component);
                attributes = File.GetAttributes(current);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) && (ReparseTag(current) is not { } tag || IsLinkReparseTag(tag)))
                    return PathCheck.Linked; // an unreadable tag fails closed
            }
            return attributes.HasFlag(FileAttributes.Directory) == directory ? PathCheck.Unlinked : PathCheck.Linked;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return PathCheck.NotFound;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return PathCheck.Linked;
        }
    }

    // FindFirstFileW reports the entry itself (it never follows a link) and, for a reparse point, its tag in dwReserved0.
    private static uint? ReparseTag(string path)
    {
        var handle = FindFirstFileW(path, out var data);
        if (handle == new IntPtr(-1)) return null;
        FindClose(handle);
        return (data.dwFileAttributes & (uint)FileAttributes.ReparsePoint) != 0 ? data.dwReserved0 : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindData
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string fileName, out Win32FindData data);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    /// <summary>A share or device path (\\server\…, //server/…, \\?\…): probing one makes Windows connect to it.</summary>
    public static bool IsShareOrDevice(string? path)
    {
        var t = path?.TrimStart();
        return t is { Length: >= 2 } && t[0] is '\\' or '/' && t[1] is '\\' or '/';
    }
}
