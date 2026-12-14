using Hotline.Core.Diagnostics;

namespace Hotline.Core.Tests;

/// <summary>Warning checks by code and values (the text depends on the interface language).</summary>
internal static class ConfigWarnings
{
    /// <summary>Whether the warning has this code and every one of these values among its own.</summary>
    public static bool Is(this ConfigWarning warning, string code, params object?[] args) =>
        warning.Code == code && args.All(warning.Args.Contains);
}
