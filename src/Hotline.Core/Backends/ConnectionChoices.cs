using Hotline.Core.Backends.Agy;
using Hotline.Core.Backends.ClaudeCode;
using Hotline.Core.Backends.Codex;
using Hotline.Core.Platform;
using Hotline.Core.Settings;

namespace Hotline.Core.Backends;

/// <summary>
/// The CLI connections the first-run card offers: all of them, always, in one fixed order, each marked installed or not
/// (an installed one can be picked; a missing one is shown dimmed so new users see it exists).
/// </summary>
public static class ConnectionChoices
{
    public static readonly IReadOnlyList<BackendType> Clis = [BackendType.ClaudeCode, BackendType.Codex, BackendType.Antigravity];

    /// <summary>The services "Use an API key" offers (local servers come with their presets).</summary>
    public static readonly IReadOnlyList<BackendType> ApiKeys = [BackendType.Anthropic, BackendType.Gemini, BackendType.OpenAiCompatible];

    public static IReadOnlyList<(BackendType Type, bool Installed)> Plan(IReadOnlyCollection<BackendType> installed) =>
        [.. Clis.Select(t => (t, installed.Contains(t)))];

    public static List<BackendType> DetectInstalled(Func<string, bool> exists, string userProfile, string? localAppData,
        string? path, string arch, Func<string, DriveType>? driveType = null)
    {
        bool ExistsOnLocalDrive(string candidate)
        {
            if (!SafeDirectory.IsLocal(candidate)) return false;
            var drive = candidate[..1];
            var type = driveType?.Invoke(drive) ?? new DriveInfo(drive).DriveType;
            return type is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram && exists(candidate);
        }

        var found = new List<BackendType>();
        try
        {
            if (ClaudeLocator.Find(null, ExistsOnLocalDrive, userProfile, path) is not null) found.Add(BackendType.ClaudeCode);
            if (AgyLocator.Find(null, ExistsOnLocalDrive, localAppData, path) is not null) found.Add(BackendType.Antigravity);
            if (CodexLocator.Find(null, ExistsOnLocalDrive, path, arch) is not null) found.Add(BackendType.Codex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return found;
    }
}
