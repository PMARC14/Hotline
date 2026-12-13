using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends.Agy;

/// <summary>
/// Chat through the user's installed Antigravity CLI, kept running as one persistent stream-json session per
/// conversation (agy holds the context). agy keeps every conversation in its own history and reports its ID; with
/// keepCliSessions a restarted session resumes it (--conversation) instead of replaying. If the session is lost and
/// can't be resumed (cancel, crash, new chat, unknown ID) the next turn starts a new conversation and replays the
/// transcript Hotline has.
/// </summary>
public sealed class AgyBackend(ConnectionProfile profile, Func<string?> locateExe, AgyWorkspace workspace, ILineProcessFactory processes, FileLog log,
    Func<ConnectionProfile, string> systemPrompt, string homeDirectory, AgyProjects? projects = null)
    : IChatBackend, ICliSessionBackend
{
    // An unknown ID makes agy start a new conversation, so a resume must report the requested ID.
    private readonly PersistentCliSession _session = new(profile, log, "agy", "agy", "conversation", AgyErrors.Map,
        () => new TurnParser(), reportsUnkeptSessions: true, requiresMatchingResumeId: true,
        prepareWorkspace: prompt => workspace.Ensure(prompt));

    public string Id => profile.Id;
    public string DisplayName => profile.Name;
    public BackendCapabilities Capabilities { get; } = new(Images: true, TextFiles: true, Documents: true);
    public CliSession? Resume { get => _session.Resume; set => _session.Resume = value; }

    public IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken ct) =>
        _session.StreamAsync(conversation,
            () => locateExe() ?? throw new BackendException(BackendErrorKind.NotInstalled, Strings.Agy_NotInstalledBackend),
            () => systemPrompt(profile), Launch, PrepareUserLine, ct);

    public ValueTask DisposeAsync() => _session.DisposeAsync();

    private PersistentCliSession.UserLine PrepareUserLine(ChatMessage user)
    {
        var imageCount = user.Attachments.Count(a => a.Kind == AttachmentKind.Image);
        // One folder per message, images first: names stay unique across both.
        var saved = workspace.SaveAttachments(user.Id, [.. user.Attachments.Where(a => a.Kind == AttachmentKind.Image),
            .. user.Attachments.Where(a => a.Kind == AttachmentKind.Document)]);
        var texts = user.Attachments.Where(a => a.Kind == AttachmentKind.Text).Select(a => (a.Name, a.AsText())).ToList();
        var inheritMode = profile.Tools == ToolMode.Inherit;
        // agy runs in the home folder (or the user's own), so the added workspace's files go by full path.
        var paths = saved.Select(p => Path.Combine(workspace.Root, p.Replace('/', Path.DirectorySeparatorChar))).ToList();
        var images = paths.Take(imageCount).ToList();
        var documents = paths.Skip(imageCount).ToList();
        // Inherit mode has no agent file in use: the prompt rides in the message, including after an edit on resume.
        return (replay, prompt) => AgyProtocol.UserLine(AgyProtocol.ComposePrompt(user.Text, images, texts, replay,
            inheritMode ? prompt : null, documents));
    }

    private PersistentCliSession.Launch Launch(string exe, string prompt, CliSession? resume)
    {
        var inherit = profile.Tools == ToolMode.Inherit;
        // Chat only runs in the home folder too (so `agy --conversation` from a home terminal finds it); the workspace
        // (the hotline agent, attachments) is added to it.
        var cwd = inherit ? PersistentCliSession.WorkingDirectory(profile, homeDirectory) : homeDirectory;
        if (resume is { WorkingDirectory: { Length: > 0 } was } && Platform.SafeDirectory.IsLocal(was) && Directory.Exists(was)) cwd = was;
        var args = AgyProtocol.BuildArgs(profile, workspace.Root).ToList();
        if (resume is not null) args.AddRange(["--conversation", resume.Id]);
        // Group new chat-only conversations in the "Hotline" project when it exists; leave the user's own folders alone.
        else if (!inherit && projects is not null) args.AddRange(projects.ArgsFor(workspace.Root));
        var process = processes.Start(exe, args, cwd, AgyProtocol.Environment(profile));
        // Like the other CLIs: never the arguments themselves (extraArgs may hold a key).
        return new(process, cwd,
            $"agy started: {exe} ({(inherit ? "own tools" : "chat only")}, model {profile.Model ?? "default"}{(resume is null ? "" : ", resuming")})");
    }

    private sealed class TurnParser : PersistentCliSession.ITurnParser
    {
        private readonly AgyTurnParser _parser = new();
        public bool Completed => _parser.Completed;
        public string? Error => _parser.Error;
        public string? SessionId => _parser.SessionId;
        public IEnumerable<ChatDelta> Feed(string line) => _parser.Feed(line);
    }
}
