using Hotline.Core.Activation;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using ActivationKind = Hotline.Core.Activation.ActivationKind;

namespace Hotline.App;

/// <summary>Turns activations and key events into popup actions. All calls except <see cref="Snapshot"/> must be on the UI thread.</summary>
public sealed class ActivationRouter(PopupWindow popup, ActivationSettings settings, KeyEventDeduper deduper, FileLog log, Func<bool>? testLinksEnabled = null)
{
    /// <summary>
    /// Copies everything needed out of the WinRT activation args. Call this synchronously where the args are
    /// received: for a redirected launch they proxy into the redirecting process, which exits once the
    /// redirect completes, after which any access fails with RPC_E_DISCONNECTED/0x800706BE (seen as crashes).
    /// </summary>
    public static ActivationRequest Snapshot(AppActivationArguments args, bool isFirstLaunch)
    {
        var kind = args.Kind switch
        {
            ExtendedActivationKind.Launch => ActivationKind.Launch,
            ExtendedActivationKind.Protocol => ActivationKind.Protocol,
            ExtendedActivationKind.ProtocolForResults => ActivationKind.ProtocolForResults,
            ExtendedActivationKind.StartupTask => ActivationKind.StartupTask,
            _ => ActivationKind.Other,
        };
        var uri = args.Data is IProtocolActivatedEventArgs protocol ? protocol.Uri : null;
        if (!string.Equals(uri?.Scheme, AppActionRequest.Scheme, StringComparison.OrdinalIgnoreCase))
            return new ActivationRequest(kind, uri, isFirstLaunch);

        // App Actions: copy the inputs and the caller now, and tell Windows we're done (we return no results; the
        // panel opens with the content). Waiting would keep Click to Do's request open.
        Dictionary<string, string>? inputs = null;
        string? caller = null;
        switch (args.Data)
        {
            case ProtocolForResultsActivatedEventArgs forResults:
                inputs = Copy(forResults.Data);
                caller = forResults.CallerPackageFamilyName;
                if (AppActionRequest.IsWindowsCaller(caller)) KeepImage(inputs); // a temporary photo may be deleted once we report completion
                forResults.ProtocolForResultsOperation?.ReportCompleted(new Windows.Foundation.Collections.ValueSet());
                break;
            case IProtocolActivatedEventArgsWithCallerPackageFamilyNameAndData withData:
                inputs = Copy(withData.Data);
                caller = withData.CallerPackageFamilyName;
                break;
        }
        return new ActivationRequest(kind, uri, isFirstLaunch, inputs, caller);
    }

    /// <summary>Folder for images handed over by App Actions (deleted after they're attached).</summary>
    public static string ActionImagesFolder => Path.Combine(Path.GetTempPath(), "hotline-actions");

    /// <summary>The largest action image Hotline reads.</summary>
    public const long MaxActionImageBytes = 20 * 1024 * 1024;

    /// <summary>True for a copy <see cref="KeepImage"/> made (directly in <see cref="ActionImagesFolder"/>), never the original.</summary>
    public static bool IsOwnActionImage(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(ActionImagesFolder).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies an action's image (png/jpg, at most 20 MB) to <see cref="ActionImagesFolder"/> and points the input there.</summary>
    private static void KeepImage(Dictionary<string, string>? inputs)
    {
        if (inputs is null || !inputs.TryGetValue("image", out var path)) return;
        // Before any File.Exists/Copy: a network path would make Windows connect to the share (and leak the user's hash).
        if (!AppActionRequest.IsSafeLocalImagePath(path)) return;
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length > MaxActionImageBytes) { inputs.Remove("image"); return; } // never read whole
            Directory.CreateDirectory(ActionImagesFolder);
            var copy = Path.Combine(ActionImagesFolder, Guid.NewGuid().ToString("N") + ext);
            File.Copy(path, copy);
            inputs["image"] = copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { } // keep the original path
    }

    private static Dictionary<string, string>? Copy(Windows.Foundation.Collections.ValueSet? data) =>
        data?.Where(kv => kv.Value is string).ToDictionary(kv => kv.Key, kv => (string)kv.Value);

    /// <summary>An App Action (Click to Do, another app): open the panel with its content and maybe run it.</summary>
    public event Action<AppActionRequest>? AppActionRequested;

    /// <summary>hotline://selftest renders a scripted conversation in the hidden panel (no typing).</summary>
    public event Action<Uri?>? SelfTestRequested;
    /// <summary>hotline://demo[?scene=…] shows the panel with a scripted example conversation (README screenshots; no AI call): the scene name, or null.</summary>
    public event Action<string?>? DemoRequested;
    /// <summary>hotline://grips?show=1|0 (tests and screenshots): the Alt grips without holding Alt.</summary>
    public event Action<bool>? GripsRequested;
    /// <summary>The Settings window, on the named page when the link has ?page=.</summary>
    public event Action<string?>? OpenSettingsRequested;
    /// <summary>The Voice key action: start (hold), stop (release) or toggle (short press).</summary>
    public event Action<VoiceCommand>? VoiceRequested;

