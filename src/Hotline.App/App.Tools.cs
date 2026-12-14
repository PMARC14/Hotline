using Hotline.App.Chat;
using Hotline.Core.Chat;
using Hotline.Core.Processes;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Hotline.Core.Tools;

namespace Hotline.App;

public partial class App
{
    /// <summary>
    /// MCP tools for API connections: servers from ~/.hotline/mcp.json plus the Windows on-device agent registry's
    /// connectors when odr.exe exists (discovered once in the background). Approvals go to the panel.
    /// </summary>
    private McpToolHost ToolHost(string dataDir, KillOnCloseJob job, StateStore state)
    {
        var mcpPath = Path.Combine(dataDir, "mcp.json");
        _odrPath = Hotline.Core.Tools.OdrDiscovery.FindOdr(File.Exists, Environment.GetEnvironmentVariable("WINDIR"), Environment.GetEnvironmentVariable("LOCALAPPDATA"));
        _log?.Info(_odrPath is null ? "Windows agent registry: not available on this Windows" : $"Windows agent registry: {_odrPath}");
        if (_odrPath is { } odr)
            _ = Task.Run(async () =>
            {
                foreach (var args in new[] { new[] { "mcp", "list" }, new[] { "list" } })
                {
                    try
                    {
                        var json = await CliRunner.RunAsync(odr, args, TimeSpan.FromSeconds(20), CancellationToken.None, job);
                        var servers = Hotline.Core.Tools.OdrDiscovery.Parse(json);
                        if (servers.Count == 0) continue;
                        _odrServers = servers;
                        _log?.Info($"Windows agent registry: {servers.Count} connector(s)");
                        return;
                    }
                    catch (Exception ex) { _log?.Error($"odr {string.Join(' ', args)} failed", ex); }
                }
            });
        _toolHost = new Hotline.Core.Tools.McpToolHost(
            () => Hotline.Core.Tools.McpConfig.Load(mcpPath), () => _odrServers,
            ToolRules, // settings.json tools.approvals, read anew for every check
            state, _secrets!,
            Hotline.Core.Tools.StdioMcpSession.Connector(null, line => _log?.Info($"mcp {line}"), verbose: () => _log?.Verbose == true, job: job),
            (request, ct) => _presenter?.AskToolApprovalAsync(request, ct) ?? Task.FromResult(Hotline.Core.Tools.ToolDecision.Deny),
            _log!);
        return _toolHost;
    }

    private HotlineToolHost CreateChatToolHost(string dataDir, KillOnCloseJob job, StateStore state, MemoryStore memory, HotlineSettings settings)
    {
        // Hotline's own tools (remember) + the MCP tools; saving a memory asks in the panel unless chat.memoryTool says otherwise.
        return new HotlineToolHost(ToolHost(dataDir, job, state), memory,
            () => settings.Chat.Memory ? settings.Chat.MemoryTool : MemoryToolMode.Off, // memory off: nothing to save into
            (request, ct) => _presenter?.AskToolApprovalAsync(request, ct) ?? Task.FromResult(Hotline.Core.Tools.ToolDecision.Deny),
            () => _popup!.DispatcherQueue.TryEnqueue(() => _settingsService!.Update(s => s.Chat.MemoryTool = MemoryToolMode.Allow, UpdateSource.Automatic)), // Update may Reload: UI thread
            fact => _popup!.DispatcherQueue.TryEnqueue(() =>
                _presenter?.Notice(L.F(Strings.Memory_Saved, fact), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success)));
    }

    private string? _toolRuleWarnings;

    /// <summary>The hand-written rules of settings.json (tools.approvals). An unknown word counts as deny; each new set of
    /// warnings is logged once.</summary>
    private IReadOnlyDictionary<string, Hotline.Core.Tools.ToolApproval> ToolRules()
    {
        var rules = Hotline.Core.Tools.ToolRules.Parse(_settingsService?.Current.Tools.Approvals, out var warnings);
        var text = string.Join("; ", warnings.Select(w => w.LogText)); // code and English: the same in every interface language
        if (text != _toolRuleWarnings)
        {
            _toolRuleWarnings = text;
            if (text.Length > 0) _log?.Error($"tools.approvals: {text}");
        }
        return rules;
    }
}
