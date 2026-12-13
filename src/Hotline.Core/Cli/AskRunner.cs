using System.Text;
using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;

namespace Hotline.Core.Cli;

/// <param name="pdfPages">Renders a PDF's pages for a connection that can't read PDFs but takes images (no OCR in ask: a text-only
/// connection refuses PDFs). Null refuses PDFs for every connection that can't read them.</param>
public sealed class AskRunner(Func<ConnectionProfile, IChatBackend?> createBackend, IPdfPageRenderer? pdfPages = null)
{
    public const int Success = 0, Error = 1, UsageError = 2, Cancelled = 3, NoConnection = 4;

    /// <summary>
    /// Runs one turn. Pass a reader only for redirected stdin. The caller owns all three streams. If the token is
    /// cancelled while a write is blocked (a full pipe), the run returns <see cref="Cancelled"/> without waiting for it, so
    /// that write may still be using the caller's writer: the host should exit right after.
    /// </summary>
    public async Task<int> RunAsync(AskArguments arguments, ChatSettings settings, TextReader? stdin,
        TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken = default)
    {
        var output = new AskOutput(stdout, stderr);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConnectionProfile? selected;
            if (arguments.Connection is { } name && settings.Connections.Count > 0)
            {
                var matches = settings.Connections.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches.Length == 0) return await FailAsync(output, cancellationToken, UsageError, $"Unknown connection '{name}'.");
                if (matches.Length > 1) return await FailAsync(output, cancellationToken, UsageError, $"More than one connection is named '{name}'.");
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
                return await FailAsync(output, cancellationToken, NoConnection, "No connection configured for ask. Set a default in Hotline or pass --connection.");
            if (ConnectionTypes.IsCli(selected.Type))
                return await FailAsync(output, cancellationToken, Error, "Ask requires an API or local connection.");
            if (!BackendFactory.IsAvailable(selected.Type))
                return await FailAsync(output, cancellationToken, Error, "This connection type is unavailable.");
            if (selected.EndpointHasWrongType)
                return await FailAsync(output, cancellationToken, Error, $"The endpoint for '{ApiCommon.Name(selected)}' must be a string or null.");
            if (!Uri.TryCreate(ApiCommon.Endpoint(selected), UriKind.Absolute, out var endpoint)
                || !(endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)))
                return await FailAsync(output, cancellationToken, Error, "The connection endpoint must use HTTPS or loopback HTTP.");

            var profile = JsonSerializer.Deserialize<ConnectionProfile>(
                JsonSerializer.SerializeToElement(selected, SettingsStore.ConnectionOptions), SettingsStore.ConnectionOptions)!;
            profile.Id = selected.Id; // The connection ID comes from the filename and is not part of the JSON.
            profile.Model = (arguments.Model ?? selected.Model)?.Trim() is { Length: > 0 } model ? model : null;
            profile.Tools = ToolMode.ChatOnly;
            profile.ApproveAllTools = false;

            var attachments = await AskAttachments.ReadAsync(arguments.Files, stdin, output, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var answer = await RunTurnAsync(profile, arguments, settings, attachments, output, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (answer is not null)
            {
                if (arguments.Json)
                {
                    var json = JsonSerializer.Serialize(new { connection = ApiCommon.Name(profile), model = profile.Model, answer });
                    await output.WriteOutAsync(json, newline: true, cancellationToken);
                }
                else
                {
                    await output.WriteOutAsync(answer, newline: false, cancellationToken);
                }
            }
            return Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stderr can feed the same full pipe as stdout. Give the diagnostic a short deadline.
            using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            try { await output.WriteErrorAsync("Cancelled.", newline: true, limit.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
            return Cancelled;
        }
        catch (Exception ex) when (ex is BackendException or AttachmentRejectedException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return await FailAsync(output, cancellationToken, Error, ex.Message);
        }
        catch (Exception)
        {
            return await FailAsync(output, cancellationToken, Error, "The ask command failed.");
        }
    }

    private async Task<string?> RunTurnAsync(ConnectionProfile profile, AskArguments arguments, ChatSettings settings,
        IReadOnlyList<Attachment> attachments, AskOutput output, CancellationToken ct)
    {
        await using var backend = createBackend(profile) ?? throw new BackendException(BackendErrorKind.Unsupported, "This connection type is unavailable.");
        if (pdfPages is not null)
        {
            var pages = await PdfPagePlan.PrepareAsync(attachments, backend.Capabilities, OcrMode.Off, pdfPages, () => null,
                settings.MaxImagePixels, new AttachmentLimits(), ct);
            foreach (var notice in pages.Notices.Where(n => !n.Warning || pages.Attachments is not null))
                await output.WriteErrorAsync(notice.Text, newline: true, ct);
            attachments = pages.Attachments ?? throw new AttachmentRejectedException(pages.Notices.LastOrDefault().Text ?? "The PDF couldn't be read.");
        }
        if (!DraftPolicy.CanAccept(attachments, backend, out var reason))
            throw new AttachmentRejectedException(reason!);
        attachments = attachments.SelectMany(a => PdfPagePlan.AsSent(a, backend.Capabilities)).ToArray();

        ChatMessage[] messages = [new(Ids.New(), ChatRole.User, arguments.Prompt, attachments, DateTimeOffset.UtcNow, profile.Id)];
        var answer = arguments.Json || arguments.NoStream ? new StringBuilder() : null;
        var streamed = false;
        var answered = false;
        var cutOff = false;
        await foreach (var delta in backend.StreamAsync(messages, ct).WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(delta.Status))
                await output.WriteErrorAsync(LogText.Clean(delta.Status), newline: true, ct);
            if (delta.ResetBefore)
            {
                if (streamed)
                    throw new BackendException(BackendErrorKind.Failed, "The backend restarted its answer after output began. Retry with --no-stream.");
                answer?.Clear();
                answered = false;
                cutOff = false;
            }
            cutOff |= delta.CutOff;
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
                await output.WriteOutAsync(text, newline: false, ct);
                streamed = true;
            }
        }
        ct.ThrowIfCancellationRequested();
        if (!answered) throw new BackendException(BackendErrorKind.Failed, "The backend returned no answer.");
        // Streamed text may already be out, but a cut-off answer is not a success; buffered modes publish nothing.
        if (cutOff) throw new BackendException(BackendErrorKind.Failed, "The answer was cut off before the server confirmed it was finished.");
        return answer?.ToString();
    }

    private static string PlainText(string text) => text.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))
        ? string.Concat(text.Where(c => !char.IsControl(c) || c is '\n' or '\t'))
        : text;

    private static async Task<int> FailAsync(AskOutput output, CancellationToken ct, int exitCode, string message)
    {
        try { await output.WriteErrorAsync($"Error: {LogText.Clean(message)}", newline: true, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Cancelled; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } // the error stream is gone; the exit code still says it
        return exitCode;
    }
}
