using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static Hotline.Core.Processes.ProcessNative;

namespace Hotline.Core.Processes;

/// <summary>
/// A CLI or MCP server with its three streams redirected. With a <see cref="KillOnCloseJob"/> it is created inside the job
/// (PROC_THREAD_ATTRIBUTE_JOB_LIST), so even what it starts in its first moment can't outlive Hotline. It inherits only its own
/// three pipe ends (PROC_THREAD_ATTRIBUTE_HANDLE_LIST): two children started at once never hold each other's pipes open.
/// Without a job (or off Windows) it is an ordinary <see cref="Process"/>, handed to <c>onStarted</c>.
/// </summary>
public sealed class ChildProcess : IDisposable
{
    private readonly Process? _process;        // the Process.Start path
    private readonly SafeProcessHandle? _handle; // the in-job path
    private readonly Task _exited;
    private RegisteredWaitHandle? _wait;
    private ExitWait? _exitWait;
    private volatile bool _disposed;

    public int Id { get; }
    public StreamWriter StandardInput { get; }
    public StreamReader StandardOutput { get; }
    public StreamReader StandardError { get; }

    /// <summary>Whether it was created inside the job (false: started normally, or not Windows).</summary>
    public bool CreatedInJob => _handle is not null;

    /// <summary>For tests: created in the job through the job list (false: the suspended start was used).</summary>
    internal bool ViaJobList { get; private init; }

    private ChildProcess(Process process)
    {
        _process = process;
        Id = process.Id;
        StandardInput = process.StandardInput;
        StandardOutput = process.StandardOutput;
        StandardError = process.StandardError;
        _exited = process.WaitForExitAsync();
    }

