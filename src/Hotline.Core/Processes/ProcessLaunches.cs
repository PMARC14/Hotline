using System.Diagnostics;

namespace Hotline.Core.Processes;

/// <summary>
/// When Hotline last started a helper program (a CLI, an MCP server). A console window that takes focus soon after is
/// almost certainly one of those (or something it started), not the user clicking away, so the panel keeps focus.
/// </summary>
public static class ProcessLaunches
{
    private static long _lastMs = long.MinValue / 2;

    public static void Noted() => Interlocked.Exchange(ref _lastMs, Environment.TickCount64);

    public static bool Recent(TimeSpan window) => Environment.TickCount64 - Interlocked.Read(ref _lastMs) < (long)window.TotalMilliseconds;

    /// <summary>When the last launch happened (TickCount64), to tell launches apart.</summary>
    public static long Last => Interlocked.Read(ref _lastMs);

    /// <summary>
    /// Held by every launch Hotline makes. A <see cref="ChildProcess"/> keeps its pipe ends inheritable only inside it, and
    /// Process.Start lets a program inherit every inheritable handle: outside the lock, a terminal started from Continue in
    /// could take a CLI's output pipe and keep it open after the CLI ends.
    /// </summary>
    internal static readonly Lock Gate = new();

    /// <summary>Process.Start for a program Hotline doesn't talk to (a terminal, Explorer), under <see cref="Gate"/>.</summary>
    public static Process? Start(ProcessStartInfo psi)
    {
        Noted();
        lock (Gate) return Process.Start(psi);
    }
}
