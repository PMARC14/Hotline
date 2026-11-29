namespace Hotline.Core.Activation;

/// <summary>Subset of activation kinds Hotline cares about (mapped from Windows App SDK's ExtendedActivationKind).</summary>
public enum ActivationKind { Launch, Protocol, ProtocolForResults, StartupTask, Other }

/// <summary>
/// Plain snapshot of an activation. Windows activation args for a redirected launch are proxies into the
/// short-lived redirecting process; read them once, immediately, and work from this copy.
/// </summary>
public sealed record ActivationRequest(ActivationKind Kind, Uri? Uri, bool IsFirstLaunch,
    IReadOnlyDictionary<string, string>? Inputs = null, string? CallerPackageFamily = null);

/// <summary>What to do: route a key event, show the popup, or (neither) stay in the tray. ReadSelection: attach the text
/// selected in the app in front (not when the panel opens to show an answer).</summary>
public sealed record ActivationPlan(KeyEvent? Key, bool ShowPopup, bool OpenSettings = false, AppActionRequest? AppAction = null, bool ReadSelection = true,
    string? SettingsPage = null);

public static class ActivationPlanner
{
    /// <summary>hotline://settings?page=Connections: the Settings page to open (a navigation tag; the window ignores unknown ones).</summary>
    private static string? SettingsPageOf(Uri? uri)
    {
        foreach (var pair in (uri?.Query ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq > 0 && pair[..eq].Equals("page", StringComparison.OrdinalIgnoreCase) && Uri.UnescapeDataString(pair[(eq + 1)..]).Trim() is { Length: > 0 } page)
                return page;
        }
        return null;
    }

    public static ActivationPlan Plan(ActivationRequest r) => r.Kind switch
    {
        // App Actions (Click to Do and other apps): the content arrives as inputs; an unusable one does nothing.
        ActivationKind.Protocol or ActivationKind.ProtocolForResults when string.Equals(r.Uri?.Scheme, AppActionRequest.Scheme, StringComparison.OrdinalIgnoreCase) =>
            AppActionRequest.Parse(r.Uri, r.Inputs, r.CallerPackageFamily, r.Kind == ActivationKind.ProtocolForResults) is { } action ? new ActivationPlan(null, false, AppAction: action) : new ActivationPlan(null, false),
        // A Copilot key press while Hotline isn't running arrives as ProtocolForResults.
        ActivationKind.Protocol or ActivationKind.ProtocolForResults =>
            // A plain Protocol key link can come from any web page: it runs the key's action without reading the selection.
            ActivationParser.ParseUri(r.Uri) is { } key ? new ActivationPlan(key, false, ReadSelection: r.Kind == ActivationKind.ProtocolForResults)
            : string.Equals(r.Uri?.Host, "settings", StringComparison.OrdinalIgnoreCase) ? new ActivationPlan(null, false, OpenSettings: true, SettingsPage: SettingsPageOf(r.Uri))
            // hotline://tray: start or wake quietly in the tray (used by install/test scripts)
            : string.Equals(r.Uri?.Host, "tray", StringComparison.OrdinalIgnoreCase) ? new ActivationPlan(null, false)
            // hotline://answer: a click on the "answer finished" notification
            : string.Equals(r.Uri?.Host, "answer", StringComparison.OrdinalIgnoreCase) ? new ActivationPlan(null, true, ReadSelection: false)
            // Anything else from a link (hotline://open, a web page's own text): any page can launch it, so it never
            // reads the selection of the app in front. A key press (above) and a normal launch below still do.
            : new ActivationPlan(null, true, ReadSelection: false),
        ActivationKind.StartupTask when r.IsFirstLaunch => new ActivationPlan(null, false), // signed in: stay in tray
        _ => new ActivationPlan(null, true),
    };
}
