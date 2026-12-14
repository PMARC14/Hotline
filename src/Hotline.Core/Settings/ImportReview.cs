using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hotline.Core.Backends;
using Hotline.Core.Backends.Api;
using Hotline.Core.Files;
using Hotline.Core.Plugins;
using Hotline.Core.Tools;

namespace Hotline.Core.Settings;

/// <summary>Reviews executable settings, endpoint changes and secret references in an import.</summary>
internal static class ImportReview
{
    internal static PreparedImport Build(string root, IReadOnlyList<(string Path, string Full, byte[] Data)> plan,
        IReadOnlyList<SkippedFile> skipped, ISecretStore secrets)
    {
        var endpointReview = BuildEndpointReview(plan, secrets, new RealFileSystem());
        var settingsBytes = plan.FirstOrDefault(p => p.Path == SettingsStore.FileName).Data;
        var pluginReview = BuildPluginReview(root, settingsBytes);
        return new(secrets, plan, skipped, BuildExecutionReview(root, plan, endpointReview, pluginReview),
            rootDirectory: root, endpointReview: endpointReview, pluginReview: pluginReview);
    }

    internal static bool EndpointReviewChanged(PreparedImport plan, IFileSystem files) =>
        BuildEndpointReview(plan.Files, plan.Secrets, files).Any(p => plan.EndpointReview.GetValueOrDefault(p.Key) != p.Value);

