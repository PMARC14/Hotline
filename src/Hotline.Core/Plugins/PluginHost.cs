using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hotline.Core.Platform;
using Hotline.Core.Processes;

namespace Hotline.Core.Plugins;

/// <summary>A reading a plugin offers: <paramref name="Fraction"/> 0–1 when it is a level (a ring), null for text only.</summary>
public sealed record Meter(string Label, double? Fraction, string Detail, DateTimeOffset? ResetsAt);

public sealed record MeterAnswer(IReadOnlyList<Meter> Meters, string? Problem);

/// <summary>
/// Runs a plugin for one request: resolves its program (its folder, then PATH; never a share), starts it in its folder inside
/// a kill-on-close job of its own (its own pipes only), writes one line of JSON, reads one line back, then closes the job, which
/// ends the plugin and anything it started. Everything it says is untrusted text: capped, cleaned, never opened. Failing,
/// hanging or nonsense gives a problem; only the caller's own cancellation throws.
/// </summary>
public static partial class PluginHost
{
    public const int MaxMeters = 16, MaxLabel = 40, MaxDetail = 160, MaxAnswerChars = 64 * 1024;
    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1), MaxTimeout = TimeSpan.FromMinutes(5);

    public static async Task<MeterAnswer> MetersAsync(PluginManifest manifest, string folder, TimeSpan timeout, CancellationToken ct)
    {
        var (line, problem) = await AskAsync(manifest, folder, """{"op":"meters","version":1}""", timeout, ct);
        return problem is not null ? new([], problem) : ParseMeters(line!);
    }

    private static async Task<(string? Text, string? Problem)> AskAsync(PluginManifest manifest, string folder, string request, TimeSpan timeout,
        CancellationToken ct)
    {
        timeout = timeout < MinTimeout ? MinTimeout : timeout > MaxTimeout ? MaxTimeout : timeout;
        var program = CommandResolver.Find(manifest.Command, folder, Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATHEXT"), File.Exists);
        if (program is null) return (null, $"{manifest.Name}: {PluginText.Clean(manifest.Command, 80)} was not found");
        // A batch file runs through cmd.exe, which would read & | < > ^ % ! " in its arguments as commands.
        if (Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat" && manifest.Args.Any(CmdUnsafe().IsMatch))
            return (null, $"{manifest.Name}: a batch file's arguments can't contain & | < > ^ % ! or quotes");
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
        ChildProcess process;
        try { process = ChildProcess.Start(psi, job); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            return (null, $"{manifest.Name} could not start: {PluginText.Clean(ex.Message, 200)}");
        }
        using (process)
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        // The pipes can't be cancelled mid-read: on the timeout (or the caller's cancel) the plugin is ended, which ends the read.
        using (cts.Token.Register(process.KillTree))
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
                if (cts.IsCancellationRequested) return (null, $"{manifest.Name} did not answer within {timeout.TotalSeconds:0} s");
                if (!string.IsNullOrWhiteSpace(text)) return (text, null);
                try { await process.WaitForExitAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(1), cts.Token); }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
                var code = process.HasExited ? $" (exit {SafeExitCode(process)})" : "";
                return (null, $"{manifest.Name} gave no answer{code}");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (null, $"{manifest.Name} did not answer within {timeout.TotalSeconds:0} s");
            }
            catch (OutputTooLongException) { return (null, $"{manifest.Name} answered with too much text"); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                return (null, $"{manifest.Name} failed: {PluginText.Clean(ex.Message, 200)}");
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
            if (o.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                return new([], PluginText.Clean(error.GetString(), MaxDetail) is { Length: > 0 } e ? e : "the plugin reported an error");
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
            return new(meters, null);
        }
        catch (JsonException) { return new([], "the plugin's answer is not JSON"); }
    }

    private static string? String(JsonElement o, string key) =>
        o.TryGetProperty(key, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    [GeneratedRegex("[\"%^&|<>!\r\n]", RegexOptions.CultureInvariant)]
    private static partial Regex CmdUnsafe();
}
