using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends.ClaudeCode;

/// <summary>
/// Chat through the user's installed Claude Code CLI (their own login and plan), one persistent stream-json session
/// per conversation. With keepCliSessions the session is kept in Claude Code's history and a restarted one resumes it
/// (--resume, in the folder it began in). If the session is lost and can't be resumed (cancel, crash, new chat,
/// unknown ID, prompt change without kept sessions) the next turn starts a fresh process and replays the
/// conversation as text. Images and PDFs go inline as base64 content blocks.
/// </summary>
public sealed class ClaudeCodeBackend(ConnectionProfile profile, Func<string?> locateExe, ILineProcessFactory processes,
    FileLog log, Func<ConnectionProfile, string> systemPrompt, string homeDirectory) : IChatBackend, ICliSessionBackend
{
    // With --no-session-persistence there is no session to report. If stdin breaks, stderr explains why.
    private readonly PersistentCliSession _session = new(profile, log, "Claude Code", "claude", "session", ClaudeErrors.Map,
        () => new TurnParser(), readStderrOnWriteFailure: true);

    public string Id => profile.Id;
    public string DisplayName => profile.Name;
    public BackendCapabilities Capabilities { get; } = new(Images: true, TextFiles: true, Documents: true);
    public CliSession? Resume { get => _session.Resume; set => _session.Resume = value; }

    public IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken ct) =>
        _session.StreamAsync(conversation,
            () => locateExe() ?? throw new BackendException(BackendErrorKind.NotInstalled, Strings.Claude_NotInstalled),
            () => systemPrompt(profile), Launch, PrepareUserLine, ct);

    public ValueTask DisposeAsync() => _session.DisposeAsync();

    private static PersistentCliSession.UserLine PrepareUserLine(ChatMessage user)
    {
        // PDFs go inline like images: chat only runs with no tools (--tools ""), so a saved file couldn't be opened.
        var images = user.Attachments.Where(a => a.Kind is AttachmentKind.Image or AttachmentKind.Document).ToList();
        var texts = user.Attachments.Where(a => a.Kind == AttachmentKind.Text).Select(a => (a.Name, a.AsText())).ToList();
        return (replay, _) => ClaudeCodeProtocol.UserLine(ClaudeCodeProtocol.ComposeText(user.Text, texts, replay), images);
    }

    private PersistentCliSession.Launch Launch(string exe, string prompt, CliSession? resume)
    {
        var inherit = profile.Tools == ToolMode.Inherit;
        var cwd = inherit ? PersistentCliSession.WorkingDirectory(profile, homeDirectory) : homeDirectory;
        // Claude Code finds sessions by folder (recreated below if gone).
        if (resume is { WorkingDirectory: { Length: > 0 } was } && Platform.SafeDirectory.IsLocal(was)) cwd = was;
        Directory.CreateDirectory(cwd);
        var args = ClaudeCodeProtocol.BuildArgs(profile, prompt).ToList();
        if (resume is not null) args.AddRange(["--resume", resume.Id]);
        CliCommandLine.RequireFits(exe, args, profile.Name);
        ILineProcess process;
        try { process = processes.Start(exe, args, cwd); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 206)
        {
            throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Cli_CommandTooLong, profile.Name), ex);
        }
        return new(process, cwd,
            $"claude started: {exe} ({(inherit ? "own tools" : "chat only")}, model {profile.Model ?? "default"}, effort {profile.Effort ?? "default"}{(resume is null ? "" : ", resuming")})");
    }

    private sealed class TurnParser : PersistentCliSession.ITurnParser
    {
        private readonly ClaudeTurnParser _parser = new();
        public bool Completed => _parser.Completed;
        public string? Error => _parser.Error;
        public string? SessionId => _parser.SessionId;
        public IEnumerable<ChatDelta> Feed(string line) => _parser.Feed(line);
    }
}
