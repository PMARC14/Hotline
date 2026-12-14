using System.Diagnostics;
using System.Text;
using Hotline.Core.Chat;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Processes;

/// <summary>A child process driven by newline-delimited stdin/stdout (agy, later claude).</summary>
public interface ILineProcess : IAsyncDisposable
{
    bool HasExited { get; }
    string StandardErrorTail { get; }
    Task WriteLineAsync(string line, CancellationToken ct);
    /// <summary>Closes stdin, for one-shot programs that read their input to the end (codex exec).</summary>
    void CompleteInput();
    /// <summary>Next stdout line, or null when the process has ended.</summary>
    Task<string?> ReadLineAsync(CancellationToken ct);
    /// <summary>Waits (bounded) for the process to exit, e.g. so its final stderr has been collected.</summary>
    Task WaitForExitAsync(TimeSpan timeout);
}

public interface ILineProcessFactory
{
    /// <param name="environment">Variables set on top of Hotline's own environment (null: none).</param>
    /// <param name="background">An invisible helper (usage check, model list): not noted as a launch (see <see cref="ChildProcess.Start"/>).</param>
    ILineProcess Start(string exe, IReadOnlyList<string> args, string workingDirectory, IReadOnlyDictionary<string, string>? environment = null, bool background = false);
}

/// <param name="job">Children are created inside it (see <see cref="ChildProcess"/>); without one, <paramref name="onStarted"/>
/// gets each process right after it starts.</param>
public sealed class SystemLineProcessFactory(Action<Process>? onStarted = null, KillOnCloseJob? job = null) : ILineProcessFactory
{
    public SystemLineProcessFactory(KillOnCloseJob job) : this(null, job) { }

    public ILineProcess Start(string exe, IReadOnlyList<string> args, string workingDirectory, IReadOnlyDictionary<string, string>? environment = null, bool background = false) =>
        new SystemLineProcess(exe, args, workingDirectory, onStarted, environment: environment, job: job, background: background);
}

public sealed class SystemLineProcess : ILineProcess
{
    private const int StderrKeep = 4000;
    /// <summary>Longest stdout line read (16M chars): a stream-json event is far smaller, even with images in it.</summary>
    public const int MaxLineChars = 16 * 1024 * 1024;
    private readonly ChildProcess _process;
    private readonly StringBuilder _stderr = new();
    private readonly BoundedLineReader _stdout;
    private readonly string _name;

    public SystemLineProcess(string exe, IReadOnlyList<string> args, string workingDirectory, Action<Process>? onStarted, int maxLineChars = MaxLineChars,
        IReadOnlyDictionary<string, string>? environment = null, KillOnCloseJob? job = null, bool background = false)
    {
        _name = Path.GetFileNameWithoutExtension(exe);
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), // agy rejects a BOM
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) psi.Environment[name] = value;
        _process = ChildProcess.Start(psi, job, onStarted, background); // kills the child itself if onStarted throws
        _stdout = new BoundedLineReader(_process.StandardOutput, maxLineChars);
        // Read in chunks, not lines: a child that writes endless text with no newline must not grow memory.
        var stderr = _process.StandardError;
        _ = Task.Run(async () =>
        {
            var buffer = new char[4096];
            try
            {
                int n;
                while ((n = await stderr.ReadAsync(buffer)) > 0)
                    lock (_stderr)
                    {
                        _stderr.Append(buffer, 0, n);
                        if (_stderr.Length > StderrKeep) _stderr.Remove(0, _stderr.Length - StderrKeep);
                    }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
    }

    public bool HasExited => _process.HasExited;

    public string StandardErrorTail { get { lock (_stderr) return _stderr.ToString().Trim(); } }

    public async Task WriteLineAsync(string line, CancellationToken ct)
    {
        await _process.StandardInput.WriteAsync((line + "\n").AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);
    }

    public void CompleteInput()
    {
        try { _process.StandardInput.Close(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* already exited or closed */ }
    }

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        try { return await _stdout.ReadLineAsync(ct); }
        catch (OutputTooLongException)
        {
            // The turn can't be parsed any more: stop the CLI (the backends start a new one for the next turn).
            await KillAsync();
            throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Cli_OutputTooLong, _name));
        }
    }

    public async Task WaitForExitAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try { await _process.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { /* still running; take what we have */ }
    }

    private async Task KillAsync()
    {
        if (_process.HasExited) return;
        _process.KillTree();
        await WaitForExitAsync(TimeSpan.FromSeconds(3)); // bounded: a stray grandchild holding the pipes must not hang cancel/quit
    }

    public async ValueTask DisposeAsync()
    {
        try { await KillAsync(); }
        finally { _process.Dispose(); }
    }
}
