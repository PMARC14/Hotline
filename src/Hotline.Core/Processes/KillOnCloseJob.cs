using System.Diagnostics;
using System.Runtime.InteropServices;
using static Hotline.Core.Processes.ProcessNative;

namespace Hotline.Core.Processes;

/// <summary>
/// A job object with kill-on-close: every CLI and MCP server Hotline starts runs inside it, so they die with Hotline, even on a
/// crash. <see cref="ChildProcess"/> creates them in it (nothing they start can slip out first); <see cref="Add"/> is for a
/// process started some other way.
/// </summary>
public sealed class KillOnCloseJob : IDisposable
{
    private readonly Action<string> _error;
    private nint _job;

    public KillOnCloseJob(Action<string> error)
    {
        _error = error;
        if (!OperatingSystem.IsWindows()) return;
        _job = CreateJobObject(0, null);
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (_job == 0 || !SetInformationJobObject(_job, JobObjectExtendedLimitInformation, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            error($"child process job setup failed (error {Marshal.GetLastWin32Error()}); CLIs may outlive a crash");
            if (_job != 0) CloseHandle(_job);
            _job = 0;
        }
    }

    /// <summary>The job's handle (0 when there is none: not Windows, or setup failed).</summary>
    public nint Handle => _job;

    /// <summary>Whether a process is in the job: one Hotline started (a CLI) or something that CLI started.</summary>
    public bool Owns(uint processId)
    {
        if (_job == 0 || processId == 0) return false;
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == 0) return false;
        try { return IsProcessInJob(process, _job, out var inJob) && inJob; }
        finally { CloseHandle(process); }
    }

    /// <summary>Adds a process that is already running (one started without <see cref="ChildProcess"/>).</summary>
    public void Add(Process process)
    {
        if (_job != 0 && !AssignProcessToJobObject(_job, process.Handle))
            _error($"could not add process {process.Id} to the job (error {Marshal.GetLastWin32Error()})");
    }

    /// <summary>Closes the job: everything in it is killed.</summary>
    public void Dispose()
    {
        var job = Interlocked.Exchange(ref _job, 0);
        if (job != 0) CloseHandle(job);
    }
}
