using Hotline.Core.Chat;

namespace Hotline.Core.Backends.Agy;

/// <summary>
/// Added to agy's workspace (--add-dir; agy runs in the home folder): holds the custom "hotline" agent and per-message
/// image and PDF attachments (pruned after a day).
/// </summary>
public sealed class AgyWorkspace(string root, TimeProvider clock)
{
    public string Root { get; } = root;

    private string AttachmentsDir => Path.Combine(Root, "attachments");

    // Do NOT add excludeDefaultComponents: it drops the default permissions (workspace reads get denied).
    public static string AgentMarkdownFor(string systemPrompt) => $"""
        ---
        name: hotline
        description: Fast conversational assistant for the Hotline popup.
        tools:
          - view_file
        ---
        {systemPrompt.Trim()}

        When the user lists attached images or PDF files, use view_file to look at them.
        Do not run commands, browse the web or edit files in this mode.
        """;

    public void Ensure(string systemPrompt)
    {
        var agentDir = Path.Combine(Root, ".agents", "agents");
        Directory.CreateDirectory(agentDir);
        Directory.CreateDirectory(AttachmentsDir);
        var agentFile = Path.Combine(agentDir, "hotline.md");
        var markdown = AgentMarkdownFor(systemPrompt);
        if (!File.Exists(agentFile) || File.ReadAllText(agentFile) != markdown)
            File.WriteAllText(agentFile, markdown);
    }

    /// <summary>Saves a message's images and PDFs in its own folder; returns their paths relative to <see cref="Root"/>.</summary>
    public IReadOnlyList<string> SaveAttachments(string messageId, IReadOnlyList<Attachment> attachments)
    {
        if (attachments.Count == 0) return [];
        var safeId = AttachmentFiles.SafeFileName(messageId);
        return AttachmentFiles.Save(Path.Combine(AttachmentsDir, safeId), attachments)
            .Select(p => $"attachments/{safeId}/{Path.GetFileName(p)}").ToList();
    }

    public int PruneAttachments(TimeSpan olderThan)
    {
        if (!Directory.Exists(AttachmentsDir)) return 0;
        var cutoff = clock.GetUtcNow().UtcDateTime - olderThan;
        var removed = 0;
        foreach (var dir in Directory.EnumerateDirectories(AttachmentsDir))
        {
            if (Directory.GetLastWriteTimeUtc(dir) >= cutoff) continue;
            // A folder agy still has open can't be deleted yet: leave it for the next prune.
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            removed++;
        }
        return removed;
    }
}
