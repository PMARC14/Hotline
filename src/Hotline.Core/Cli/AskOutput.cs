namespace Hotline.Core.Cli;

/// <summary>
/// The writes of one ask run. Console writers can block on a full pipe and ignore cancellation, so each write runs on
/// its own task and the caller stops waiting when its token fires. Writes to one writer are chained, so an abandoned write
/// is never overlapped by a later one on that writer, and every write's failure is observed. The two writers are
/// independent: a stuck stdout must not keep the "Cancelled." line from reaching a stderr that still works.
/// After a cancelled run returns, a stuck write may still hold a caller's writer: the host should exit right after.
/// </summary>
internal sealed class AskOutput(TextWriter stdout, TextWriter stderr)
{
    private Task _outTail = Task.CompletedTask;
    private Task _errorTail = Task.CompletedTask;

    public Task WriteOutAsync(string text, bool newline, CancellationToken ct) => WriteAsync(stdout, ref _outTail, text, newline, ct);

    public Task WriteErrorAsync(string text, bool newline, CancellationToken ct) =>
        ReferenceEquals(stdout, stderr)
            ? WriteAsync(stderr, ref _outTail, text, newline, ct)
            : WriteAsync(stderr, ref _errorTail, text, newline, ct);

    private static Task WriteAsync(TextWriter writer, ref Task tail, string text, bool newline, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var previous = tail;
        var write = Task.Run(async () =>
        {
            // An earlier write's failure is reported to its own caller; only its completion matters here.
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ct.ThrowIfCancellationRequested();
            if (newline) await writer.WriteLineAsync(text.AsMemory(), ct).ConfigureAwait(false);
            else await writer.WriteAsync(text.AsMemory(), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await writer.FlushAsync(ct).ConfigureAwait(false);
        });
        tail = write;
        // The caller may stop waiting; nobody else will look at this task.
        _ = write.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return write.WaitAsync(ct);
    }
}
