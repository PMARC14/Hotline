using Hotline.App.Chat;
using Hotline.App.Interop;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class AppearancePage(SettingsPageContext context, SettingsSchemaCards schema)
{
    internal void Build(StackPanel pageHost)
    {
        schema.AddTo(pageHost, SettingsPage.Appearance);
        BuildWindowsOverrideNote();
        BuildSoundsSection(pageHost);
    }

    /// <summary>Says when Windows' contrast theme or transparency switch overrides the colours or backdrop chosen here.</summary>
    private void BuildWindowsOverrideNote()
    {
        var windows = SystemTheme.Colors;
        var message = windows.Contrast is not null ? Strings.Set_Override_Contrast : !windows.Transparency ? Strings.Set_Override_Transparency : null;
        if (message is null) return;
        context.Banner(message, InfoBarSeverity.Informational, closable: false);
    }

    /// <summary>
    /// Appearance › Sounds: what plays when the panel opens and closes. Off, a Windows sound (the current sound scheme)
    /// or a .wav from ~/.hotline/sounds; ▶ plays it; the folder button opens the sounds folder.
    /// </summary>
    private void BuildSoundsSection(StackPanel pageHost)
    {
        pageHost.Children.Add(new TextBlock
        {
            Text = Strings.Sound_Title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 16, 0, 4),
        });
        var folder = Interop.SoundPlayer.Directory(context.DataDirectory);
        var choices = new List<(string Label, string Value)> { (Strings.Sound_Off, Hotline.Core.Windowing.Sounds.Off) };
        choices.AddRange(Interop.SoundPlayer.Files(folder).Select(f => (L.F(Strings.Sound_File, f), f)));
        choices.AddRange(Interop.SoundPlayer.WindowsEvents().Select(e => (L.F(Strings.Sound_Windows, e), Hotline.Core.Windowing.Sounds.WindowsPrefix + e)));
        UIElement Picker(Func<string> get, Action<string> set)
        {
            var box = new ComboBox { MinWidth = 260 };
            foreach (var (label, _) in choices) box.Items.Add(label);
            var initial = get();
            var current = choices.FindIndex(c => string.Equals(c.Value, initial, StringComparison.OrdinalIgnoreCase));
            if (current < 0) { box.Items.Add(initial); current = box.Items.Count - 1; } // a value typed into settings.json
            box.SelectedIndex = current;
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex >= 0 && box.SelectedIndex < choices.Count) set(choices[box.SelectedIndex].Value);
                else if (box.SelectedIndex == choices.Count) set(initial);
            };
            var play = new Button { Content = new FontIcon { Glyph = "\uE768", FontSize = 12 }, Padding = new Thickness(8, 4, 8, 4) };
            ToolTipService.SetToolTip(play, Strings.Sound_Play);
            AutomationProperties.SetName(play, Strings.Sound_Play);
            play.Click += (_, _) => Interop.SoundPlayer.Play(get(), folder, context.Log);
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { box, play } };
        }
        pageHost.Children.Add(context.Card(Strings.Sound_Open, null, Picker(() => context.Settings.Current.Window.OpenSound, v => context.Settings.Update(s => s.Window.OpenSound = v))));
        pageHost.Children.Add(context.Card(Strings.Sound_Close, null, Picker(() => context.Settings.Current.Window.CloseSound, v => context.Settings.Update(s => s.Window.CloseSound = v))));
        var open = new Button { Content = Strings.Sound_OpenFolder };
        open.Click += (_, _) => { System.IO.Directory.CreateDirectory(folder); CliRunner.OpenFolder(folder); };
        pageHost.Children.Add(context.Card(Strings.Sound_Folder, L.F(Strings.Sound_Folder_Desc, folder), open));
    }
}
