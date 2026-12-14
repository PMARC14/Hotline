using Hotline.Core.Backends;
using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Backends;

/// <summary>Review fixes for saved CLI attachments (PDF branch): pruning, collisions, name bounds, device names.</summary>
public sealed class AttachmentFilesTests : TempDirTest
{
    private static Attachment Doc(string name, byte b = 1) => new(Ids.New(), name, AttachmentKind.Document, "application/pdf", [b]);

    [Fact]
    public void PruneFolders_removes_folders_older_than_the_cutoff_and_keeps_new_ones()
    {
        var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        Directory.CreateDirectory(Path.Combine(_dir, "old"));
        Directory.CreateDirectory(Path.Combine(_dir, "new"));
        Directory.SetLastWriteTimeUtc(Path.Combine(_dir, "old"), now.AddDays(-3));
        Directory.SetLastWriteTimeUtc(Path.Combine(_dir, "new"), now.AddHours(-1));
        Assert.Equal(1, AttachmentFiles.PruneFolders(_dir, TimeSpan.FromDays(1), now));
        Assert.False(Directory.Exists(Path.Combine(_dir, "old")));
        Assert.True(Directory.Exists(Path.Combine(_dir, "new")));
        Assert.Equal(0, AttachmentFiles.PruneFolders(Path.Combine(_dir, "missing"), TimeSpan.FromDays(1), now));
    }

    [Fact]
    public void Codex_scratch_prune_removes_old_image_files_and_legacy_attachment_folders()
    {
        var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var workspace = Path.Combine(_dir, "codex", "Hotline");
        var images = Path.Combine(_dir, "codex", "images");
        Directory.CreateDirectory(images);
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(workspace)!, "attachments", "old"));
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(workspace)!, "attachments", "new"));
        File.WriteAllBytes(Path.Combine(images, "old.png"), [1]);
        File.WriteAllBytes(Path.Combine(images, "new.png"), [1]);
        File.WriteAllBytes(Path.Combine(images, "locked.png"), [1]);
        File.SetLastWriteTimeUtc(Path.Combine(images, "old.png"), now.AddDays(-3));
        File.SetLastWriteTimeUtc(Path.Combine(images, "locked.png"), now.AddDays(-3));
        File.SetLastWriteTimeUtc(Path.Combine(images, "new.png"), now.AddHours(-1));
        Directory.SetLastWriteTimeUtc(Path.Combine(Path.GetDirectoryName(workspace)!, "attachments", "old"), now.AddDays(-3));
        Directory.SetLastWriteTimeUtc(Path.Combine(Path.GetDirectoryName(workspace)!, "attachments", "new"), now.AddHours(-1));
        using var open = new FileStream(Path.Combine(images, "locked.png"), FileMode.Open, FileAccess.Read, FileShare.None);

        Hotline.Core.Backends.Codex.CodexBackend.PruneScratch(workspace, TimeSpan.FromDays(1), now); // a locked file must not throw

        Assert.False(File.Exists(Path.Combine(images, "old.png")));
        Assert.True(File.Exists(Path.Combine(images, "new.png")));
        Assert.True(File.Exists(Path.Combine(images, "locked.png")));
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(workspace)!, "attachments", "old")));
        Assert.True(Directory.Exists(Path.Combine(Path.GetDirectoryName(workspace)!, "attachments", "new")));
    }

    [Fact]
    public void Save_never_overwrites_an_existing_file_and_takes_the_next_suffix()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Path.Combine(_dir, "a.pdf"), [9]);
        File.WriteAllBytes(Path.Combine(_dir, "a-2.pdf"), [9]);
        var paths = AttachmentFiles.Save(_dir, [Doc("a.pdf", 1)]);
        Assert.Equal("a-3.pdf", Path.GetFileName(paths[0]));
        Assert.Equal([9], File.ReadAllBytes(Path.Combine(_dir, "a.pdf")));
        Assert.Equal([1], File.ReadAllBytes(paths[0]));
    }

    [Fact]
    public void Save_bounds_long_names_to_120_characters_with_the_extension_and_suffix_kept()
    {
        var name = new string('x', 300) + ".pdf";
        var paths = AttachmentFiles.Save(_dir, [Doc(name), Doc(name)]).Select(Path.GetFileName).ToList();
        Assert.Equal(2, paths.Distinct().Count());
        Assert.All(paths, p => { Assert.True(p!.Length <= 120); Assert.EndsWith(".pdf", p); });
        Assert.EndsWith("-2.pdf", paths[1]);
    }

    [Fact]
    public void Save_never_cuts_a_long_name_inside_a_surrogate_pair()
    {
        var name = new string('x', 115) + "\U0001F600\U0001F600.pdf"; // the pair straddles the cut for every suffix length
        foreach (var p in AttachmentFiles.Save(_dir, [Doc(name), Doc(name), Doc(name)]).Select(Path.GetFileName))
        {
            Assert.True(p!.Length <= 120);
            var stem = Path.GetFileNameWithoutExtension(p);
            for (var i = 0; i < stem.Length; i++)
                Assert.False(char.IsHighSurrogate(stem[i]) ^ (i + 1 < stem.Length && char.IsLowSurrogate(stem[i + 1])), $"lone surrogate in {p}");
        }
    }

    private sealed class FailingWrite(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("There is not enough space on the disk.");
        public override void Write(byte[] array, int offset, int count) => throw new IOException("There is not enough space on the disk.");
    }

    [Fact]
    public void A_failed_write_is_not_a_name_collision_it_surfaces_and_leaves_no_partial_file()
    {
        var creates = 0;
        Assert.Throws<IOException>(() => AttachmentFiles.Save(_dir, [Doc("a.pdf")], p => { creates++; return new FailingWrite(p); }));
        Assert.Equal(1, creates); // not retried under a-2.pdf, a-3.pdf...
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Name_attempts_are_bounded()
    {
        var creates = 0;
        Assert.Throws<IOException>(() => AttachmentFiles.Save(_dir, [Doc("a.pdf")], p =>
        {
            creates++;
            File.WriteAllBytes(p, [9]);
            throw new IOException("exists"); // looks like a collision every time
        }));
        Assert.Equal(AttachmentFiles.MaxNameAttempts, creates);
    }

    [Fact]
    public void Pruning_survives_an_unreadable_folder_listing_and_an_unreadable_folder()
    {
        var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(0, AttachmentFiles.PruneFolders(_dir, TimeSpan.FromDays(1), now,
            _ => throw new UnauthorizedAccessException(), _ => now.AddDays(-9)));
        foreach (var name in new[] { "locked", "old" }) Directory.CreateDirectory(Path.Combine(_dir, name));
        Assert.Equal(1, AttachmentFiles.PruneFolders(_dir, TimeSpan.FromDays(1), now, Directory.EnumerateDirectories,
            sub => Path.GetFileName(sub) == "locked" ? throw new UnauthorizedAccessException() : now.AddDays(-9)));
        Assert.True(Directory.Exists(Path.Combine(_dir, "locked")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "old")));
    }

    [Theory]
    [InlineData("COM¹.pdf")]
    [InlineData("com².png")]
    [InlineData("LPT³")]
    public void Superscript_device_names_are_prefixed(string name) =>
        Assert.StartsWith("_", AttachmentFiles.SafeFileName(name));
}
