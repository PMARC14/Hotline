using Hotline.App.Chat;
using Hotline.Core.Chat;
using Hotline.Core.Text.Localization;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class PromptsPage(SettingsPageContext context, PromptLibrary prompts)
{
    internal void Build(StackPanel pageHost)
    {
        pageHost.Children.Add(new TextBlock
        {
            Text = Strings.Prompts_Intro,
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8),
        });
        var chat = context.Settings.Current.Chat;
        foreach (var name in prompts.List())
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var edit = new Button { Content = Strings.Common_Edit };
            edit.Click += (_, _) => CliRunner.OpenInEditor(prompts.PathFor(name));
            buttons.Children.Add(edit);
            if (name != chat.DefaultPrompt)
            {
                var makeDefault = new Button { Content = Strings.Prompts_MakeDefault };
                makeDefault.Click += (_, _) => { context.Settings.Update(s => s.Chat.DefaultPrompt = name); context.ShowPage("Prompts"); };
                buttons.Children.Add(makeDefault);
            }
            if (name != PromptLibrary.DefaultName)
            {
                var delete = new Button { Content = Strings.Common_Delete };
                delete.Click += async (_, _) =>
                {
                    if (!await context.ConfirmAsync(L.F(Strings.Prompts_DeleteConfirm, name), null, Strings.Common_Delete)) return;
                    try { prompts.Delete(name); } // through a backup set: a failed backup keeps the file
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { context.Fail("deleting a prompt failed", ex); return; }
                    if (chat.DefaultPrompt == name) context.Settings.Update(s => s.Chat.DefaultPrompt = PromptLibrary.DefaultName);
                    context.ShowPage("Prompts");
                };
                buttons.Children.Add(delete);
            }
            pageHost.Children.Add(context.Card(name, name == chat.DefaultPrompt ? Strings.Prompts_Default : null, buttons));
        }
        var create = new Button { Content = Strings.Prompts_New, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        create.Click += (_, _) => { CliRunner.OpenInEditor(prompts.PathFor(prompts.Create())); context.ShowPage("Prompts"); };
        var open = new Button { Content = Strings.Prompts_OpenFolder };
        open.Click += (_, _) => CliRunner.OpenFolder(prompts.Directory);
        pageHost.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { create, open } });
    }
}