    private ChildProcess(SafeProcessHandle handle, int id, StreamWriter input, StreamReader output, StreamReader error)
    {
        _handle = handle;
        Id = id;
        StandardInput = input;
        StandardOutput = output;
        StandardError = error;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The wait has its own copy of the handle: closing ours on Dispose can't leave it waiting on a reused handle value.
        _exitWait = new ExitWait(handle);
        _wait = ThreadPool.RegisterWaitForSingleObject(_exitWait, (_, _) => exited.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        _exited = exited.Task;
    }

    /// <summary>
    /// Starts <paramref name="psi"/>'s program with its <see cref="ProcessStartInfo.ArgumentList"/>, working directory,
    /// environment and stream encodings (stdout and stderr are always redirected; stdin is closed at once unless
    /// <see cref="ProcessStartInfo.RedirectStandardInput"/>).
    /// </summary>
    /// <param name="onStarted">Only on the Process.Start path, right after the start (it adds the process to a job). If it
    /// throws, the process is killed and the exception passes on.</param>
    public static ChildProcess Start(ProcessStartInfo psi, KillOnCloseJob? job = null, Action<Process>? onStarted = null) =>
        Start(psi, job, onStarted, forceSuspendedStart: false);

    /// <param name="forceSuspendedStart">For tests: create suspended, add to the job, then resume (the path taken when
    /// Windows refuses the job list).</param>
    internal static ChildProcess Start(ProcessStartInfo psi, KillOnCloseJob? job, Action<Process>? onStarted, bool forceSuspendedStart)
    {
        if (!string.IsNullOrEmpty(psi.Arguments)) throw new ArgumentException("Use ArgumentList: Arguments is not passed on.", nameof(psi));
        ProcessLaunches.Noted();
        if (OperatingSystem.IsWindows() && job is { Handle: not 0 }) return StartInJob(psi, job.Handle, forceSuspendedStart);
        var wantsInput = psi.RedirectStandardInput;
        psi.UseShellExecute = false;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        Process process;
        lock (ProcessLaunches.Gate) process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {psi.FileName}");
        try { onStarted?.Invoke(process); }
        catch
        {
            // Nothing owns the child yet (the caller never gets it): don't leave it running.
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { }
            process.Dispose();
            throw;
        }
        var child = new ChildProcess(process);
        if (!wantsInput) child.StandardInput.Dispose(); // the program reads end of file
        return child;
    }

    /// <summary>True once it has exited, and after <see cref="Dispose"/>.</summary>
    public bool HasExited
    {
        get
        {
            if (_disposed) return true;
            try { return _handle is null ? _process!.HasExited : WaitForSingleObject(_handle, 0) == WAIT_OBJECT_0; }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { return true; } // disposed meanwhile
        }
    }

    /// <summary>The exit code; throws <see cref="InvalidOperationException"/> while it runs.</summary>
    public int ExitCode
    {
        get
        {
            if (_handle is null) return _process!.ExitCode;
            if (_disposed || !HasExited || !GetExitCodeProcess(_handle, out var code)) throw new InvalidOperationException("The exit code is not available.");
            return unchecked((int)code);
        }
    }

    /// <summary>Completes when the process has exited.</summary>
    public Task Exited => _exited;

    public Task WaitForExitAsync(CancellationToken ct) => _exited.WaitAsync(ct);

    /// <summary>Kills it and everything it started (the parts that can be killed; the job has the rest). Never throws.</summary>
    public void KillTree()
    {
        if (HasExited) return;
        if (_handle is null)
        {
            try { _process!.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException or NotSupportedException) { }
            return;
        }
        try
        {
            // Our handle keeps the id from being reused, so this is still our process.
            try { using var p = Process.GetProcessById(Id); p.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or AggregateException or NotSupportedException) { }
            if (!HasExited) TerminateProcess(_handle, 1);
        }
        catch (ObjectDisposedException) { } // disposed on another thread meanwhile
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Exchange(ref _wait, null)?.Unregister(null);
        Interlocked.Exchange(ref _exitWait, null)?.Dispose(); // closed once the thread pool lets go of it
        foreach (var stream in new IDisposable[] { StandardInput, StandardOutput, StandardError })
            try { stream.Dispose(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        _process?.Dispose();
        _handle?.Dispose();
    }

    // ---- the in-job start -----------------------------------------------------------------------------------------------

    private static readonly int[] NotRetried = [2, 3, 5, 193, 206, 267]; // missing, no access, not a program, too long, bad folder

    private static ChildProcess StartInJob(ProcessStartInfo psi, nint job, bool forceSuspended)
    {
        SafeFileHandle? inRead = null, inWrite = null, outRead = null, outWrite = null, errRead = null, errWrite = null;
        SafeProcessHandle? process = null;
        var viaJobList = false;
        try
        {
            var commandLine = (CommandLine.Build(psi.FileName, psi.ArgumentList) + "\0").ToCharArray();
            var environment = Marshal.StringToHGlobalUni(EnvironmentBlock(psi.Environment));
            var info = default(PROCESS_INFORMATION);
            try
            {
                // Under the launch lock from the moment the child's ends are inheritable until they are closed again.
                lock (ProcessLaunches.Gate)
                {
                    (inRead, inWrite) = Pipe(childReads: true);
                    (outRead, outWrite) = Pipe(childReads: false);
                    (errRead, errWrite) = Pipe(childReads: false);
                    var error = forceSuspended ? -1 : Create(psi, commandLine, environment, job, inRead, outWrite, errWrite, suspended: false, out info);
                    viaJobList = error == 0;
                    if (error != 0)
                    {
                        if (NotRetried.Contains(error)) throw StartError(psi, error);
                        // Windows refused the job list: start it suspended, add it, then let it run.
                        error = Create(psi, commandLine, environment, 0, inRead, outWrite, errWrite, suspended: true, out info);
                        if (error != 0) throw StartError(psi, error);
                        process = new SafeProcessHandle(info.hProcess, ownsHandle: true);
                        try
                        {
                            if (!AssignProcessToJobObject(job, info.hProcess)) throw StartError(psi, Marshal.GetLastWin32Error());
                            if (ResumeThread(info.hThread) == uint.MaxValue) throw StartError(psi, Marshal.GetLastWin32Error());
                        }
                        catch
                        {
                            TerminateProcess(process, 1);
                            throw;
                        }
                        finally { CloseHandle(info.hThread); }
                    }
                    else
                    {
                        process = new SafeProcessHandle(info.hProcess, ownsHandle: true);
                        CloseHandle(info.hThread);
                    }
                    // The child has its ends now; ours must go, or its output would never reach end of file.
                    inRead.Dispose(); outWrite.Dispose(); errWrite.Dispose();
                }
            }
            finally { Marshal.FreeHGlobal(environment); }
            var input = new StreamWriter(new FileStream(inWrite, FileAccess.Write, 4096, isAsync: false), WithoutPreamble(psi.StandardInputEncoding)) { AutoFlush = true };
            var output = new StreamReader(new FileStream(outRead, FileAccess.Read, 4096, isAsync: false), psi.StandardOutputEncoding ?? Encoding.UTF8);
            var errors = new StreamReader(new FileStream(errRead, FileAccess.Read, 4096, isAsync: false), psi.StandardErrorEncoding ?? Encoding.UTF8);
            var child = new ChildProcess(process, info.dwProcessId, input, output, errors) { ViaJobList = viaJobList };
            if (!psi.RedirectStandardInput) child.StandardInput.Dispose(); // the program reads end of file
            return child;
        }
        catch
        {
            if (process is not null) { TerminateProcess(process, 1); process.Dispose(); } // set up halfway: never leave it running
            foreach (var h in new[] { inRead, inWrite, outRead, outWrite, errRead, errWrite }) h?.Dispose();
            throw;
        }
    }

    /// <summary>The stdin encoding without a byte order mark (Process.Start drops it too; a BOM would break the first line).</summary>
    private static Encoding WithoutPreamble(Encoding? encoding) => encoding switch
    {
        null => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        { Preamble.Length: 0 } => encoding,
        UTF8Encoding => new UTF8Encoding(false),
        UnicodeEncoding u => new UnicodeEncoding(bigEndian: u.CodePage == 1201, byteOrderMark: false),
        UTF32Encoding u => new UTF32Encoding(bigEndian: u.CodePage == 12001, byteOrderMark: false),
        _ => encoding,
    };

    private static Win32Exception StartError(ProcessStartInfo psi, int error) =>
        new(error, $"Could not start '{psi.FileName}': {new Win32Exception(error).Message}");

    /// <summary>A pipe whose child end is inheritable (only through the handle list) and whose parent end is not.</summary>
    private static (SafeFileHandle Read, SafeFileHandle Write) Pipe(bool childReads)
    {
        var attributes = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>() };
        if (!CreatePipe(out var read, out var write, ref attributes, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!SetHandleInformation(childReads ? read : write, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT))
        {
            var error = Marshal.GetLastWin32Error();
            read.Dispose(); write.Dispose();
            throw new Win32Exception(error);
        }
        return (read, write);
    }

    /// <summary>CreateProcessW with the handle list (and the job list when <paramref name="job"/> isn't 0).</summary>
    /// <returns>0, or the Win32 error, read right where it happened.</returns>
    private static int Create(ProcessStartInfo psi, char[] commandLine, nint environment, nint job, SafeFileHandle stdin, SafeFileHandle stdout,
        SafeFileHandle stderr, bool suspended, out PROCESS_INFORMATION info)
    {
        info = default;
        var count = job == 0 ? 1 : 2;
        nint size = 0;
        InitializeProcThreadAttributeList(0, count, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
        var jobs = Marshal.AllocHGlobal(IntPtr.Size);
        var added = new[] { false, false, false };
        try
        {
            if (!InitializeProcThreadAttributeList(list, count, 0, ref size)) return Marshal.GetLastWin32Error();
            try
            {
                foreach (var (handle, i) in new[] { (stdin, 0), (stdout, 1), (stderr, 2) })
                {
                    handle.DangerousAddRef(ref added[i]);
                    Marshal.WriteIntPtr(handles, i * IntPtr.Size, handle.DangerousGetHandle());
                }
                if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, 3 * IntPtr.Size, 0, 0)) return Marshal.GetLastWin32Error();
                if (job != 0)
                {
                    Marshal.WriteIntPtr(jobs, job);
                    if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_JOB_LIST, jobs, IntPtr.Size, 0, 0)) return Marshal.GetLastWin32Error();
                }
                var startup = new STARTUPINFOEX { lpAttributeList = list };
                startup.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
                startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
                startup.StartupInfo.hStdInput = stdin.DangerousGetHandle();
                startup.StartupInfo.hStdOutput = stdout.DangerousGetHandle();
                startup.StartupInfo.hStdError = stderr.DangerousGetHandle();
                var flags = EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | (psi.CreateNoWindow ? CREATE_NO_WINDOW : 0) | (suspended ? CREATE_SUSPENDED : 0);
                var folder = string.IsNullOrEmpty(psi.WorkingDirectory) ? null : psi.WorkingDirectory;
                if (ProcessNative.CreateProcess(null, commandLine, 0, 0, inheritHandles: true, flags, environment, folder, ref startup, out info)) return 0;
                var error = Marshal.GetLastWin32Error();
                return error == 0 ? -1 : error;
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally
        {
            if (added[0]) stdin.DangerousRelease();
            if (added[1]) stdout.DangerousRelease();
            if (added[2]) stderr.DangerousRelease();
            Marshal.FreeHGlobal(jobs);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(list);
        }
    }

    /// <summary>The environment as CreateProcess takes it: NAME=value entries sorted without case, each ending in \0, then one more \0.</summary>
    internal static string EnvironmentBlock(IDictionary<string, string?> environment)
    {
        var sb = new StringBuilder();
        foreach (var (name, value) in environment.Where(e => e.Value is not null && e.Key.Length > 0 && !e.Key.Contains('='))
                     .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
            sb.Append(name).Append('=').Append(value).Append('\0');
        if (sb.Length == 0) sb.Append('\0');
        return sb.Append('\0').ToString();
    }

    /// <summary>The process handle, duplicated into a handle this wait owns.</summary>
    private sealed class ExitWait : WaitHandle
    {
        public ExitWait(SafeProcessHandle process)
        {
            var me = GetCurrentProcess();
            if (!DuplicateHandle(me, process, me, out var copy, 0, false, DUPLICATE_SAME_ACCESS)) throw new Win32Exception(Marshal.GetLastWin32Error());
            SafeWaitHandle = copy;
        }
    }
}

/// <summary>A command line as Windows programs split it (CommandLineToArgvW and the C runtime), the way .NET builds ArgumentList.</summary>
public static class CommandLine
{
    public static string Build(string exe, IEnumerable<string> args)
    {
        var sb = new StringBuilder();
        sb.Append('"').Append(exe.Trim('"')).Append('"'); // the program: quoted whole, as Process.Start does
        foreach (var arg in args) Append(sb.Append(' '), arg);
        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"')) { sb.Append(arg); return; }
        sb.Append('"');
        for (var i = 0; i < arg.Length;)
        {
            var c = arg[i++];
            if (c == '\\')
            {
                var slashes = 1;
                while (i < arg.Length && arg[i] == '\\') { i++; slashes++; }
                if (i == arg.Length) sb.Append('\\', slashes * 2);                       // before the closing quote: doubled
                else if (arg[i] == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); i++; } // before a quote: doubled, plus one
                else sb.Append('\\', slashes);
            }
            else if (c == '"') sb.Append("\\\"");
            else sb.Append(c);
        }
        sb.Append('"');
    }
}
