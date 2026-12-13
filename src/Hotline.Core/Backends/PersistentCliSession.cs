using System.Runtime.CompilerServices;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends;

/// <summary>Owns the persistent process and its conversation across turns.</summary>
internal sealed class PersistentCliSession(ConnectionProfile profile, FileLog log, string cliName, string logName,
    string resumeNoun, Func<string, BackendException> mapError, Func<PersistentCliSession.ITurnParser> createParser,
    bool reportsUnkeptSessions = false, bool requiresMatchingResumeId = false, bool readStderrOnWriteFailure = false,
    Action<string>? prepareWorkspace = null) : IAsyncDisposable
{
    internal interface ITurnParser
    {
        bool Completed { get; }
        string? Error { get; }
        string? SessionId { get; }
        IEnumerable<ChatDelta> Feed(string line);
    }

    internal sealed record Launch(ILineProcess Process, string WorkingDirectory, string LogMessage);
    internal delegate Launch StartProcess(string exe, string prompt, CliSession? resume);
    internal delegate string UserLine(IReadOnlyList<ChatMessage> replay, string? prompt);

    private ILineProcess? _process;
    private readonly SemaphoreSlim _turnGate = new(1, 1);
    private int _knownCount;
    private string? _knownFirstId;
    private string? _startedPrompt;
    private string? _sessionId;
    private string _cwd = "";

    public CliSession? Resume { get; set; }

    public async IAsyncEnumerable<ChatDelta> StreamAsync(IReadOnlyList<ChatMessage> conversation,
        Func<string> locateExe, Func<string> systemPrompt, StartProcess launch, Func<ChatMessage, UserLine> prepareUserLine,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // New chat may send again while the cancelled turn is still unwinding.
        // Keep its process cleanup and session bookkeeping ahead of the next turn.
        await _turnGate.WaitAsync(ct);
        try
        {
            await foreach (var delta in StreamTurnAsync(conversation, locateExe, systemPrompt, launch, prepareUserLine, ct))
                yield return delta;
        }
        finally { _turnGate.Release(); }
    }

    private async IAsyncEnumerable<ChatDelta> StreamTurnAsync(IReadOnlyList<ChatMessage> conversation,
        Func<string> locateExe, Func<string> systemPrompt, StartProcess launch, Func<ChatMessage, UserLine> prepareUserLine,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (conversation.Count == 0 || conversation[^1].Role != ChatRole.User)
            throw new ArgumentException("The conversation must end with a user message.", nameof(conversation));
        var exe = locateExe();

        var user = conversation[^1];
        var prior = conversation.Take(conversation.Count - 1).ToList();
        var prompt = systemPrompt();
        var resume = profile.KeepCliSessions && Resume is { } r && CliSession.IsValidId(r.Id) ? r : null;
        var fresh = false;
        var resuming = false;
        var promptChanged = _startedPrompt is not null && prompt != _startedPrompt;
        if (_process is null || _process.HasExited || prompt != _startedPrompt
            || (resume is not null ? resume.Id != _sessionId : prior.Count != _knownCount || (prior.Count > 0 && prior[0].Id != _knownFirstId)))
        {
            await StartAsync(exe, prompt, resume, launch);
            resuming = resume is not null;
            fresh = !resuming;
        }

        _knownCount = -1; // until this turn succeeds, the session's context is suspect
        _knownFirstId = null;

        var userLine = prepareUserLine(user);
        for (var attempt = 0; ; attempt++)
        {
            var line = userLine(fresh ? prior : [], fresh || promptChanged ? prompt : null);
            var process = _process!;
            // Stop explicitly where cancellation is observed: a ct.Register callback can be unregistered before it
            // runs when the pending read's own cancellation completes first (LIFO callbacks + inline continuations).
            try { await process.WriteLineAsync(line, ct); }
            catch (OperationCanceledException) { await StopAsync(); throw; }
            catch (IOException) when (readStderrOnWriteFailure) { /* the CLI already exited: stderr explains below */ }

            var parser = createParser();
            var answered = false;
            var resumeFailed = false;
            while (!parser.Completed)
            {
                string? output;
                try { output = await process.ReadLineAsync(ct); }
                catch (OperationCanceledException) { await StopAsync(); throw; }
                if (output is null)
                {
                    ct.ThrowIfCancellationRequested();
                    await process.WaitForExitAsync(TimeSpan.FromSeconds(2)); // let the final stderr arrive
                    var tail = process.StandardErrorTail;
                    await StopAsync();
                    if (tail.Length > 0 && mapError(tail) is { Kind: not BackendErrorKind.Failed } mapped) throw mapped;
                    if (resuming && !answered) { resumeFailed = true; break; }
                    throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Cli_Stopped, cliName) + (tail.Length > 0 ? " " + tail : ""));
                }
                foreach (var delta in parser.Feed(output))
                {
                    answered |= delta.Text.Length > 0;
                    yield return delta;
                }
                if (parser.SessionId is { } sid && sid != _sessionId && CliSession.IsValidId(sid))
                {
                    if (requiresMatchingResumeId && resuming && sid != resume!.Id) { resumeFailed = true; break; }
                    _sessionId = sid;
                    if (reportsUnkeptSessions || profile.KeepCliSessions)
                        yield return new ChatDelta("", Session: new CliSession(sid, _cwd));
                }
            }
            // Only a plain failure before an answer means the conversation couldn't be resumed.
            if (!resumeFailed && resuming && parser.Error is { } resumeError && !answered
                && mapError(resumeError) is { Kind: BackendErrorKind.Failed }) resumeFailed = true;

            if (resumeFailed)
            {
                log.Info($"{logName} couldn't resume {resumeNoun} {resume!.Id}; starting a new one");
                await StopAsync();
                if (attempt > 0 || prior.Count == 0) // nothing to replay (Hotline kept only the record)
                    throw new BackendException(BackendErrorKind.Failed, L.F(Strings.Cli_ResumeFailed, profile.Name));
                await StartAsync(exe, prompt, null, launch);
                resuming = false;
                fresh = true;
                continue;
            }
            if (parser.Error is { } error)
            {
                var mapped = mapError(error);
                log.Error($"{logName} turn failed: {mapped.Kind} ({error.Length} chars of provider output not logged)");
                throw mapped;
            }
            break;
        }
        _knownCount = conversation.Count + 1; // + the assistant reply the controller is about to append
        _knownFirstId = conversation[0].Id;
    }

    private async Task StartAsync(string exe, string prompt, CliSession? resume, StartProcess launch)
    {
        await StopAsync();
        if (prepareWorkspace is not null)
        {
            prepareWorkspace(prompt);
            _startedPrompt = prompt; // agy's agent file is updated even if the process fails to start
        }
        var started = launch(exe, prompt, resume);
        _process = started.Process;
        _startedPrompt = prompt;
        _cwd = started.WorkingDirectory;
        _sessionId = null;
        log.Info(started.LogMessage);
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task StopAsync()
    {
        var p = Interlocked.Exchange(ref _process, null);
        if (p is not null) await p.DisposeAsync();
    }

    /// <summary>Inherit mode's folder: the configured one (env vars expanded) or, when none is set, the user folder.</summary>
    public static string WorkingDirectory(ConnectionProfile profile, string homeDirectory)
    {
        if (string.IsNullOrWhiteSpace(profile.WorkingDirectory)) return homeDirectory;
        var dir = Environment.ExpandEnvironmentVariables(profile.WorkingDirectory.Trim());
        return Platform.SafeDirectory.IsLocal(dir) && Directory.Exists(dir) ? dir : throw new BackendException(BackendErrorKind.NotConfigured,
            L.F(Strings.Cli_NoFolder, profile.Name, dir));
    }
}
