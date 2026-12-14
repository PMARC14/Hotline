using System.Text;
using System.Text.Json;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Agy;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Usage;

/// <summary>A failed usage check, with a short reason for the person (never the CLI's own output).</summary>
public sealed class UsageProbeException(string reason) : Exception(reason);

/// <summary>Asks a CLI for its plan's limits without a model turn (Claude Code and agy <c>/usage</c>, Codex app-server).</summary>
public interface IUsageProbe
{
    /// <exception cref="UsageProbeException">Missing CLI, signed out, no answer in time, or an unreadable answer.</exception>
    Task<UsageReading> ReadAsync(CancellationToken ct);
}

public static class UsageProbes
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    public const int MaxOutputChars = 64 * 1024;

    /// <summary>The check for a CLI connection, found the way its chats find the CLI; null for API and local connections.</summary>
    public static IUsageProbe? Create(ConnectionProfile p, BackendDeps deps, Func<DateTimeOffset>? now = null, TimeSpan? timeout = null)
    {
        var clock = now ?? (() => DateTimeOffset.UtcNow);
        var limit = timeout ?? DefaultTimeout;
        return p.Type switch
        {
            BackendType.ClaudeCode => new OneShotProbe("Claude Code",
                () => Backends.ClaudeCode.ClaudeLocator.Find(p.CliPath, deps.FileExists, deps.HomeDirectory, deps.PathEnv),
                ["-p", "/usage", "--no-session-persistence", "--output-format", "json"], null, deps.Processes, ParseClaude, clock, limit),
            BackendType.Antigravity => new OneShotProbe("agy",
                () => AgyLocator.Find(p.CliPath, deps.FileExists, deps.LocalAppData, deps.PathEnv),
                ["-p", "/usage", "--output-format", "json"], AgyEnvironment(p), deps.Processes, ParseAgy, clock, limit),
            BackendType.Codex => new CodexProbe(
                () => Backends.Codex.CodexLocator.Find(p.CliPath, deps.FileExists, deps.PathEnv,
                    System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64"),
                deps.Processes, clock, limit),
            _ => null,
        };
    }

    /// <summary>agy's own environment, and never its updater: a background check must not open a console window.</summary>
    private static Dictionary<string, string> AgyEnvironment(ConnectionProfile p)
    {
        var env = new Dictionary<string, string>(AgyProtocol.Environment(p) ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
        {
            ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true",
        };
        return env;
    }

    private static UsageReading ParseClaude(string name, string output, DateTimeOffset now)
    {
        string result;
        var failed = false;
        try
        {
            using var doc = JsonDocument.Parse(output);
            var root = doc.RootElement;
            result = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString()! : "";
            failed = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { throw Unreadable(name); }
        if (!failed && UsageText.Claude(result, now) is { } reading) return reading;
        throw SignedOut(result) ? new UsageProbeException(L.F(Strings.Usage_NotSignedIn, name)) : Unreadable(name);
    }

    private static UsageReading ParseAgy(string name, string output, DateTimeOffset now) =>
        UsageText.Agy(output, now) ?? throw (SignedOut(output) ? new UsageProbeException(L.F(Strings.Usage_NotSignedIn, name)) : Unreadable(name));

    internal static bool SignedOut(string text) =>
        text.Contains("/login", StringComparison.OrdinalIgnoreCase) || text.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
        || text.Contains("sign in", StringComparison.OrdinalIgnoreCase) || text.Contains("invalid api key", StringComparison.OrdinalIgnoreCase)
        || text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase);

    internal static UsageProbeException Unreadable(string name) => new(L.F(Strings.Usage_Unreadable, name));
    internal static UsageProbeException TimedOut(string name) => new(L.F(Strings.Usage_TimedOut, name));
    internal static UsageProbeException NotInstalled(string name) => new(L.F(Strings.Usage_NotInstalled, name));

    /// <summary>Runs <paramref name="work"/> with the timeout; the caller's own cancellation passes through.</summary>
    internal static async Task<T> WithTimeoutAsync<T>(string name, TimeSpan timeout, CancellationToken ct, Func<CancellationToken, Task<T>> work)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { return await work(cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw TimedOut(name); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { throw Unreadable(name); }
    }
}

/// <summary>A command that prints its whole answer and exits (stdin closed at once).</summary>
internal sealed class OneShotProbe(string name, Func<string?> locateExe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? environment,
    ILineProcessFactory processes, Func<string, string, DateTimeOffset, UsageReading> parse, Func<DateTimeOffset> now, TimeSpan timeout) : IUsageProbe
{
    public async Task<UsageReading> ReadAsync(CancellationToken ct)
    {
        var exe = locateExe() ?? throw UsageProbes.NotInstalled(name);
        var output = await UsageProbes.WithTimeoutAsync(name, timeout, ct, async token =>
        {
            await using var process = processes.Start(exe, args, Path.GetTempPath(), environment, background: true);
            process.CompleteInput();
            var sb = new StringBuilder();
            while (await process.ReadLineAsync(token) is { } line)
            {
                if (sb.Length + line.Length > UsageProbes.MaxOutputChars) throw UsageProbes.Unreadable(name);
                sb.Append(line).Append('\n');
            }
            return sb.ToString();
        });
        return parse(name, output, now());
    }
}

/// <summary>Codex: a short-lived <c>codex app-server</c>, <c>initialize</c>, then <c>account/rateLimits/read</c>.</summary>
internal sealed class CodexProbe(Func<string?> locateExe, ILineProcessFactory processes, Func<DateTimeOffset> now, TimeSpan timeout) : IUsageProbe
{
    private const string Name = "Codex";

    public async Task<UsageReading> ReadAsync(CancellationToken ct)
    {
        var exe = locateExe() ?? throw UsageProbes.NotInstalled(Name);
        return await UsageProbes.WithTimeoutAsync(Name, timeout, ct, async token =>
        {
            await using var process = processes.Start(exe, ["app-server"], Path.GetTempPath(), background: true);
            var version = typeof(UsageProbes).Assembly.GetName().Version?.ToString(3) ?? "0";
            await process.WriteLineAsync(JsonSerializer.Serialize(new { method = "initialize", id = 0, @params = new { clientInfo = new { name = "hotline", title = "Hotline", version } } }), token);
            await ReplyAsync(process, 0, token);
            await process.WriteLineAsync("""{"method":"initialized","params":{}}""", token);
            await process.WriteLineAsync("""{"method":"account/rateLimits/read","id":2}""", token);
            var result = await ReplyAsync(process, 2, token);
            return UsageText.CodexLive(result, now()) ?? throw UsageProbes.Unreadable(Name);
        });
    }

    /// <summary>The result of the reply with this id; notifications and other lines are skipped (64 KB in all at most).</summary>
    private static async Task<JsonElement> ReplyAsync(ILineProcess process, int id, CancellationToken ct)
    {
        var read = 0;
        while (await process.ReadLineAsync(ct) is { } line)
        {
            read += line.Length;
            if (read > UsageProbes.MaxOutputChars) break;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var rid) || !rid.TryGetInt32(out var n) || n != id) continue;
                if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                    throw UsageProbes.SignedOut(error.ToString()) ? new UsageProbeException(L.F(Strings.Usage_NotSignedIn, Name)) : UsageProbes.Unreadable(Name);
                if (root.TryGetProperty("result", out var result)) return result.Clone();
            }
            catch (JsonException) { }
        }
        throw UsageProbes.Unreadable(Name);
    }
}
