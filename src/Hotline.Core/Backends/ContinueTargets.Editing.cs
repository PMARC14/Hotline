using Hotline.Core.Settings;

namespace Hotline.Core.Backends;

public enum ConnectionContinueMode { Shared, Own, None }

public static partial class ContinueTargets
{
    public static ConnectionContinueMode ModeFor(ConnectionProfile profile) => profile.ContinueIn switch
    {
        null => ConnectionContinueMode.Shared,
        { Count: 0 } => ConnectionContinueMode.None,
        _ => ConnectionContinueMode.Own,
    };

    /// <summary>Creates a connection override. An own list starts with the shared targets or the llama.cpp preset.</summary>
    public static List<ContinueTarget>? CreateOverride(HotlineSettings settings, ConnectionContinueMode mode)
    {
        List<ContinueTarget> shared = [.. Shared(settings)];
        return mode switch
        {
            ConnectionContinueMode.Shared => null,
            ConnectionContinueMode.None => [],
            _ => shared.Count > 0 ? shared : [ReadyMade[0].Target],
        };
    }
}
