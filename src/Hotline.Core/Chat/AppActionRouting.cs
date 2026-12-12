using Hotline.Core.Activation;

namespace Hotline.Core.Chat;

public enum AppActionDelivery { Compose, Stage, Send }

public static class AppActionRouting
{
    public static bool HasDraft(string text, bool hasAttachments, bool voiceActive, bool preparing, bool editing) =>
        editing || hasAttachments || !string.IsNullOrWhiteSpace(text) || voiceActive || preparing;

    public static AppActionDelivery Route(AppActionRequest action, bool hasDraft, bool editing)
    {
        if (editing || hasDraft && action.FromWindows && action.QuickAction is not null) return AppActionDelivery.Stage;
        return action.AutoSend && !hasDraft ? AppActionDelivery.Send : AppActionDelivery.Compose;
    }
}
