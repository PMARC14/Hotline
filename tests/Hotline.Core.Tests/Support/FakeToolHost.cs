using System.Text.Json;
using Hotline.Core.Tools;

namespace Hotline.Core.Tests;

/// <summary>A tool host with one read_file tool that records each call and answers with <see cref="Result"/>.</summary>
internal sealed class FakeToolHost : IToolHost
{
    public List<(string Name, string Args)> Calls { get; } = [];
    public Func<string, ToolResult> Result { get; set; } = name => new ToolResult($"{name} result", false);
    public Task<IReadOnlyList<ToolSpec>> GetToolsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ToolSpec>>(
    [
        new ToolSpec("files__read_file", "files", "read_file", "Reads a file", JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""").RootElement, true),
    ]);
    public Task<ToolResult> CallAsync(ToolSpec tool, JsonElement arguments, CancellationToken ct)
    {
        Calls.Add((tool.ApiName, arguments.GetRawText()));
        return Task.FromResult(Result(tool.ApiName));
    }
}
