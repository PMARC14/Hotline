using Hotline.Core.Chat;
using static Hotline.Core.Chat.DraftPolicy.PreparationResult;

namespace Hotline.Core.Tests.Chat;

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
        var draft = new DraftPolicy { EditTarget = editTarget };
        if (preparing) draft.BeginPreparation();

        Assert.Equal(expected, draft.HasDraft(text, hasAttachments, voiceActive));
    }

    [Theory]
    [InlineData("question", "a", "question", "a", false)]
    [InlineData("question", "a", "question, shorter", "a", true)]
    [InlineData("question", "", "question", "a", true)]
    [InlineData("question", "a b", "question", "a", true)]
    [InlineData("question", "a", "question", "b", true)] // a.pdf removed, b.pdf added: same count, other file
    [InlineData("question", "a b", "question", "b a", true)] // reordered
    public void An_edit_is_dirty_once_its_text_or_files_differ_from_where_it_began(
        string began, string beganFiles, string text, string files, bool dirty)
    {
        var draft = new DraftPolicy();
        draft.BeginEdit("m1", began, Ids(beganFiles));

        Assert.Equal(dirty, draft.IsEditDirty(text, Ids(files)));
    }

    private static string[] Ids(string ids) => ids.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Without_an_edit_nothing_is_a_dirty_edit()
    {
        var draft = new DraftPolicy();
        Assert.False(draft.IsEditDirty("typed", ["x"]));
        draft.BeginEdit("m1", "a", []);
        draft.EditTarget = null;
        Assert.False(draft.IsEditDirty("typed", ["x"]));
    }

    [Fact]
    public void A_new_preparation_or_a_cancel_stops_the_one_running_and_only_the_current_one_ends_preparing()
    {
        var draft = new DraftPolicy();
        var first = draft.BeginPreparation();
        Assert.True(draft.Preparing);

        draft.CancelPreparation(); // new chat, another connection, Stop
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(draft.Preparing); // a send right after is not swallowed while the old one unwinds

        var second = draft.BeginPreparation();
        draft.EndPreparation(first); // the abandoned preparation finishing late
        Assert.True(draft.Preparing);
        Assert.False(second.Token.IsCancellationRequested);
        draft.EndPreparation(second);
        Assert.False(draft.Preparing);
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
        var draft = new DraftPolicy();
        if (preparing) draft.BeginPreparation();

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