    private static string BuildExecutionReview(string rootDirectory, IReadOnlyList<(string Path, string Full, byte[] Data)> plan,
        IReadOnlyDictionary<string, string> endpointReview, IReadOnlyDictionary<string, PluginExecution?> pluginReview)
    {
        if (plan.Count == 0) return "";
        var planned = plan.ToDictionary(p => p.Path, p => p.Data, StringComparer.OrdinalIgnoreCase);
        var hasSettings = planned.ContainsKey("settings.json");
        var hasMcp = planned.ContainsKey("mcp.json");
        var hasConnections = plan.Any(p => p.Path.StartsWith("connections/", StringComparison.OrdinalIgnoreCase));
        if (!hasSettings && !hasMcp && !hasConnections) return "";

        var blocks = new List<string>();
        var anyInherit = false;
        if (!hasSettings)
        {
            var existing = Path.Combine(rootDirectory, SettingsStore.FileName);
            try
            {
                if (File.Exists(existing) && SettingsStore.ParseSettings(File.ReadAllText(existing), new ReadProblems()).Settings is { } current)
                    AppendRules(blocks, current.Tools.Approvals);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }

        if (hasSettings && planned.TryGetValue("settings.json", out var settingsBytes))
        {
            var (settings, legacy, _) = SettingsStore.ParseSettings(PackageValidator.DecodeUtf8(settingsBytes), new ReadProblems());
            if (settings is not null) AppendRules(blocks, settings.Tools.Approvals);
            if (pluginReview.Count > 0) AppendPlugins(blocks, pluginReview);
            if (settings?.Chat?.ContinueIn is { } shared)
                AppendContinueTargets(blocks, "settings.json › chat.continueIn", shared);
            if (legacy is not null)
            {
                for (var i = 0; i < legacy.Count; i++)
                {
                    if (legacy[i] is not { } p) continue;
                    if (p.Tools == ToolMode.Inherit) anyInherit = true;
                    if (IsExecutableConnection(p)) AppendConnection(blocks, $"settings.json › chat.backends[{i}]", p);
                }
            }
        }

        foreach (var (path, _, data) in plan.Where(p => p.Path.StartsWith("connections/", StringComparison.OrdinalIgnoreCase)))
        {
            var profile = SettingsStore.ParseConnection(PackageValidator.DecodeUtf8(data), path, Path.GetFileNameWithoutExtension(path), new ReadProblems(), out _);
            if (profile is null) continue;
            if (profile.Tools == ToolMode.Inherit) anyInherit = true;
            if (IsExecutableConnection(profile)) AppendConnection(blocks, path, profile);
            if (endpointReview.TryGetValue(path, out var review)) blocks.Add(review);
        }

        if (hasSettings || hasMcp)
        {
            var connectionsDir = Path.Combine(rootDirectory, SettingsStore.ConnectionsFolder);
            if (Directory.Exists(connectionsDir))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(connectionsDir, "*.json").Order(StringComparer.OrdinalIgnoreCase))
                    {
                        var rel = $"{SettingsStore.ConnectionsFolder}/{Path.GetFileName(file)}";
                        if (planned.ContainsKey(rel)) continue;
                        var profile = SettingsStore.ParseConnection(File.ReadAllText(file), rel, Path.GetFileNameWithoutExtension(file), new ReadProblems(), out _);
                        if (profile is null) continue;
                        if (profile.Tools == ToolMode.Inherit) anyInherit = true;
                        if (hasSettings && IsExecutableConnection(profile)) AppendConnection(blocks, rel, profile);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        if (hasMcp && planned.TryGetValue("mcp.json", out var mcpBytes))
        {
            try { AppendMcp(blocks, "mcp.json", McpConfig.Parse(PackageValidator.DecodeUtf8(mcpBytes))); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException) { }
        }
        else if (anyInherit || hasSettings)
        {
            var existingMcp = Path.Combine(rootDirectory, "mcp.json");
            if (File.Exists(existingMcp))
            {
                try { AppendMcp(blocks, "mcp.json", McpConfig.Parse(File.ReadAllText(existingMcp))); }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or ArgumentException) { }
            }
        }

        return string.Join("\n\n", blocks);
    }

    private static bool IsExecutableContinueTarget(ContinueTarget? t) =>
        t is not null && (t.Kind == ContinueKind.App || !string.IsNullOrWhiteSpace(t.Command));

    private static bool IsExecutableConnection(ConnectionProfile p) =>
        ConnectionTypes.IsCli(p.Type)
        || p.Tools == ToolMode.Inherit
        || p.ApproveAllTools
        || !string.IsNullOrWhiteSpace(p.CliPath)
        || p.ExtraArgs is { Count: > 0 }
        || p.Args is { Count: > 0 }
        || !string.IsNullOrWhiteSpace(p.WorkingDirectory)
        || (p.ContinueIn is { } list && list.Any(IsExecutableContinueTarget));

    private static Dictionary<string, PluginExecution?> BuildPluginReview(string root, byte[]? settingsBytes)
    {
        var review = new Dictionary<string, PluginExecution?>(StringComparer.OrdinalIgnoreCase);
        if (settingsBytes is null) return review;
        var (settings, _, _) = SettingsStore.ParseSettings(PackageValidator.DecodeUtf8(settingsBytes), new ReadProblems());
        if (settings?.Plugins.Enabled is not { Count: > 0 } enabled) return review;
        var installed = PluginCatalog.Find(Path.Combine(root, "plugins"), enabled)
            .ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var id in enabled.Distinct(StringComparer.OrdinalIgnoreCase))
            review.Add(id, PluginHost.ReviewExecution(installed.GetValueOrDefault(id)));
        return review;
    }

    private static void AppendPlugins(List<string> blocks, IReadOnlyDictionary<string, PluginExecution?> review)
    {
        blocks.Add("settings.json › plugins.enabled\n" + string.Join("\n", review.Select(p =>
            p.Value is { } execution
                ? $"  {p.Key}: {execution.CommandLine} [{string.Join(", ", execution.Manifest.ProvidesList)}]"
                : $"  {PluginText.Clean(p.Key, 64)}: (will stay disabled)")));
    }

    internal static bool PluginReviewChanged(PreparedImport plan)
    {
        var reviewed = plan.PluginReview.Where(p => p.Value is not null).ToArray();
        if (reviewed.Length == 0) return false;
        var current = PluginCatalog.Find(Path.Combine(plan.RootDirectory, "plugins"), reviewed.Select(p => p.Key))
            .ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        return reviewed.Any(p => !p.Value!.Matches(PluginHost.ReviewExecution(current.GetValueOrDefault(p.Key))));
    }

