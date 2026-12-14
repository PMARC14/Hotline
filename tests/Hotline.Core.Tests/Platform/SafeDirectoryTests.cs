using System.Diagnostics;
using Hotline.Core.Platform;
using Hotline.Core.Processes;

namespace Hotline.Core.Tests.Platform;

public sealed class SafeDirectoryTests : TempDirTest
{
    [Theory]
    [InlineData(0xA000000Cu, true)]  // IO_REPARSE_TAG_SYMLINK
    [InlineData(0xA0000003u, true)]  // IO_REPARSE_TAG_MOUNT_POINT
    [InlineData(0xA000001Du, true)]  // IO_REPARSE_TAG_LX_SYMLINK (name surrogate)
    [InlineData(0x9000001Au, false)] // IO_REPARSE_TAG_CLOUD (OneDrive placeholder)
    [InlineData(0x9000701Au, false)] // IO_REPARSE_TAG_CLOUD_7
    [InlineData(0x8000001Bu, false)] // IO_REPARSE_TAG_APPEXECLINK
    [InlineData(0x80000017u, false)] // IO_REPARSE_TAG_WOF
    [InlineData(0x80000013u, false)] // IO_REPARSE_TAG_DEDUP
    public void Only_links_are_link_reparse_tags(uint tag, bool link) =>
        Assert.Equal(link, SafeDirectory.IsLinkReparseTag(tag));

    [Fact]
    public void A_plain_local_file_is_unlinked_and_a_missing_one_is_reported_as_missing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path policy");
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "plain.txt");
        File.WriteAllText(file, "x");
        Assert.True(SafeDirectory.IsUnlinkedLocalPath(file, directory: false));
        Assert.Equal(SafeDirectory.PathCheck.Unlinked, SafeDirectory.CheckLocalPath(file, directory: false));
        var missing = SafeDirectory.CheckLocalPath(Path.Combine(_dir, "missing.txt"), directory: false);
        Assert.Equal(SafeDirectory.PathCheck.NotFound, missing);
        Assert.False(SafeDirectory.IsUnlinkedLocalPath(Path.Combine(_dir, "missing.txt"), directory: false));
    }

    [Fact]
    public async Task A_junction_in_the_path_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path policy");
        var target = Directory.CreateDirectory(Path.Combine(_dir, "target")).FullName;
        File.WriteAllText(Path.Combine(target, "in.txt"), "x");
        using var mklink = ProcessLaunches.Start(new ProcessStartInfo("cmd.exe", "/d /c mklink /J linked target")
        {
            WorkingDirectory = _dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        });
        Assert.NotNull(mklink);
        await mklink.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, mklink.ExitCode);
        var link = Path.Combine(_dir, "linked");
        try
        {
            Assert.Equal(SafeDirectory.PathCheck.Linked, SafeDirectory.CheckLocalPath(Path.Combine(link, "in.txt"), directory: false));
            Assert.Equal(SafeDirectory.PathCheck.Linked, SafeDirectory.CheckLocalPath(link, directory: true));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void A_file_symlink_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path policy");
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "real.txt");
        File.WriteAllText(file, "x");
        var link = Path.Combine(_dir, "sym.txt");
        try { File.CreateSymbolicLink(link, file); }
        catch (IOException ex) when ((ex.HResult & 0xffff) == 1314)
        { Assert.Skip("Creating file symlinks requires Developer Mode or symlink privilege."); }
        Assert.Equal(SafeDirectory.PathCheck.Linked, SafeDirectory.CheckLocalPath(link, directory: false));
    }
}
