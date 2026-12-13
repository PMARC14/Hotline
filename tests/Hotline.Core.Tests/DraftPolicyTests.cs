using Hotline.Core.Chat;
using static Hotline.Core.Chat.DraftPolicy.PreparationResult;

namespace Hotline.Core.Tests;

public sealed class DraftPolicyTests
{
    [Theory]
    [InlineData(" \t", false, false, false, null, false)]
    [InlineData("hello", false, false, false, null, true)]
    [InlineData("", true, false, false, null, true)]
    [InlineData("", false, true, false, null, true)]
    [InlineData("", false, false, true, null, true)]
    [InlineData("", false, false, false, "question", true)]
    public void Text_attachments_voice_preparation_and_editing_each_count_as_a_draft(
        string text, bool hasAttachments, bool voiceActive, bool preparing, string? editTarget, bool expected)
    {
        var draft = new DraftPolicy { Preparing = preparing, EditTarget = editTarget };

        Assert.Equal(expected, draft.HasDraft(text, hasAttachments, voiceActive));
    }

    [Theory]
    [InlineData("question", 1, "question", 1, false)]
    [InlineData("question", 1, "question, shorter", 1, true)]
    [InlineData("question", 0, "question", 1, true)]
    [InlineData("question", 2, "question", 1, true)]
    public void An_edit_is_dirty_once_its_text_or_files_differ_from_where_it_began(
        string began, int beganFiles, string text, int files, bool dirty)
    {
        var draft = new DraftPolicy();
        draft.BeginEdit("m1", began, beganFiles);

        Assert.Equal(dirty, draft.IsEditDirty(text, files));
    }

    [Fact]
    public void Without_an_edit_nothing_is_a_dirty_edit()
    {
        var draft = new DraftPolicy();
        Assert.False(draft.IsEditDirty("typed", 1));
        draft.BeginEdit("m1", "a", 0);
        draft.EditTarget = null;
        Assert.False(draft.IsEditDirty("typed", 1));
    }

    [Theory]
    [InlineData(true, "original", "original", "original", true)]
    [InlineData(true, "original", "other", "original", false)]
    [InlineData(true, "original", null, "original", false)]
    [InlineData(true, null, "other", null, false)]
    [InlineData(false, "original", "other", null, true)]
    public void Only_a_composer_send_uses_and_checks_the_edit_target(
        bool fromBox, string? before, string? after, string? expectedTarget, bool canSend)
    {
        var draft = new DraftPolicy { EditTarget = before };
        var target = draft.EditTargetForSend(fromBox);
        draft.EditTarget = after;

        Assert.Equal(expectedTarget, target);
        Assert.Equal(canSend, draft.HasSameEditTarget(fromBox, target));
    }

    [Theory]
    [InlineData(true, "draft", true)]
    [InlineData(true, "draft ", false)]
    [InlineData(false, "draft", false)]
    public void Only_a_composer_send_with_unchanged_text_clears_the_box(bool fromBox, string current, bool expected)
    {
        Assert.Equal(expected, DraftPolicy.ShouldClearText(fromBox, "draft", current));
    }

    [Theory]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(false, false, false, false)]
    public void Turn_changes_wait_for_the_answer_preparation_and_transcript(bool busy, bool preparing, bool restored, bool expected)
    {
        var draft = new DraftPolicy { Preparing = preparing };

        Assert.Equal(expected, draft.CanChangeTurns(busy, restored));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Attachment_preparation_assumes_image_support_when_the_backend_is_missing(bool? images, bool expected)
    {
        var capabilities = images is { } supported ? new BackendCapabilities(supported, TextFiles: true) : null;

        Assert.Equal(expected, DraftPolicy.TakesImages(capabilities));
    }

    [Theory]
    [InlineData(1, false, true, DestinationChanged)]
    [InlineData(1, true, false, DestinationChanged)]
    [InlineData(0, false, true, Stopped)]
    [InlineData(0, true, true, Busy)]
    [InlineData(0, true, false, Ready)]
    public void A_destination_change_takes_priority_after_attachment_preparation(
        long currentDestination, bool prepared, bool busy, DraftPolicy.PreparationResult expected)
    {
        Assert.Equal(expected, DraftPolicy.CheckPreparation(0, currentDestination, prepared, busy));
    }
}
