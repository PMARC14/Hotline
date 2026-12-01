using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Hotline.Core.Processes;

namespace Hotline.Core.Tests;

/// <summary>Children created inside the kill-on-close job, with only their own pipes (real processes; Windows only).</summary>
public sealed class ChildProcessTests : IDisposable
{
    private readonly List<string> _errors = [];
    private readonly KillOnCloseJob _job;

    public ChildProcessTests() => _job = new KillOnCloseJob(_errors.Add);

    public void Dispose()
    {
        ChildProcess.ForceSuspendedStart = false;
        _job.Dispose();
    }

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
        ChildProcess.ForceSuspendedStart = true;
        using var p = ChildProcess.Start(Psi("findstr.exe", "^"), _job);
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
