using System.Text;
using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Cli;

public sealed class AskRunner(Func<ConnectionProfile, IChatBackend?> createBackend)
{
    public const int Success = 0, Error = 1, UsageError = 2, Cancelled = 3, NoConnection = 4;

    /// <summary>Runs one turn. Pass a reader only for redirected stdin. The caller owns all three streams.</summary>
    public async Task<int> RunAsync(AskArguments arguments, ChatSettings settings, TextReader? stdin,
        TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConnectionProfile? selected;
            if (arguments.Connection is { } name && settings.Connections.Count > 0)
            {
                var matches = settings.Connections.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches.Length == 0) return await FailAsync(stderr, UsageError, $"Unknown connection '{name}'.");
                if (matches.Length > 1) return await FailAsync(stderr, UsageError, $"More than one connection is named '{name}'.");
                selected = matches[0];
            }
            else
            {
                var id = ConnectionSelection.Resolve(settings, selectedId: null);
                // A missing saved default must not send the prompt to a different provider.
                selected = !string.IsNullOrEmpty(id) && id.Equals(settings.DefaultBackend, StringComparison.OrdinalIgnoreCase)
                    ? settings.Connections.First(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    : null;
            }

            if (selected is null)
                return await FailAsync(stderr, NoConnection, "No connection configured for ask. Set a default in Hotline or pass --connection.");
            if (ConnectionTypes.IsCli(selected.Type))
                return await FailAsync(stderr, Error, "Ask requires an API or local connection.");
            if (!BackendFactory.IsAvailable(selected.Type))
                return await FailAsync(stderr, Error, "This connection type is unavailable.");
            if (selected.EndpointHasWrongType)
                return await FailAsync(stderr, Error, $"The endpoint for '{ApiCommon.Name(selected)}' must be a string or null.");
            if (!Uri.TryCreate(ApiCommon.Endpoint(selected), UriKind.Absolute, out var endpoint)
                || !(endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)))
                return await FailAsync(stderr, Error, "The connection endpoint must use HTTPS or loopback HTTP.");

            var profile = JsonSerializer.Deserialize<ConnectionProfile>(
                JsonSerializer.SerializeToElement(selected, SettingsStore.ConnectionOptions), SettingsStore.ConnectionOptions)!;
            profile.Id = selected.Id; // The connection ID comes from the filename and is not part of the JSON.
            profile.Model = (arguments.Model ?? selected.Model)?.Trim() is { Length: > 0 } model ? model : null;
            profile.Tools = ToolMode.ChatOnly;
            profile.ApproveAllTools = false;

            var attachments = await AskAttachments.ReadAsync(arguments.Files, stdin, stderr, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var answer = await RunTurnAsync(profile, arguments, attachments, stdout, stderr, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (answer is not null)
            {
                if (arguments.Json)
                {
                    var json = JsonSerializer.Serialize(new { connection = ApiCommon.Name(profile), model = profile.Model, answer });
                    await WriteOutputAsync(stdout, json, newline: true, cancellationToken);
                }
                else
                {
                    await WriteOutputAsync(stdout, answer, newline: false, cancellationToken);
                }
            }
            return Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stderr can feed the same full pipe as stdout. Give the diagnostic a short deadline.
            using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            try { await WriteOutputAsync(stderr, "Cancelled.", newline: true, limit.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            return Cancelled;
        }
        catch (Exception ex) when (ex is BackendException or AttachmentRejectedException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return await FailAsync(stderr, Error, ex.Message);
        }
        catch (Exception)
        {
            return await FailAsync(stderr, Error, "The ask command failed.");
        }
    }

    private async Task<string?> RunTurnAsync(ConnectionProfile profile, AskArguments arguments, IReadOnlyList<Attachment> attachments,
        TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        await using var backend = createBackend(profile) ?? throw new BackendException(BackendErrorKind.Unsupported, "This connection type is unavailable.");
        if (!DraftPolicy.CanAccept(attachments, backend, out var reason))
            throw new AttachmentRejectedException(reason!);

        ChatMessage[] messages = [new(Ids.New(), ChatRole.User, arguments.Prompt, attachments, DateTimeOffset.UtcNow, profile.Id)];
        var answer = arguments.Json || arguments.NoStream ? new StringBuilder() : null;
        var streamed = false;
        var answered = false;
        await foreach (var delta in backend.StreamAsync(messages, ct).WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(delta.Status))
                await WriteOutputAsync(stderr, LogText.Clean(delta.Status), newline: true, ct);
            if (delta.ResetBefore)
            {
                if (streamed)
                    throw new BackendException(BackendErrorKind.Failed, "The backend restarted its answer after output began. Retry with --no-stream.");
                answer?.Clear();
                answered = false;
            }
            if (string.IsNullOrEmpty(delta.Text)) continue;
            var text = PlainText(delta.Text);
            if (text.Length == 0) continue;
            answered |= !string.IsNullOrWhiteSpace(text);
            if (answer is not null)
            {
                answer.Append(text);
            }
            else
            {
                await WriteOutputAsync(stdout, text, newline: false, ct);
                streamed = true;
            }
        }
        ct.ThrowIfCancellationRequested();
        if (!answered) throw new BackendException(BackendErrorKind.Failed, "The backend returned no answer.");
        return answer?.ToString();
    }

    // Console.Out's async methods can block on a full pipe. The process can exit even if a write remains blocked.
    private static Task WriteOutputAsync(TextWriter stdout, string text, bool newline, CancellationToken ct) =>
        Task.Run(async () =>
        {
            if (newline) await stdout.WriteLineAsync(text.AsMemory(), ct);
            else await stdout.WriteAsync(text.AsMemory(), ct);
            ct.ThrowIfCancellationRequested();
            await stdout.FlushAsync(ct);
        }, ct).WaitAsync(ct);

    private static string PlainText(string text) => text.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))
        ? string.Concat(text.Where(c => !char.IsControl(c) || c is '\n' or '\t'))
        : text;

    private static async Task<int> FailAsync(TextWriter stderr, int exitCode, string message)
    {
        await stderr.WriteLineAsync($"Error: {LogText.Clean(message)}");
        return exitCode;
    }
}
