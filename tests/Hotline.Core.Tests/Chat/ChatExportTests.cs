using Hotline.Core.Chat;
using Markdig;

namespace Hotline.Core.Tests.Chat;

/// <summary>Export a chat to a Markdown file; the same writer makes the "Continue in" handoff.</summary>
public sealed class ChatExportTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 29, 14, 5, 0, TimeSpan.Zero);

    private static readonly ChatMessage[] Chat =
    [
        new("1", ChatRole.User, "plan my trip", [new Attachment("a", "map.png", AttachmentKind.Image, "image/png", [1])], At),
        new("2", ChatRole.Assistant, "Sure:\n\n- day 1\n", [], At.AddMinutes(1), "claude"),
    ];

    [Theory]
    [InlineData(false, "[click](https://example.com)")]
    [InlineData(true, "[click](https://example.com)")]
    [InlineData(true, "file\n\n![image](https://example.com)")]
    public void Attachment_names_are_literal_in_export_and_handoff(bool restored, string name)
    {
        var message = restored
            ? new HistoryStore.Entry("1", ChatRole.User, "plan", At, null, [new(name, AttachmentKind.Text, "text/plain")]).ToMessage()
            : Chat[0] with { Attachments = [new Attachment("a", name, AttachmentKind.Text, "text/plain", [1])] };
        var html = Markdig.Markdown.ToHtml(ChatExport.Markdown("Trip", [message]), new Markdig.MarkdownPipelineBuilder()
            .UseAutoLinks().Build());

        Assert.DoesNotContain("<a ", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img ", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_handoff_names_roles_plainly()
    {
        var md = ChatExport.Markdown("Trip", Chat);
        Assert.Equal("# Trip\n\n## User\n\nplan my trip\n`[attached: map.png]`\n\n## Assistant\n\nSure:\n\n- day 1\n\n", md.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void An_export_names_who_wrote_each_message_and_when()
    {
        var md = ChatExport.Markdown("Trip", Chat, new ChatExport.Labels("You", id => id == "claude" ? "Claude Code" : "?", TimeZoneInfo.Utc));
        var lines = md.ReplaceLineEndings("\n").Split('\n');
        Assert.Contains("## You · 2026-11-29 14:05", lines);
        Assert.Contains("## Claude Code · 2026-11-29 14:06", lines);
    }

    [Fact]
    public void An_empty_title_gets_a_default()
    {
        Assert.StartsWith("# Hotline chat\n", ChatExport.Markdown("", Chat).ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("Trip to Rome", "Trip to Rome")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a b c d e f g h i j")]
    [InlineData("CON", "CON chat")]
    [InlineData("nul.txt", "nul chat.txt")]
    [InlineData("CON .log", "CON chat.log")]
    [InlineData("  ...  ", "Hotline chat")]
    [InlineData("tail dots...", "tail dots")]
    public void File_names_are_safe(string title, string expected)
    {
        Assert.Equal(expected + ".md", ChatExport.FileName(title));
    }

    [Fact]
    public void Long_titles_are_cut()
    {
        var name = ChatExport.FileName(new string('x', 300));
        Assert.True(name.Length <= ChatExport.MaxFileNameLength + 3);
        var emoji = ChatExport.FileName(new string('x', ChatExport.MaxFileNameLength - 1) + "😀 more");
        Assert.DoesNotContain(emoji, char.IsSurrogate); // never half a character
    }
}
