using Hotline.Core.Settings;

namespace Hotline.Core.Activation;

public static class KeyActionResolver
{
    public static KeyAction Resolve(KeyEvent e, ActivationSettings s) => e switch
    {
        KeyEvent.Tap => s.Tap,
        KeyEvent.HoldStart => s.Hold,
        KeyEvent.HoldStop when s.Hold == KeyAction.Voice => KeyAction.Voice, // release ends push-to-talk
        _ => KeyAction.None,
    };

    /// <summary>
    /// What a plain hotline://key link may do, which any web page can send: show or toggle the panel, nothing that takes data
    /// or loses it. A capture (a screenshot of the app in front) and a new chat (drops the open chat and its attachments)
    /// become a plain show; Voice is handled before this (a link never starts the microphone).
    /// </summary>
    public static KeyAction ForLink(KeyAction action) => action switch
    {
        KeyAction.NewChat or KeyAction.CaptureWindow or KeyAction.RegionSelect => KeyAction.ShowPopup,
        _ => action,
    };
}