    internal static byte[] ReviewedPluginSettings(PreparedImport plan, byte[] data)
    {
        if (plan.PluginReview.Values.All(p => p is not null)) return data;
        var enabled = plan.PluginReview.Where(p => p.Value is not null).Select(p => p.Key);
        using var document = JsonDocument.Parse(PackageValidator.DecodeUtf8(data), SettingsFileSnapshot.ReadOptions);
        var root = SettingsWriter.ObjectTree(document.RootElement);
        foreach (var (_, value) in root.Where(p => p.Key.Equals("plugins", StringComparison.OrdinalIgnoreCase)))
        {
            if (value is not JsonObject plugins) continue;
            foreach (var key in plugins.Select(p => p.Key).Where(key => key.Equals("enabled", StringComparison.OrdinalIgnoreCase)).ToArray())
                plugins[key] = new JsonArray(enabled.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        }
        return JsonSerializer.SerializeToUtf8Bytes(root, SettingsStore.Options);
    }

    private static void AppendContinueTargets(List<string> blocks, string prefix, IReadOnlyList<ContinueTarget> targets)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            if (!IsExecutableContinueTarget(t)) continue;
            blocks.Add($"{prefix}[{i}] ({t.Name})\n  command: {t.Command ?? ""}");
        }
    }

    private static Dictionary<string, string> BuildEndpointReview(IReadOnlyList<(string Path, string Full, byte[] Data)> plan,
        ISecretStore secrets, IFileSystem files)
    {
        var review = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, full, data) in plan)
        {
            if (!path.StartsWith("connections/", StringComparison.Ordinal)) continue;
            var id = Path.GetFileNameWithoutExtension(path);
            var incoming = SettingsStore.ParseConnection(PackageValidator.DecodeUtf8(data), path, id, new ReadProblems(), out _);
            if (incoming is null || ConnectionTypes.IsCli(incoming.Type)) continue;
            if (EndpointChangeReview(path, full, incoming, secrets, files) is { } change) review.Add(path, change);
        }
        return review;
    }

    private static string? EndpointChangeReview(string path, string existing, ConnectionProfile incoming, ISecretStore secrets, IFileSystem files)
    {
        ConnectionProfile? current = null;
        try
        {
            if (files.FileExists(existing))
                current = SettingsStore.ParseConnection(PackageValidator.DecodeUtf8(files.ReadAllBytes(existing)), path, incoming.Id, new ReadProblems(), out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        // An endpoint of the wrong type reads as "none" (the public default) but its key was saved for an unknown address.
        if (current is { EndpointHasWrongType: false })
        {
            static string Where(ConnectionProfile p) => $"{p.Type} {(p.Endpoint ?? "").Trim().TrimEnd('/')}".Trim();
            // Scheme and host ignore case (Uri lowercases them); path and query are compared exactly: /Team and /team may differ.
            static string Key(ConnectionProfile p) => (p.Endpoint ?? "").Trim().TrimEnd('/') is var e
                && Uri.TryCreate(e, UriKind.Absolute, out var uri) ? $"{p.Type} {uri.AbsoluteUri.TrimEnd('/')}" : Where(p);
            return string.Equals(Key(current), Key(incoming), StringComparison.Ordinal) ? null
                : $"{path} ({incoming.Id})\n  endpoint: {Where(current)} -> {Where(incoming)}\n  the API key saved for this connection is sent to the new address";
        }

        // The file may be gone while its key remains. A failed Locker read cannot rule out a saved key.
        try
        {
            if (secrets.TryGet(SecretKeys.ApiKey(incoming.Id), out var key) && string.IsNullOrEmpty(key)) return null;
        }
        catch (Exception) { }
        return $"{path} ({incoming.Id})\n  previous endpoint unknown\n  endpoint: {ApiCommon.Endpoint(incoming)}\n  approving this import lets Hotline send any saved API key for this connection to that address";
    }

    private static void AppendConnection(List<string> blocks, string location, ConnectionProfile p)
    {
        var sb = new StringBuilder();
        var idSuffix = string.IsNullOrWhiteSpace(p.Id) ? "" : $" ({p.Id})";
        sb.Append($"{location}{idSuffix}");
        sb.Append($"\n  type: {JsonNamingPolicy.CamelCase.ConvertName(p.Type.ToString())}");
        sb.Append($"\n  tools: {JsonNamingPolicy.CamelCase.ConvertName(p.Tools.ToString())}");
        sb.Append($"\n  approveAllTools: {(p.ApproveAllTools ? "true" : "false")}");
        if (!string.IsNullOrWhiteSpace(p.CliPath)) sb.Append($"\n  cliPath: {p.CliPath}");
        if (p.Type == BackendType.Antigravity && !string.IsNullOrWhiteSpace(p.Agent)) sb.Append($"\n  agent: {p.Agent}");
        if (!string.IsNullOrWhiteSpace(p.WorkingDirectory)) sb.Append($"\n  workingDirectory: {p.WorkingDirectory}");
        if (p.ExtraArgs is { Count: > 0 }) sb.Append($"\n  extraArgs: {CliArguments.Join(p.ExtraArgs)}");
        if (p.Args is { Count: > 0 }) sb.Append($"\n  args: {string.Join(" ", p.Args)}");
        blocks.Add(sb.ToString());
        if (p.ContinueIn is { } list)
            AppendContinueTargets(blocks, $"{location} › continueIn", list);
    }

    private static void AppendMcp(List<string> blocks, string location, McpConfig mcp)
    {
        foreach (var s in mcp.Servers)
        {
            var sb = new StringBuilder();
            sb.Append($"{location} › mcpServers.{s.Name}");
            sb.Append($"\n  enabled: {(!s.Disabled ? "true" : "false")}");
            sb.Append($"\n  command: {s.Command}");
            if (s.Args.Count > 0) sb.Append($"\n  args: {string.Join(" ", s.Args)}");
            if (!string.IsNullOrWhiteSpace(s.WorkingDirectory)) sb.Append($"\n  cwd: {s.WorkingDirectory}");
            if (s.Env.Count > 0)
                sb.Append($"\n  env: {string.Join(", ", s.Env.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"{kv.Key}=***"))}");
            // Lets the server's read-only tools run without asking: as much an approval as an "allow" rule.
            if (s.TrustReadOnlyHints) sb.Append("\n  trustReadOnlyHints: true (its read-only tools run without asking)");
            blocks.Add(sb.ToString());
        }
    }

    private static void AppendRules(List<string> blocks, IReadOnlyDictionary<string, string> rules)
    {
        if (rules.Count == 0) return;
        blocks.Add("settings.json › tools.approvals\n" + string.Join("\n", rules
            .OrderBy(p => string.Equals(p.Value, "allow", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"  {p.Key}: {p.Value}")));
    }

    /// <summary>
    /// The connections just imported that have no API key stored on this PC (keys are never in a package), by id. Connections
    /// that run a CLI, or whose key is optional (a local server), don't count.
    /// </summary>
    internal static IReadOnlyList<string> ConnectionsNeedingKey(string dataDirectory, ImportResult result, ISecretStore secrets)
    {
        var ids = new List<string>();
        foreach (var path in result.Written.Where(p => p.StartsWith("connections/", StringComparison.Ordinal)))
        {
            try
            {
                var file = Path.Combine(dataDirectory, path.Replace('/', Path.DirectorySeparatorChar));
                var profile = SettingsStore.ParseConnection(File.ReadAllText(file), path, Path.GetFileNameWithoutExtension(path), new ReadProblems(), out _);
                if (profile is null) continue;
                var id = profile.Id;
                if (ConnectionTypes.IsCli(profile.Type) || ConnectionTypes.Of(profile.Type).ApiKeyOptional) continue;
                if (string.IsNullOrEmpty(secrets.Get(SecretKeys.ApiKey(id)))) ids.Add(id);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return [.. ids.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Checks only the selected package's secret references. Never resolves them into the review or files.</summary>
    internal static IReadOnlyList<string> ServersNeedingSecrets(PreparedImport plan, ISecretStore secrets)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, _, data) in plan.Files.Where(f => f.Path == "mcp.json"))
        {
            var config = McpConfig.Parse(PackageValidator.DecodeUtf8(data));
            foreach (var server in config.Servers)
                foreach (var value in server.Env.Values)
                    if (McpSecrets.TryParseToken(value, out var name, out _))
                    {
                        try { if (string.IsNullOrEmpty(secrets.Get(McpSecrets.LockerKey(name)))) missing.Add(server.Name); }
                        catch (Exception) { missing.Add(server.Name); }
                    }
        }
        return missing.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
