using Hotline.Core.Chat;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Backends;

/// <summary>Hands an idle CLI conversation from Hotline to the terminal, on the chat's thread.</summary>
public sealed class ContinueHandoff(ChatController chat, Func<string, ValueTask> stopBackend)
{
    private bool _stopping;

    public async Task ResumeAsync(string conversationId, long destinationVersion, string backendId, Action launch)
    {
        bool SameChat() => chat.ConversationId == conversationId && chat.DestinationVersion == destinationVersion;
        if (!SameChat()) throw new InvalidOperationException(Strings.Continue_ChatChanged);
        if (chat.IsBusy || _stopping) throw new InvalidOperationException(Strings.Recent_Busy);

        // A turn can reopen the backend while disposal is pending, even if it finishes before disposal does.
        var turnStarted = false;
        void OnChatEvent(ChatEvent e) { if (e is AssistantStarted) turnStarted = true; }
        _stopping = true;
        chat.Event += OnChatEvent;
        try
        {
            await stopBackend(backendId);
            if (!SameChat()) throw new InvalidOperationException(Strings.Continue_ChatChanged);
            if (chat.IsBusy || turnStarted) throw new InvalidOperationException(Strings.Recent_Busy);
            launch();
            chat.NewChat();
        }
        finally
        {
            chat.Event -= OnChatEvent;
            _stopping = false;
        }
    }
}
