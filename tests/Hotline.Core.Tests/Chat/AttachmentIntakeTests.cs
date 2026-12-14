using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Chat;

/// <summary>The intake rules moved out of AttachmentPanel unchanged: the read limit and the one selection chip.</summary>
public sealed class AttachmentIntakeTests
{
    private static readonly AttachmentLimits Limits = new(MaxCount: 2);

    [Fact]
    public void An_image_may_be_read_large_and_anything_else_up_to_the_image_limit()
    {
        Assert.Equal(AttachmentFactory.MaxBitmapInputBytes, AttachmentFactory.MaxInputBytes("shot.png", "image/png", Limits));
        Assert.Equal((ulong)Limits.MaxImageBytes, AttachmentFactory.MaxInputBytes("notes.md", null, Limits));
    }

    [Fact]
    public void The_selection_is_one_chip_that_new_text_replaces_and_the_same_text_leaves_alone()
    {
        var tray = new AttachmentTray(Limits);
        Assert.True(tray.SetSelection(SelectionAttachment.Create("first", "Word")!));
        Assert.False(tray.SetSelection(SelectionAttachment.Create("first", "Word")!));
        Assert.True(tray.SetSelection(SelectionAttachment.Create("second", "Word")!));
        Assert.Single(tray.Items);
        Assert.Equal("second", Assert.Single(tray.Items).AsText());
    }

    [Fact]
    public void A_tray_full_of_other_attachments_refuses_the_selection()
    {
        var tray = new AttachmentTray(Limits);
        var file = SelectionAttachment.Create("a file", null)!;
        tray.Add(file);
        tray.Add(SelectionAttachment.Create("another", null)!);
        Assert.Throws<AttachmentRejectedException>(() => tray.SetSelection(SelectionAttachment.Create("picked", null)!));
        Assert.Equal(2, tray.Items.Count);
        tray.Remove(file.Id);
        Assert.True(tray.SetSelection(SelectionAttachment.Create("picked", null)!));
        Assert.True(tray.SetSelection(SelectionAttachment.Create("picked again", null)!)); // replaces it: no stale chip holds a place
        Assert.Equal(2, tray.Items.Count);
    }
}
