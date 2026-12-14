using System.IO.Pipes;
using Hotline.Core.Cli;

namespace Hotline.Core.Tests.Cli;

public sealed class AskConsoleInputTests
{
    [Theory]
    [InlineData("msys-0123abcd4567ef89-pty0-from-master", false)]
    [InlineData("msys-0123abcd4567ef89-pty1-from-master-nat", false)]
    [InlineData("cygwin-0123abcd4567ef89-pty12-from-master", false)]
    [InlineData("msys-0123abcd4567ef89-pipe-0", true)]
    [InlineData("msys-0123abcd4567ef89-pty0-from-master-copy", true)]
    public async Task Stdin_distinguishes_mintty_pty_pipes_from_input_redirection(string name, bool redirected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows standard input handles");
        if (!OperatingSystem.IsWindows()) return;
        name = name.Replace("0123abcd4567ef89", Guid.NewGuid().ToString("N")[..16], StringComparison.Ordinal);
        using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.Out);
        var ct = TestContext.Current.CancellationToken;
        await Task.WhenAll(server.WaitForConnectionAsync(ct), client.ConnectAsync(ct));

        Assert.Equal(redirected, AskConsoleInput.IsRedirected(server.SafePipeHandle.DangerousGetHandle()));
        Assert.Equal(redirected, AskConsoleInput.IsRedirected(client.SafePipeHandle.DangerousGetHandle()));
    }

    [Fact]
    public void Stdin_accepts_a_file_and_an_anonymous_pipe_but_ignores_a_missing_handle()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows standard input handles");
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.GetTempFileName();
        try
        {
            using var file = File.OpenRead(path);
            using var pipe = new AnonymousPipeServerStream(PipeDirection.In);
            Assert.True(AskConsoleInput.IsRedirected(file.SafeFileHandle.DangerousGetHandle()));
            Assert.True(AskConsoleInput.IsRedirected(pipe.SafePipeHandle.DangerousGetHandle()));
            Assert.False(AskConsoleInput.IsRedirected(0));
        }
        finally { File.Delete(path); }
    }
}