    public void OnActivation(ActivationRequest request)
    {
        log.Info($"activation kind={request.Kind} first={request.IsFirstLaunch}");
        log.Debug($"activation uri={LogText.SafeUri(request.Uri)}"); // never the query: App Actions links carry your text or images
        var host = request.Uri?.Host;
        if ((string.Equals(host, "demo", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(host, "selftest", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(host, "grips", StringComparison.OrdinalIgnoreCase)) &&
            testLinksEnabled?.Invoke() != true) return;
        if (string.Equals(request.Uri?.Host, "demo", StringComparison.OrdinalIgnoreCase))
        {
            DemoRequested?.Invoke(System.Web.HttpUtility.ParseQueryString(request.Uri!.Query)["scene"]);
            return;
        }
        if (string.Equals(request.Uri?.Host, "grips", StringComparison.OrdinalIgnoreCase))
        {
            // Test link: show (show=1) or hide the Alt grips on the open panel through the same code as Alt.
            GripsRequested?.Invoke(System.Web.HttpUtility.ParseQueryString(request.Uri!.Query)["show"] != "0");
            return;
        }
        if (string.Equals(request.Uri?.Host, "selftest", StringComparison.OrdinalIgnoreCase))
        {
            SelfTestRequested?.Invoke(request.Uri);
            return;
        }
        var plan = ActivationPlanner.Plan(request);
        if (plan.OpenSettings) { OpenSettingsRequested?.Invoke(plan.SettingsPage); return; }
        if (plan.AppAction is { } action)
        {
            log.Info($"app action: {(action.QuickAction ?? "ask")} ({(action.Text is null ? "image" : $"{action.Text.Length} chars")}, from Windows: {action.FromWindows})");
            popup.ShowPopup(readSelection: false); // the action brings its own content
            AppActionRequested?.Invoke(action);
            return;
        }
        if (plan.Key is { } key) OnKey(key, KeySource.Protocol, plan.ReadSelection);
        else if (plan.ShowPopup) popup.ShowPopup(plan.ReadSelection);
    }

    /// <param name="readSelection">False for a key link any web page could send (see ActivationPlanner): it only shows or
    /// toggles the panel (KeyActionResolver.ForLink), never reads the selection, and takes no part in de-duplicating the
    /// real key (a link must not swallow a key press that follows it).</param>
    public void OnKey(KeyEvent e, KeySource source, bool readSelection = true)
    {
        var action = KeyActionResolver.Resolve(e, settings);
        if (source == KeySource.Protocol && action == KeyAction.Voice)
        {
            if (e != KeyEvent.HoldStop) popup.ShowPopup(readSelection: false);
            return;
        }
        if (!readSelection)
        {
            action = KeyActionResolver.ForLink(action);
            log.Info($"key {e} via a link -> {action}");
            Execute(action, e, readSelection: false);
            return;
        }
        if (!deduper.ShouldHandle(e, source))
        {
            log.Info($"key {e} via {source} (duplicate, ignored)");
            return;
        }
        log.Info($"key {e} via {source} -> {action}");
        popup.SetStatus($"Last key: {e} via {source} → {action}");
        Execute(action, e, readSelection);
    }

    public void TogglePopup() => popup.Toggle();

    private void Execute(KeyAction action, KeyEvent e = KeyEvent.Tap, bool readSelection = true)
    {
        switch (action)
        {
            case KeyAction.Voice when e == KeyEvent.HoldStop:
                VoiceRequested?.Invoke(VoiceCommand.Stop);
                break;
            case KeyAction.Voice:
                popup.ShowPopup(readSelection);
                VoiceRequested?.Invoke(e == KeyEvent.HoldStart ? VoiceCommand.Start : VoiceCommand.Toggle);
                break;
            case KeyAction.None:
                break;
            case KeyAction.TogglePopup:
                popup.Toggle(readSelection);
                break;
            case KeyAction.NewChat:
                popup.RequestNewChat();
                popup.ShowPopup(readSelection);
                break;
            case KeyAction.CaptureWindow:
                popup.ShowPopup(readSelection);
                popup.RequestCapture(window: true);
                break;
            case KeyAction.RegionSelect:
                popup.ShowPopup(readSelection);
                popup.RequestRegionCapture();
                break;
            default:
                popup.ShowPopup(readSelection);
                break;
        }
    }
}

public enum VoiceCommand { Start, Stop, Toggle }
