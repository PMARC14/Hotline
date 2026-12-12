using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hotline.Core.Chat;
using Hotline.Core.Platform;
using Hotline.Core.Processes;

namespace Hotline.Core.Plugins;

/// <summary>A reading a plugin offers: <paramref name="Fraction"/> 0–1 when it is a level (a ring), null for text only.</summary>
public sealed record Meter(string Label, double? Fraction, string Detail, DateTimeOffset? ResetsAt);

public sealed record MeterAnswer(IReadOnlyList<Meter> Meters, string? Problem);

public abstract record TextAnswer
{
    private TextAnswer() { }

    public sealed record Success(string Title, string Text) : TextAnswer
    {
        public Attachment ToAttachment() => new(Ids.New(), Title, AttachmentKind.Text, "text/plain", Encoding.UTF8.GetBytes(Text));
    }
    public sealed record Failure(PluginError Error) : TextAnswer;
}

public sealed record PluginError(PluginErrorKind Kind, string Message);

public enum PluginErrorKind
{
    UnsupportedCapability,
    LaunchFailed,
    TimedOut,
    NoAnswer,
    AnswerTooLong,
    ProcessFailed,
    MalformedAnswer,
    ReportedError,
}

/// <summary>
/// Runs a plugin for one request: resolves its program (its folder, then PATH; never a share), starts it in its folder inside
/// a kill-on-close job of its own (its own pipes only), writes one line of JSON, reads one line back, then closes the job, which
/// ends the plugin and anything it started. Everything it says is untrusted text: capped, cleaned, never opened. Failing,
/// hanging or nonsense gives a problem; only the caller's own cancellation throws.
/// </summary>
public static partial class PluginHost
{
    public const int MaxMeters = 16, MaxLabel = 40, MaxDetail = 160, MaxAnswerChars = 64 * 1024;
    public const int MaxTitle = 60, MaxTextBytes = 48 * 1024;
    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1), MaxTimeout = TimeSpan.FromMinutes(5);

    public static async Task<MeterAnswer> MetersAsync(PluginManifest manifest, string folder, TimeSpan timeout, CancellationToken ct)
    {
        var (line, error) = await AskAsync(manifest, folder, """{"op":"meters","version":1}""", timeout, ct);
        return error is not null ? new([], error.Message) : ParseMeters(line!);
    }

    public static async Task<TextAnswer> TextAsync(PluginManifest manifest, string folder, TimeSpan timeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!manifest.Provides(PluginManifest.TextCapability))
            return new TextAnswer.Failure(new(PluginErrorKind.UnsupportedCapability, $"{manifest.Name} does not provide text"));

        var (line, error) = await AskAsync(manifest, folder, """{"op":"text","version":1}""", timeout, ct);
        return error is not null ? new TextAnswer.Failure(error) : ParseText(line!);
    }

    private static async Task<(string? Text, PluginError? Error)> AskAsync(PluginManifest manifest, string folder, string request, TimeSpan timeout,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        timeout = timeout < MinTimeout ? MinTimeout : timeout > MaxTimeout ? MaxTimeout : timeout;
        PluginError TimeoutError() => new(PluginErrorKind.TimedOut, $"{manifest.Name} did not answer within {timeout.TotalSeconds:0} s");
        var program = CommandResolver.Find(manifest.Command, folder, Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATHEXT"), File.Exists);
        if (program is null) return (null, new(PluginErrorKind.LaunchFailed, $"{manifest.Name}: {PluginText.Clean(manifest.Command, 80)} was not found"));
        // A batch file runs through cmd.exe, which would read & | < > ^ % ! " in its arguments as commands.
        if (Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat" && manifest.Args.Any(CmdUnsafe().IsMatch))
            return (null, new(PluginErrorKind.LaunchFailed, $"{manifest.Name}: a batch file's arguments can't contain & | < > ^ % ! or quotes"));
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in manifest.Args) psi.ArgumentList.Add(a);

        using var job = new KillOnCloseJob(_ => { }); // this request's: closing it ends the plugin and every helper it started
        if (OperatingSystem.IsWindows() && job.Handle == 0)
            return (null, new(PluginErrorKind.LaunchFailed, $"{manifest.Name} could not get a process job"));
        ChildProcess process;
        try { process = ChildProcess.Start(psi, job); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            return (null, new(PluginErrorKind.LaunchFailed, $"{manifest.Name} could not start: {PluginText.Clean(ex.Message, 200)}"));
        }
        using (process)
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        // A helper can keep the pipe open after the plugin exits. End the whole job to unblock a pending read.
        using (cts.Token.Register(() =>
        {
            if (process.CreatedInJob) job.Dispose();
            else process.KillTree();
        }))
        {
            cts.CancelAfter(timeout);
            _ = DrainAsync(process.StandardError); // a full stderr pipe must not stall the plugin
            try
            {
                try
                {
                    await process.StandardInput.WriteLineAsync(request.AsMemory(), cts.Token);
                    process.StandardInput.Close();
                }
                catch (IOException) { } // it answered without reading the request and already closed its input: read what it said
                var text = await new BoundedLineReader(process.StandardOutput, MaxAnswerChars).ReadLineAsync(cts.Token);
                ct.ThrowIfCancellationRequested();
                if (cts.IsCancellationRequested) return (null, TimeoutError());
                if (!string.IsNullOrWhiteSpace(text)) return (text, null);
                try { await process.WaitForExitAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(1), cts.Token); }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
                if (cts.IsCancellationRequested) return (null, TimeoutError());
                var code = process.HasExited ? $" (exit {SafeExitCode(process)})" : "";
                return (null, new(PluginErrorKind.NoAnswer, $"{manifest.Name} gave no answer{code}"));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (null, TimeoutError());
            }
            catch (OutputTooLongException) { return (null, new(PluginErrorKind.AnswerTooLong, $"{manifest.Name} answered with too much text")); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                if (cts.IsCancellationRequested) return (null, TimeoutError());
                return (null, new(PluginErrorKind.ProcessFailed, $"{manifest.Name} failed: {PluginText.Clean(ex.Message, 200)}"));
            }
            finally { process.KillTree(); }
        }
    }

    private static string SafeExitCode(ChildProcess p)
    {
        try { return p.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture); }
        catch (InvalidOperationException) { return "?"; }
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        var buffer = new char[4096];
        try { while (await reader.ReadAsync(buffer) > 0) { } }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>{"meters":[{"label","fraction","detail","resetsAt"}]} or {"error":"…"}; anything else is a problem.</summary>
    internal static MeterAnswer ParseMeters(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line); // repeated keys are allowed: the last one wins in TryGetProperty's scan
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object) return new([], "the plugin's answer is not a JSON object");
            if (String(o, "error") is { } error) return new([], ReportedErrorMessage(error));
            if (!o.TryGetProperty("meters", out var list) || list.ValueKind != JsonValueKind.Array) return new([], "the plugin's answer has no meters");
            var meters = new List<Meter>();
            foreach (var m in list.EnumerateArray())
            {
                if (meters.Count == MaxMeters) break;
                if (m.ValueKind != JsonValueKind.Object) continue;
                var label = PluginText.Clean(String(m, "label"), MaxLabel);
                if (label.Length == 0) continue; // cleaned first: a label of escape codes alone is no label
                double? fraction = m.TryGetProperty("fraction", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetDouble(out var d) && double.IsFinite(d)
                    ? Math.Clamp(d, 0, 1) : null;
                DateTimeOffset? resets = DateTimeOffset.TryParse(String(m, "resetsAt"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
                meters.Add(new Meter(label, fraction, PluginText.Clean(String(m, "detail"), MaxDetail), resets));
            }
            return meters.Count == 0 && list.GetArrayLength() > 0 ? new([], "the plugin's answer has no meters") : new(meters, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return new([], "the plugin's answer is not JSON"); }
    }

    private static TextAnswer ParseText(string line)
    {
        static TextAnswer.Failure Malformed(string message) => new(new(PluginErrorKind.MalformedAnswer, message));

        try
        {
            using var doc = JsonDocument.Parse(line);
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object) return Malformed("the plugin's answer is not a JSON object");
            if (String(o, "error") is { } error)
                return new TextAnswer.Failure(new(PluginErrorKind.ReportedError, ReportedErrorMessage(error)));
            var title = PluginText.Clean(String(o, "title"), MaxTitle);
            if (title.Length == 0) return Malformed("the plugin's answer has no title");
            if (String(o, "text") is not { } text) return Malformed("the plugin's answer has no text string");
            return new TextAnswer.Success(title, PluginText.CleanMultiline(text, MaxTextBytes));
        }
        // GetString also rejects invalid Unicode escapes in a parsed JSON string.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Malformed("the plugin's answer contains invalid JSON");
        }
    }

    private static string ReportedErrorMessage(string error) =>
        PluginText.Clean(error, MaxDetail) is { Length: > 0 } cleaned ? cleaned : "the plugin reported an error";

    private static string? String(JsonElement o, string key) =>
        o.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    [GeneratedRegex("[\"%^&|<>!\r\n]", RegexOptions.CultureInvariant)]
    private static partial Regex CmdUnsafe();
}
