using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Processes;

namespace Hotline.Core.Tests.Backends;

public class CliCommandLineTests
{
    [Fact]
    public void Command_line_at_or_below_limit_fits()
    {
        // Quoted exe (12) + space (1) + arg (32,753) + NUL (1) = 32,767
        var exe = @"C:\app.exe";
        var arg = new string('a', 32767 - 12 - 1 - 1);
        Assert.Equal(32767, CliCommandLine.ComputeCommandLineLength(exe, [arg]));
        CliCommandLine.RequireFits(exe, [arg], "TestProfile");
    }

    [Fact]
    public void Command_line_exceeding_limit_throws_not_configured_with_profile_name()
    {
        // Total = 32,768
        var exe = @"C:\app.exe";
        var arg = new string('a', 32768 - 12 - 1 - 1);
        Assert.Equal(32768, CliCommandLine.ComputeCommandLineLength(exe, [arg]));
        var ex = Assert.Throws<BackendException>(() => CliCommandLine.RequireFits(exe, [arg], "MyConnection"));
        Assert.Equal(BackendErrorKind.NotConfigured, ex.Kind);
        Assert.Contains("MyConnection", ex.Message);
    }

    [Fact]
    public void Escapes_arguments_and_computes_length_accurately()
    {
        var exe = @"C:\Program Files\Codex\codex.exe";
        var args = new[] { "-c", "model_verbosity=\"low\"", @"C:\path with spaces\" };
        var formatted = CliCommandLine.FormatCommandLine(exe, args);
        Assert.Equal(@"""C:\Program Files\Codex\codex.exe"" -c ""model_verbosity=\""low\"""" ""C:\path with spaces\\""", formatted);
        Assert.Equal(formatted.Length + 1, CliCommandLine.ComputeCommandLineLength(exe, args));
    }

    [Theory]
    [InlineData(@"C:\tools\cli.exe")]
    [InlineData(@"C:\Program Files\tools\cli.exe")]
    [InlineData("\"C:\\tools\\cli.exe\"")]
    public void Validation_formats_the_same_command_line_as_launch(string exe)
    {
        string[] args = ["", "plain", "a\tb", "say \"hello\"", @"C:\path with spaces\", "two\\\\\"quoted"];
        var launched = WindowsCommandLine.Build(exe, args);

        Assert.Equal(launched, CliCommandLine.FormatCommandLine(exe, args));
        Assert.Equal(launched.Length + 1, CliCommandLine.ComputeCommandLineLength(exe, args));
    }

    [Fact]
    public void Validation_counts_executable_quotes_at_the_create_process_limit()
    {
        const string exe = @"C:\app.exe";
        var limit = CliCommandLine.MaxCommandLineLength;
        var atLimit = new string('a', limit - WindowsCommandLine.Build(exe, ["a"]).Length);
        var overLimit = atLimit + "a";

        Assert.Equal(limit, WindowsCommandLine.Build(exe, [atLimit]).Length + 1);
        Assert.Equal(limit + 1, WindowsCommandLine.Build(exe, [overLimit]).Length + 1);
        CliCommandLine.RequireFits(exe, [atLimit], "profile");
        var ex = Assert.Throws<BackendException>(() => CliCommandLine.RequireFits(exe, [overLimit], "profile"));
        Assert.Equal(BackendErrorKind.NotConfigured, ex.Kind);
    }
}
