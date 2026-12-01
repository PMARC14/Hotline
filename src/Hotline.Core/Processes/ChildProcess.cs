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

    public int Id { get; }
    public StreamWriter StandardInput { get; }
    public StreamReader StandardOutput { get; }
    public StreamReader StandardError { get; }

    /// <summary>Whether it was created inside the job (false: started normally, or not Windows).</summary>
    public bool CreatedInJob => _handle is not null;

    /// <summary>For tests: create suspended, add to the job, then resume (the path taken when Windows refuses the job list).</summary>
    internal static bool ForceSuspendedStart { get => t_forceSuspended; set => t_forceSuspended = value; }
    [ThreadStatic] private static bool t_forceSuspended; // per thread: Start runs on the caller's thread, and test classes run in parallel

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
        _wait = ThreadPool.RegisterWaitForSingleObject(new ExitWait(handle), (_, _) => exited.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        _exited = exited.Task;
    }

    /// <summary>
    /// Starts <paramref name="psi"/>'s program with its arguments, working directory, environment and stream encodings (stdout
    /// and stderr are always redirected; stdin is closed at once unless <see cref="ProcessStartInfo.RedirectStandardInput"/>).
    /// </summary>
    /// <param name="onStarted">Only on the Process.Start path, right after the start (it adds the process to a job). If it
    /// throws, the process is killed and the exception passes on.</param>
    public static ChildProcess Start(ProcessStartInfo psi, KillOnCloseJob? job = null, Action<Process>? onStarted = null)
    {
        ProcessLaunches.Noted();
        if (OperatingSystem.IsWindows() && job is { Handle: not 0 }) return StartInJob(psi, job.Handle);
        var wantsInput = psi.RedirectStandardInput;
        psi.UseShellExecute = false;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {psi.FileName}");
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

    public bool HasExited => _handle is null ? _process!.HasExited : WaitForSingleObject(_handle, 0) == WAIT_OBJECT_0;

    /// <summary>The exit code; throws <see cref="InvalidOperationException"/> while it runs.</summary>
    public int ExitCode
    {
        get
        {
            if (_handle is null) return _process!.ExitCode;
            if (!HasExited || !GetExitCodeProcess(_handle, out var code)) throw new InvalidOperationException("The process is still running.");
            return unchecked((int)code);
        }
    }

    /// <summary>Completes when the process has exited.</summary>
    public Task Exited => _exited;

    public Task WaitForExitAsync(CancellationToken ct) => _exited.WaitAsync(ct);

    /// <summary>Kills it and everything it started (the parts that can be killed; the job has the rest).</summary>
    public void KillTree()
    {
        if (_handle is null)
        {
            try { if (!_process!.HasExited) _process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException or NotSupportedException) { }
            return;
        }
        if (HasExited) return;
        // Our handle keeps the id from being reused, so this is still our process.
        try { using var p = Process.GetProcessById(Id); p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or AggregateException or NotSupportedException) { }
        if (!HasExited) TerminateProcess(_handle, 1);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _wait, null)?.Unregister(null);
        foreach (var stream in new IDisposable[] { StandardInput, StandardOutput, StandardError })
            try { stream.Dispose(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        _process?.Dispose();
        _handle?.Dispose();
    }

    // ---- the in-job start -----------------------------------------------------------------------------------------------

    private static readonly int[] NotRetried = [2, 3, 5, 193, 206, 267]; // missing, no access, not a program, too long, bad folder

    private static ChildProcess StartInJob(ProcessStartInfo psi, nint job)
    {
        SafeFileHandle? inRead = null, inWrite = null, outRead = null, outWrite = null, errRead = null, errWrite = null;
        try
        {
            (inRead, inWrite) = Pipe(childReads: true);
            (outRead, outWrite) = Pipe(childReads: false);
            (errRead, errWrite) = Pipe(childReads: false);
            var commandLine = (CommandLine.Build(psi.FileName, psi.ArgumentList) + "\0").ToCharArray();
            var environment = Marshal.StringToHGlobalUni(EnvironmentBlock(psi.Environment));
            var info = default(PROCESS_INFORMATION);
            try
            {
                var created = !ForceSuspendedStart && Create(psi, commandLine, environment, job, inRead, outWrite, errWrite, suspended: false, out info);
                if (!created)
                {
                    var error = ForceSuspendedStart ? 0 : Marshal.GetLastWin32Error();
                    if (NotRetried.Contains(error)) throw StartError(psi, error);
                    // Windows refused the job list: start it suspended, add it, then let it run.
                    if (!Create(psi, commandLine, environment, 0, inRead, outWrite, errWrite, suspended: true, out info))
                        throw StartError(psi, Marshal.GetLastWin32Error());
                    if (!AssignProcessToJobObject(job, info.hProcess))
                    {
                        var assignError = Marshal.GetLastWin32Error();
                        TerminateProcess(new SafeProcessHandle(info.hProcess, ownsHandle: false), 1);
                        CloseHandle(info.hThread);
                        CloseHandle(info.hProcess);
                        throw StartError(psi, assignError);
                    }
                    ResumeThread(info.hThread);
                }
            }
            finally { Marshal.FreeHGlobal(environment); }
            CloseHandle(info.hThread);
            // The child has its ends now; ours must go, or its output would never reach end of file.
            inRead.Dispose(); outWrite.Dispose(); errWrite.Dispose();
            var input = new StreamWriter(new FileStream(inWrite, FileAccess.Write, 4096, isAsync: false),
                psi.StandardInputEncoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
            var output = new StreamReader(new FileStream(outRead, FileAccess.Read, 4096, isAsync: false), psi.StandardOutputEncoding ?? Encoding.UTF8);
            var errors = new StreamReader(new FileStream(errRead, FileAccess.Read, 4096, isAsync: false), psi.StandardErrorEncoding ?? Encoding.UTF8);
            var child = new ChildProcess(new SafeProcessHandle(info.hProcess, ownsHandle: true), info.dwProcessId, input, output, errors);
            if (!psi.RedirectStandardInput) child.StandardInput.Dispose(); // the program reads end of file
            return child;
        }
        catch
        {
            foreach (var h in new[] { inRead, inWrite, outRead, outWrite, errRead, errWrite }) h?.Dispose();
            throw;
        }
    }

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

    private static bool Create(ProcessStartInfo psi, char[] commandLine, nint environment, nint job, SafeFileHandle stdin, SafeFileHandle stdout,
        SafeFileHandle stderr, bool suspended, out PROCESS_INFORMATION info)
    {
        var count = job == 0 ? 1 : 2;
        nint size = 0;
        InitializeProcThreadAttributeList(0, count, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
        var jobs = Marshal.AllocHGlobal(IntPtr.Size);
        var added = new[] { false, false, false };
        try
        {
            info = default;
            if (!InitializeProcThreadAttributeList(list, count, 0, ref size)) return false;
            try
            {
                foreach (var (handle, i) in new[] { (stdin, 0), (stdout, 1), (stderr, 2) })
                {
                    handle.DangerousAddRef(ref added[i]);
                    Marshal.WriteIntPtr(handles, i * IntPtr.Size, handle.DangerousGetHandle());
                }
                if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, 3 * IntPtr.Size, 0, 0)) return false;
                if (job != 0)
                {
                    Marshal.WriteIntPtr(jobs, job);
                    if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_JOB_LIST, jobs, IntPtr.Size, 0, 0)) return false;
                }
                var startup = new STARTUPINFOEX { lpAttributeList = list };
                startup.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
                startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
                startup.StartupInfo.hStdInput = stdin.DangerousGetHandle();
                startup.StartupInfo.hStdOutput = stdout.DangerousGetHandle();
                startup.StartupInfo.hStdError = stderr.DangerousGetHandle();
                var flags = EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | (psi.CreateNoWindow ? CREATE_NO_WINDOW : 0) | (suspended ? CREATE_SUSPENDED : 0);
                var folder = string.IsNullOrEmpty(psi.WorkingDirectory) ? null : psi.WorkingDirectory;
                return ProcessNative.CreateProcess(null, commandLine, 0, 0, inheritHandles: true, flags, environment, folder, ref startup, out info);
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

    private sealed class ExitWait : WaitHandle
    {
        public ExitWait(SafeProcessHandle process) => SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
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
