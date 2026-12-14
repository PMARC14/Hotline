using System.Runtime.InteropServices;

namespace Hotline.Core.Tests;

/// <summary>
/// Measures the CPU time the calling thread spends in synchronous work. Speed tests bound this instead of wall-clock time:
/// a quadratic parse still costs seconds of CPU, but other tests, builds or a local model server sharing the CPU no longer
/// stretch the measurement.
/// </summary>
internal static class CpuTime
{
    public static TimeSpan Of(Action work)
    {
        var before = Now();
        work();
        return Now() - before;
    }

    private static TimeSpan Now()
    {
        if (!GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user))
            throw new InvalidOperationException($"GetThreadTimes failed ({Marshal.GetLastWin32Error()}).");
        return TimeSpan.FromTicks(kernel + user);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();
}
