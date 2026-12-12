using Hotline.App.Chat;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class ChatPage(SettingsPageContext context, SettingsSchemaCards schema, StateStore? state, ContinueInEditor continueIn)
{
    internal void Build(StackPanel pageHost)
    {
        schema.AddTo(pageHost, SettingsPage.Chat, new ToolbarShortcutCards(context, state));
        BuildMemoryCard(pageHost);
        continueIn.BuildShared(pageHost);
    }

    /// <summary>Chat › memory.md: what every chat sees; opened in the editor.</summary>
    private void BuildMemoryCard(StackPanel pageHost)
    {
        var memory = new MemoryStore(Path.Combine(context.DataDirectory, "memory.md"));
        var text = memory.Read();
        var lines = text.Length == 0 ? 0 : text.Split('\n').Length;
        var edit = new Button { Content = Strings.Memory_Edit };
        edit.Click += (_, _) =>
        {
            try { memory.EnsureFile(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { context.Log.Error("memory.md setup failed", ex); }
            CliRunner.OpenInEditor(memory.Path);
        };
        pageHost.Children.Add(context.Card("memory.md", lines == 0 ? Strings.Memory_Empty : L.F(Strings.Memory_Lines, lines), edit));
    }
}
