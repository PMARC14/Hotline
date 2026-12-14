using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Hotline.Core.Processes;

namespace Hotline.Core.Tests.Processes;

/// <summary>Children created inside the kill-on-close job, with only their own pipes (real processes; Windows only).</summary>
public sealed class ChildProcessTests : IDisposable
{
    private readonly List<string> _errors = [];
    private readonly KillOnCloseJob _job;

    public ChildProcessTests() => _job = new KillOnCloseJob(_errors.Add);

    public void Dispose() => _job.Dispose();

    private static ProcessStartInfo Psi(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { CreateNoWindow = true, RedirectStandardInput = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static async Task<string?> Line(ChildProcess p)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await p.StandardOutput.ReadLineAsync(cts.Token);
    }

    [Fact]
    public async Task A_child_is_in_the_job_from_the_start()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var p = ChildProcess.Start(Psi("findstr.exe", "^"), _job);
        Assert.True(p.CreatedInJob);
        Assert.True(p.ViaJobList); // created in it, not added afterwards
        Assert.True(_job.Owns((uint)p.Id));
        await p.StandardInput.WriteLineAsync("hello");
        p.StandardInput.Close();
        Assert.Equal("hello", await Line(p));
        await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
        Assert.Equal(0, p.ExitCode);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Closing_the_job_kills_the_child_and_what_it_started()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var p = ChildProcess.Start(Psi("powershell.exe", "-NoProfile", "-Command",
            "$g = Start-Process ping.exe -ArgumentList '-n','120','127.0.0.1' -NoNewWindow -PassThru -RedirectStandardOutput NUL; [Console]::Out.WriteLine($g.Id); Start-Sleep 120"), _job);
        var grandchildId = int.Parse((await Line(p))!.Trim());
        using var grandchild = Process.GetProcessById(grandchildId);
        Assert.True(_job.Owns((uint)grandchildId));

        _job.Dispose();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await p.WaitForExitAsync(cts.Token);
        await grandchild.WaitForExitAsync(cts.Token);
    }

    [Fact]
    public async Task A_child_inherits_only_its_own_pipes()
    {
        if (!OperatingSystem.IsWindows()) return;
        // An inheritable pipe end of Hotline's own, open while the child starts: the child must not get a copy.
        var attributes = new ProcessNative.SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<ProcessNative.SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
        Assert.True(ProcessNative.CreatePipe(out var read, out var write, ref attributes, 0));
        using var reader = new FileStream(read, FileAccess.Read, 1, isAsync: false);
        using var p = ChildProcess.Start(Psi("findstr.exe", "^"), _job); // stays running
        write.Dispose();
        var eof = Task.Run(() => reader.Read(new byte[1], 0, 1));
        Assert.Same(eof, await Task.WhenAny(eof, Task.Delay(TimeSpan.FromSeconds(10)))); // a copy in the child would block here
        Assert.Equal(0, await eof);
        p.KillTree();
    }

