using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Diagnostics;
using Hotline.Core.Processes;

namespace Hotline.Core.Plugins;

/// <summary>A reading a plugin offers: <paramref name="Fraction"/> 0–1 when it is a level (a ring), null for text only.</summary>
public sealed record Meter(string Label, double? Fraction, string Detail, DateTimeOffset? ResetsAt);

public sealed record MeterAnswer(IReadOnlyList<Meter> Meters, string? Problem);

/// <summary>
/// Runs a plugin for one request: starts its program in its folder (created inside Hotline's kill-on-close job, its own pipes
/// only), writes one line of JSON, reads one line back, and ends it. Everything it says is untrusted text: capped, cleaned of
/// control characters, never opened. A plugin that fails, hangs or says nonsense gives a problem, never an exception.
/// </summary>
public static class PluginHost
{
    public const int MaxMeters = 16, MaxLabel = 40, MaxDetail = 160, MaxAnswerChars = 64 * 1024;

    public static async Task<MeterAnswer> MetersAsync(PluginManifest manifest, string folder, KillOnCloseJob? job, TimeSpan timeout, CancellationToken ct)
    {
        var line = await AskAsync(manifest, folder, """{"op":"meters","version":1}""", job, timeout, ct);
        if (line.Problem is not null) return new([], line.Problem);
        return ParseMeters(line.Text!);
    }

    private static async Task<(string? Text, string? Problem)> AskAsync(PluginManifest manifest, string folder, string request, KillOnCloseJob? job,
        TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Program(manifest.Command, folder))
        {
            WorkingDirectory = folder,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in manifest.Args) psi.ArgumentList.Add(a);
        ChildProcess process;
        try { process = ChildProcess.Start(psi, job); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return (null, $"{manifest.Name} could not start: {LogText.Clean(ex.Message)}");
        }
        using (process)
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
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
                if (string.IsNullOrWhiteSpace(text))
                {
                    await process.WaitForExitAsync(cts.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                    var code = process.HasExited ? $" (exit {SafeExitCode(process)})" : "";
                    return (null, $"{manifest.Name} gave no answer{code}");
                }
                return (text, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (null, $"{manifest.Name} did not answer within {timeout.TotalSeconds:0} s");
            }
            catch (OutputTooLongException) { return (null, $"{manifest.Name} answered with too much text"); }
            catch (IOException ex) { return (null, $"{manifest.Name} failed: {LogText.Clean(ex.Message)}"); }
            finally { process.KillTree(); }
        }
    }

    /// <summary>A program named without a folder that sits in the plugin's folder runs from there; anything else as written.</summary>
    private static string Program(string command, string folder) =>
        Path.GetFileName(command) == command && File.Exists(Path.Combine(folder, command)) ? Path.Combine(folder, command) : command;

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
        JsonNode? root;
        try { root = JsonNode.Parse(line); }
        catch (JsonException) { return new([], "the plugin's answer is not JSON"); }
        if (root is not JsonObject o) return new([], "the plugin's answer is not a JSON object");
        if (o["error"] is JsonValue error && error.TryGetValue<string>(out var message)) return new([], Clean(message, MaxDetail));
        if (o["meters"] is not JsonArray list) return new([], "the plugin's answer has no meters");
        var meters = new List<Meter>();
        foreach (var item in list)
        {
            if (meters.Count == MaxMeters) break;
            if (item is not JsonObject m || m["label"] is not JsonValue l || !l.TryGetValue<string>(out var label) || label.Trim().Length == 0) continue;
            double? fraction = m["fraction"] is JsonValue f && f.TryGetValue<double>(out var d) && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : null;
            var detail = m["detail"] is JsonValue t && t.TryGetValue<string>(out var s) ? s : "";
            DateTimeOffset? resets = m["resetsAt"] is JsonValue r && r.TryGetValue<string>(out var when)
                && DateTimeOffset.TryParse(when, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
            meters.Add(new Meter(Clean(label, MaxLabel), fraction, Clean(detail, MaxDetail), resets));
        }
        return new(meters, null);
    }

    private static string Clean(string text, int max)
    {
        var clean = LogText.Clean(text).Replace("\n    ", " ").Trim();
        // LogText.Clean replaces control characters but keeps an escape sequence's printable tail: drop "[31m"-style leftovers.
        clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\?\[[0-9;]*[A-Za-z]", "");
        return clean.Length <= max ? clean : clean[..(max - 1)] + "…";
    }
}
