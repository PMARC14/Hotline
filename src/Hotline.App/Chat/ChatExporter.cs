using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Hotline.App.Chat;

/// <summary>
/// "Export…": saves a chat as a Markdown file the user picks (ChatExport: who wrote each message and when, files by
/// name). The open chat exports what the panel holds; a saved one is read from history (a chat Hotline kept only the
/// record of has nothing here: open it first, which reads it from the CLI).
/// </summary>
internal sealed class ChatExporter(PopupWindow popup, ChatController chat, HotlineSettings settings, NoticeArea notices, FileLog log,
    Func<string> currentTitle)
{
    public HistoryStore? History { get; set; }

    /// <param name="conversationId">A saved chat, or null for the open one.</param>
    public async Task ExportAsync(string? conversationId)
    {
        var (title, messages) = conversationId is null || conversationId == chat.ConversationId
            ? (currentTitle(), (IReadOnlyList<ChatMessage>)chat.Messages.ToArray())
            : await Task.Run(() => Saved(conversationId));
        if (messages.Count == 0)
        {
            notices.Show(Strings.Export_Nothing, InfoBarSeverity.Informational);
            return;
        }
        var labels = new ChatExport.Labels(Strings.Transcript_You,
            id => settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? id ?? "",
            TimeZoneInfo.Local);
        var markdown = ChatExport.Markdown(title, messages, labels);

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(ChatExport.FileName(title)),
        };
        picker.FileTypeChoices.Add(Strings.Export_PickerType, [".md"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, popup.Hwnd);
        StorageFile? file;
        using (popup.Modal())
        {
            popup.HideForDialog(); // the normal Windows dialog, not one boxed in by the small always-on-top panel
            try { file = await picker.PickSaveFileAsync(); }
            finally { popup.ShowPopup(readSelection: false); }
        }
        if (file is null) return;
        try
        {
            await FileIO.WriteTextAsync(file, markdown);
            log.Info($"exported a chat ({messages.Count} messages)");
            notices.Show(L.F(Strings.Export_Saved, file.Name), InfoBarSeverity.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            log.Error("chat export failed", ex);
            notices.Show(L.F(Strings.Export_Failed, file.Name, ex.Message), InfoBarSeverity.Warning);
        }
    }

    private (string Title, IReadOnlyList<ChatMessage> Messages) Saved(string conversationId)
    {
        if (History is not { } history) return ("", []);
        var messages = history.Load(conversationId).Select(e => e.ToMessage()).ToArray();
        var title = history.LoadMeta(conversationId)?.Title is { Length: > 0 } kept ? kept
            : HistoryStore.TitleOf(messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? "");
        return (title, messages);
    }
}