    [Fact]
    public async Task Programs_started_meanwhile_never_take_a_childs_pipes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var others = new List<Process>();
        try
        {
            using var stop = new CancellationTokenSource();
            var starting = Task.Run(() =>
            {
                // Long-lived programs started the plain way (as Continue in does) while children start.
                for (var i = 0; i < 6 && !stop.IsCancellationRequested; i++)
                {
                    var psi = new ProcessStartInfo("ping.exe") { UseShellExecute = false, CreateNoWindow = true };
                    psi.ArgumentList.Add("-n"); psi.ArgumentList.Add("30"); psi.ArgumentList.Add("127.0.0.1");
                    if (ProcessLaunches.Start(psi) is { } other) lock (others) others.Add(other);
                }
            });
            for (var i = 0; i < 6; i++)
            {
                using var child = ChildProcess.Start(Psi("cmd.exe", "/c", "echo done"), _job);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                Assert.Equal("done", (await child.StandardOutput.ReadToEndAsync(cts.Token)).Trim()); // end of file: nobody else holds it
            }
            await starting;
        }
        finally
        {
            lock (others) foreach (var o in others) { try { o.Kill(); } catch (Exception) { } o.Dispose(); }
        }
    }

    [Fact]
    public void A_disposed_child_reads_as_exited_and_kill_does_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var p = ChildProcess.Start(Psi("findstr.exe", "^"), _job);
        p.KillTree();
        p.Dispose();
        Assert.True(p.HasExited);
        p.KillTree(); // no exception
    }

    [Fact]
    public void Arguments_as_one_string_are_refused()
    {
        var psi = Psi("cmd.exe");
        psi.Arguments = "/c echo hi";
        Assert.Throws<ArgumentException>(() => ChildProcess.Start(psi, _job));
    }

    [Fact]
    public async Task A_stdin_encoding_with_a_byte_order_mark_writes_none()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = Psi("powershell.exe", "-NoProfile", "-Command", "$l = [Console]::In.ReadLine(); [Console]::Out.WriteLine($l.Length)");
        psi.StandardInputEncoding = Encoding.UTF8; // emits a BOM by default
        using var p = ChildProcess.Start(psi, _job);
        await p.StandardInput.WriteLineAsync("abc");
        Assert.Equal("3", (await Line(p))?.Trim());
    }

    [Fact]
    public async Task Two_children_started_together_never_hold_each_others_pipes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var a = ChildProcess.Start(Psi("findstr.exe", "^"), _job);
        using var b = ChildProcess.Start(Psi("findstr.exe", "^"), _job);
        await a.StandardInput.WriteLineAsync("from a");
        a.StandardInput.Close();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Equal("from a", (await a.StandardOutput.ReadToEndAsync(cts.Token)).Trim()); // end of file while b still runs
        await a.WaitForExitAsync(cts.Token);
        Assert.False(b.HasExited);
        b.KillTree();
        await b.WaitForExitAsync(cts.Token);
    }

    [Fact]
    public async Task The_environment_and_working_folder_reach_the_child()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = Psi("cmd.exe", "/c", "echo %HOTLINE_CHILD_TEST%& cd");
        psi.Environment["HOTLINE_CHILD_TEST"] = "it works";
        using var p = ChildProcess.Start(psi, _job);
        Assert.Equal("it works", (await Line(p))?.Trim());
        Assert.Equal(Path.GetTempPath().TrimEnd('\\'), (await Line(p))?.Trim(), ignoreCase: true);
    }

    [Fact]
    public async Task Stdin_closed_at_once_when_not_redirected()
    {
        if (!OperatingSystem.IsWindows()) return;
        var psi = Psi("findstr.exe", "^");
        psi.RedirectStandardInput = false;
        using var p = ChildProcess.Start(psi, _job);
        await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token); // findstr ends at end of input
    }

    [Fact]
    public void When_Windows_refuses_the_job_list_the_child_still_starts_in_the_job()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var p = ChildProcess.Start(Psi("findstr.exe", "^"), _job, null, forceSuspendedStart: true);
        Assert.False(p.ViaJobList);
        Assert.True(_job.Owns((uint)p.Id));
        p.KillTree();
    }

    [Fact]
    public void A_missing_program_fails_like_Process_Start()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ex = Assert.Throws<Win32Exception>(() => ChildProcess.Start(Psi(@"C:\no\such\hotline-test.exe"), _job));
        Assert.Contains(ex.NativeErrorCode, new[] { 2, 3 });
    }

    [Fact]
    public void Without_a_job_it_is_an_ordinary_process_handed_to_the_hook()
    {
        if (!OperatingSystem.IsWindows()) return;
        Process? seen = null;
        using var p = ChildProcess.Start(Psi("findstr.exe", "^"), job: null, onStarted: process => seen = process);
        Assert.False(p.CreatedInJob);
        Assert.Equal(p.Id, seen?.Id);
        p.KillTree();
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain")]
    [InlineData("two words")]
    [InlineData("say \"hi\"")]
    [InlineData(@"ends\")]
    [InlineData(@"C:\folder with space\")]
    [InlineData(@"a\\""b")]
    [InlineData("tab\there")]
    [InlineData("ünïcødé ✓")]
    public void Arguments_survive_the_command_line(string arg)
    {
        if (!OperatingSystem.IsWindows()) return;
        var line = CommandLine.Build(@"C:\Program Files\x\tool.exe", [arg, "next"]);
        var argv = CommandLineToArgv(line);
        Assert.Equal([@"C:\Program Files\x\tool.exe", arg, "next"], argv);
    }

    [Fact]
    public void The_environment_block_is_sorted_and_double_terminated()
    {
        var block = ChildProcess.EnvironmentBlock(new Dictionary<string, string?> { ["b"] = "2", ["A"] = "1", ["gone"] = null });
        Assert.Equal("A=1\0b=2\0\0", block);
    }

    private static string[] CommandLineToArgv(string line)
    {
        var argv = CommandLineToArgvW(line, out var count);
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!).ToArray(); }
        finally { LocalFree(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}

/// <summary>Launch notes are process-wide, so these run alone (see <see cref="TimingTests"/>).</summary>
[Collection(nameof(TimingTests))]
public sealed class BackgroundLaunchTests
{
    private static ProcessStartInfo Psi() =>
        new("cmd.exe") { CreateNoWindow = true, RedirectStandardInput = true, ArgumentList = { "/d", "/c", "exit", "0" } };

    [Fact]
    public async Task A_background_launch_is_not_noted_for_console_reclaiming()
    {
        if (!OperatingSystem.IsWindows()) return;
        var before = ProcessLaunches.Last;
        using var p = ChildProcess.Start(Psi(), background: true);
        await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
        Assert.Equal(before, ProcessLaunches.Last);
    }

    [Fact]
    public async Task An_ordinary_launch_is_noted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var before = ProcessLaunches.Last;
        await Task.Delay(20, TestContext.Current.CancellationToken);
        using var p = ChildProcess.Start(Psi());
        await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
        Assert.NotEqual(before, ProcessLaunches.Last);
    }
}
