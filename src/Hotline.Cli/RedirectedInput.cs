using System.Text;

namespace Hotline.Cli;

internal sealed class RedirectedInput()
    : StreamReader(Console.OpenStandardInput(), Encoding.UTF8, detectEncodingFromByteOrderMarks: false)
{
    // Windows standard handles can block synchronously. The console process exits on cancellation,
    // so a background read can stay blocked until the process closes stdin.
    public override ValueTask<int> ReadBlockAsync(Memory<char> buffer, CancellationToken cancellationToken = default) =>
        new(Task.Run(() => ReadBlock(buffer.Span), cancellationToken).WaitAsync(cancellationToken));
}
