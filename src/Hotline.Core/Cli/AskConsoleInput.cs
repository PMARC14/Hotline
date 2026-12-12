using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace Hotline.Core.Cli;

[SupportedOSPlatform("windows")]
public static class AskConsoleInput
{
    private const int StdInputHandle = -10, FileNameInfo = 2;
    private const uint FileTypeDisk = 1, FileTypePipe = 3;

    public static bool IsRedirected() => IsRedirected(GetStdHandle(StdInputHandle));

    internal static bool IsRedirected(nint handle) => GetFileType(handle) switch
    {
        FileTypeDisk => true,
        FileTypePipe => !IsMinttyInput(handle),
        _ => false,
    };

    private static bool IsMinttyInput(nint handle)
    {
        // Without ConPTY, MSYS and Cygwin hand native programs this named pipe for interactive stdin.
        var info = new byte[sizeof(uint) + 260 * sizeof(char)];
        if (!GetFileInformationByHandleEx(handle, FileNameInfo, info, (uint)info.Length)) return false;
        var length = BitConverter.ToUInt32(info);
        if (length > info.Length - sizeof(uint) || length % sizeof(char) != 0) return false;
        var name = Encoding.Unicode.GetString(info, sizeof(uint), (int)length);
        return Regex.IsMatch(name, @"\A\\(?:msys|cygwin)-[0-9a-fA-F]{16}-pty[0-9]+-from-master(?:-nat)?\z");
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(nint handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(nint handle, int informationClass, [Out] byte[] info, uint size);
}
