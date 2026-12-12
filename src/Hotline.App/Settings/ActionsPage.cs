using Hotline.App.Chat;
using Hotline.Core.Chat;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

/// <summary>The quick actions in the actions folder.</summary>
internal sealed class ActionsPage(SettingsPageContext context)
{
    internal void Build(StackPanel pageHost)
    {
        var actions = new QuickActions(Path.Combine(context.DataDirectory, "actions"));
        pageHost.Children.Add(new TextBlock
        {
            Text = Strings.Actions_Intro,
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8),
        });
        foreach (var action in actions.List())
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var edit = new Button { Content = Strings.Common_Edit };
            edit.Click += (_, _) => CliRunner.OpenInEditor(actions.PathFor(action.Name));
            var rename = new Button { Content = Strings.Actions_Rename };
            rename.Click += async (_, _) =>
            {
                try { await RenameActionAsync(actions, action.Name); }
                catch (Exception ex) { context.Fail("renaming a quick action failed", ex); }
            };
            var delete = new Button { Content = Strings.Common_Delete };
            delete.Click += async (_, _) =>
            {
                if (!await context.ConfirmAsync(L.F(Strings.Actions_DeleteConfirm, action.Name), null, Strings.Common_Delete)) return;
                try { actions.Delete(action.Name); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { context.Fail("deleting a quick action failed", ex); return; } // a locked file
                context.ShowPage("Actions");
            };
            buttons.Children.Add(edit);
            buttons.Children.Add(rename);
            buttons.Children.Add(delete);
            var description = new TextBlock { Text = action.Description };
            var card = context.CardWithStatus("/" + action.Name, description, buttons);
            // The whole instruction under the card, when it says more than the description.
            if (action.Instruction != action.Description)
                pageHost.Children.Add(new StackPanel
                {
                    Spacing = 0,
                    Children =
                    {
                        card,
                        InstructionPreview(action.Instruction),
                    },
                });
            else pageHost.Children.Add(card);
        }
        var create = new Button { Content = Strings.Actions_New, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        create.Click += (_, _) => { CliRunner.OpenInEditor(actions.PathFor(actions.Create())); context.ShowPage("Actions"); };
        var restore = new Button { Content = Strings.Actions_Restore };
        restore.Click += (_, _) =>
        {
            var written = actions.RestoreDefaults();
            context.ShowPage("Actions");
            context.Banner(L.F(Strings.Actions_Restored, written), InfoBarSeverity.Success);
        };
        var open = new Button { Content = Strings.Actions_OpenFolder };
        open.Click += (_, _) => { Directory.CreateDirectory(actions.Directory); CliRunner.OpenFolder(actions.Directory); };
        pageHost.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { create, restore, open } });
    }

    /// <summary>Asks for a new name (letters, digits, - and _, not taken) and renames the action's file.</summary>
    private async Task RenameActionAsync(QuickActions actions, string name)
    {
        var box = new TextBox { Text = name, Header = Strings.Actions_NewName };
        var dialog = new ContentDialog
        {
            XamlRoot = context.XamlRoot, Title = Strings.Actions_Rename, Content = box,
            PrimaryButtonText = Strings.Actions_Rename, CloseButtonText = Strings.Common_Cancel, DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            try
            {
                var to = box.Text.Trim();
                if (to == name) return;
                if (actions.Rename(name, to)) return;
                box.Header = Strings.Actions_RenameInvalid; // keep the dialog open
                e.Cancel = true;
            }
            catch (Exception ex) { e.Cancel = true; context.Fail("renaming a quick action failed", ex); }
        };
        if (await context.ShowDialogAsync(dialog) == ContentDialogResult.Primary) context.ShowPage("Actions");
    }

    /// <summary>An action's instruction under its card: two lines, the whole text in the tooltip and in Edit (a page of full
    /// instructions is a wall of text).</summary>
    private static TextBlock InstructionPreview(string instruction)
    {
        var text = new TextBlock
        {
            Text = instruction, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.65, IsTextSelectionEnabled = true,
            Margin = new Thickness(16, -6, 16, 8), MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(text, instruction);
        return text;
    }
}
