using Hotline.Core.Settings;
using Hotline.Core.Windowing;
using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests.Diagnostics;

public sealed class SupportBundlePrivacyTests : TempDirTest
{
    [Fact]
    public void Bundle_masks_legacy_continue_arguments_and_their_continuations()
    {
        var log = WriteLog(l =>
        {
            l.Info("continued in viewer.exe (private question\nprivate transcript)");
            l.Info("chat view ready");
        });

        var bundled = SupportBundle.LogForBundle(log);

        Assert.DoesNotContain("private", bundled);
        Assert.DoesNotContain("viewer.exe", bundled);
        Assert.Contains("INFO continued in", bundled);
        Assert.Contains("INFO chat view ready", bundled);
    }

    [Theory]
    [InlineData("MCP server files failed: System.IO.IOException: Server exited (code 1): private stderr tail")]
    [InlineData("mCp server files FAILED: System.IO.IOException: private stderr tail")]
    [InlineData("tool files/read failed: ModelContextProtocol.McpException: private tool response")]
    [InlineData("TOOL files/read FAILED: ModelContextProtocol.McpException: private tool response")]
    public void Bundle_masks_MCP_failures_and_all_exception_continuations(string failure)
    {
        var log = WriteLog(l =>
        {
            l.Error(failure + "\nprivate second line\r\n ---> System.Exception: private inner exception\n   at Hotline.Core.Tools.StdioMcpSession.ConnectAsync()");
            l.Info("tool files/read: ok (4 chars)");
        });

        var bundled = SupportBundle.LogForBundle(log);

        Assert.DoesNotContain("private", bundled);
        Assert.DoesNotContain("ConnectAsync", bundled);
        Assert.Contains("ERROR mcp [server output]", bundled);
        Assert.Contains("INFO tool files/read: ok (4 chars)", bundled);
    }

    [Fact]
    public void Bundle_masks_older_cli_error_text_but_keeps_the_new_category_lines()
    {
        var log = WriteLog(l =>
        {
            l.Error("codex turn failed: Error: opaque-credential-9f8e7d6c5b4a3210\nsecond private line");
            l.Error("claude turn failed: another opaque-secret");
            l.Info("codex resume failed, starting a new session: private stderr");
            l.Error("codex turn failed: RateLimited (40 chars of provider output not logged)");
        });

        var bundled = SupportBundle.LogForBundle(log);

        Assert.DoesNotContain("opaque", bundled);
        Assert.DoesNotContain("private", bundled);
        Assert.Contains("codex turn failed: RateLimited (40 chars of provider output not logged)", bundled);
    }

    [Fact]
    public void Bundle_drops_orphaned_continuations_from_the_start_of_a_log_tail()
    {
        const string log = "    private continuation\n       at Stack.Frame()\r\n2026-12-09T10:00:05 INFO chat view ready\r\n";

        Assert.Equal("2026-12-09T10:00:05 INFO chat view ready\r\n", SupportBundle.LogForBundle(log));
    }

    [Fact]
    public void Report_never_holds_a_secret_shaped_value_of_a_toolbar_warning()
    {
        const string secret = "0123456789abcdef0123456789abcd";
        var model = ToolbarModel.Resolve("{ \"version\": 3, \"style\": { \"width\": {\"token\":\"" + secret + "\"} } }");
        Assert.NotEmpty(model.Warnings);
        var facts = new SupportBundle.Facts("1", "Windows", ".NET", true, [.. model.Warnings.Select(w => w.LogText)], "bar");
        Assert.DoesNotContain(secret, SupportBundle.Report(facts, new HotlineSettings()));
        Assert.DoesNotContain(secret, string.Join("\n", model.Warnings.Select(w => w.LogText)));
        // a plain problem string with the cut-off shape (no closing quote) is scrubbed by the report as well
        var cut = new SupportBundle.Facts("1", "Windows", ".NET", true, ["style.width {\"token\":\"" + secret], "bar");
        Assert.DoesNotContain(secret, SupportBundle.Report(cut, new HotlineSettings()));
    }

    private string WriteLog(Action<FileLog> write)
    {
        var path = Path.Combine(_dir, "hotline.log");
        write(new FileLog(path));
        return File.ReadAllText(path);
    }
}
