using Hotline.App.Chat;
using Hotline.App.Interop;
using Hotline.App.Settings;
using Hotline.Core.Activation;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Microsoft.Windows.AppLifecycle;

namespace Hotline.App;

internal sealed class DesktopActivation(PopupWindow popup, SettingsService settings, FileLog log)
{
    private readonly ActivationRouter _router = new(popup, settings.Current.Activation,
        new KeyEventDeduper(TimeProvider.System, TimeSpan.FromMilliseconds(1000)), log,
        testLinksEnabled: () => settings.Current.Diagnostics.TestLinks);

    public void ConnectPresenter(ChatPresenter presenter, SelfTestLinks selfTests)
    {
        _router.SelfTestRequested += selfTests.Run;
        _router.DemoRequested += scene => presenter.Demo(scene);
        _router.GripsRequested += show => presenter.ShowGrips(show);
        _router.VoiceRequested += command => presenter.Voice(command);
        _router.AppActionRequested += action => presenter.RunAppAction(action);
    }

    public void ConnectSettings(SettingsHost settingsHost) =>
        _router.OpenSettingsRequested += page => settingsHost.Show(page);

    public void WatchRedirectedLaunches()
    {
        AppInstance.GetCurrent().Activated += (_, a) =>
        {
            // Snapshot now, on the event thread, while the redirecting process is still alive.
            ActivationRequest request;
            try { request = ActivationRouter.Snapshot(a, isFirstLaunch: false); }
            catch (Exception ex) { log.Error("could not read redirected activation", ex); return; }
            // Exceptions escaping a DispatcherQueue callback fail-fast the process, so contain them.
            popup.DispatcherQueue.TryEnqueue(() =>
            {
                try { _router.OnActivation(request); }
                catch (Exception ex) { log.Error("activation handling failed", ex); }
            });
        };
    }

    public WindowMessageHook RegisterWindowInput()
    {
        var hook = new WindowMessageHook(popup.Hwnd, log);
        // Alt alone would open the (hidden) window menu and swallow the next keys, or beep: Alt is for the panel's grips.
        hook.On(0x0112 /* WM_SYSCOMMAND */, (wParam, _) => ((long)wParam & 0xFFF0) == 0xF100 /* SC_KEYMENU */);
        hook.On(0x02E0 /* WM_DPICHANGED */, popup.OnDpiChanged);
        CopilotFastPath.Register(hook, e => _router.OnKey(e, KeySource.FastPath), log);
        var hotkey = new HotkeyRegistration(hook, () => _router.OnKey(KeyEvent.Tap, KeySource.Hotkey), log);
        hotkey.Apply(settings.Current.Activation.FallbackHotkey);
        // A changed activation.fallbackHotkey applies at once (Settings or settings.json), on the window's thread.
        settings.Changed += () => popup.DispatcherQueue.TryEnqueue(() => hotkey.Apply(settings.Current.Activation.FallbackHotkey));
        return hook;
    }

    public void TogglePopup() => _router.TogglePopup();

    public void HandleInitialLaunch(AppActivationArguments initialActivation)
    {
        try { _router.OnActivation(ActivationRouter.Snapshot(initialActivation, isFirstLaunch: true)); }
        catch (Exception ex) { log.Error("initial activation handling failed", ex); }
    }
}
