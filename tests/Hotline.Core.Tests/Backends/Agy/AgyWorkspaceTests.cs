using System.Diagnostics;
using Hotline.Core.Activation;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Platform;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Theming;

namespace Hotline.Core.Tests.Backends.Agy;

public sealed class AgyWorkspaceTests : TempDirTest
{
    private readonly ManualTimeProvider _clock = new();

    [Fact]
    public void Agent_file_keeps_default_components()
    {
        new AgyWorkspace(_dir, _clock).Ensure("Be a pirate.");
        var md = File.ReadAllText(Path.Combine(_dir, ".agents", "agents", "hotline.md"));
        Assert.StartsWith("---", md);
        Assert.Contains("name: hotline", md);
        Assert.Contains("Be a pirate.", md);
        Assert.DoesNotContain("excludeDefaultComponents", md);
    }

    [Fact]
    public void Image_names_are_sanitized_and_deduplicated()
    {
        var ws = new AgyWorkspace(_dir, _clock);
        var a = new Attachment("1", @"..\..\evil:name.png", AttachmentKind.Image, "image/png", [1]);
        var b = new Attachment("2", "evil_name.png", AttachmentKind.Image, "image/png", [2]);
        var paths = ws.SaveAttachments("m1", [a, b]);
        Assert.Equal(2, paths.Distinct().Count());
        Assert.All(paths, p => Assert.StartsWith("attachments/m1/", p));
        Assert.All(paths, p => Assert.DoesNotContain("..", p));
        Assert.All(paths, p => Assert.True(File.Exists(Path.Combine(_dir, p))));
    }

    [Fact]
    public void Prune_removes_old_attachment_folders()
    {
        var ws = new AgyWorkspace(_dir, _clock);
        ws.SaveAttachments("old", [new Attachment("1", "a.png", AttachmentKind.Image, "image/png", [1])]);
        ws.SaveAttachments("new", [new Attachment("2", "b.png", AttachmentKind.Image, "image/png", [1])]);
        Directory.SetLastWriteTimeUtc(Path.Combine(_dir, "attachments", "old"), _clock.GetUtcNow().UtcDateTime.AddDays(-3));
        Assert.Equal(1, ws.PruneAttachments(TimeSpan.FromDays(1)));
        Assert.False(Directory.Exists(Path.Combine(_dir, "attachments", "old")));
        Assert.True(Directory.Exists(Path.Combine(_dir, "attachments", "new")));
    }

    [Fact]
    public void Pruning_skips_a_folder_that_is_in_use()
    {
        var clock = new ManualTimeProvider();
        var ws = new AgyWorkspace(_dir, clock);
        ws.SaveAttachments("busy", [new Attachment("1", "a.png", AttachmentKind.Image, "image/png", [1])]);
        ws.SaveAttachments("free", [new Attachment("2", "a.png", AttachmentKind.Image, "image/png", [1])]);
        foreach (var name in new[] { "busy", "free" }) Directory.SetLastWriteTimeUtc(System.IO.Path.Combine(_dir, "attachments", name), clock.GetUtcNow().UtcDateTime.AddDays(-3));
        using var held = new FileStream(System.IO.Path.Combine(_dir, "attachments", "busy", "a.png"), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(1, ws.PruneAttachments(TimeSpan.FromDays(1)));
        Assert.True(Directory.Exists(System.IO.Path.Combine(_dir, "attachments", "busy")));
    }

    [Theory]
    [InlineData("con.png")]
    [InlineData("NUL.png")]
    [InlineData("com1.jpg")]
    public void Windows_device_names_are_not_used_as_attachment_names(string name)
    {
        var ws = new AgyWorkspace(_dir, new ManualTimeProvider());
        var paths = ws.SaveAttachments("m", [new Attachment("1", name, AttachmentKind.Image, "image/png", [1])]);
        Assert.True(File.Exists(System.IO.Path.Combine(_dir, paths[0])));
    }
}
