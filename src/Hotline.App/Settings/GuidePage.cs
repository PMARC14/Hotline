using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class GuidePage(SettingsPageContext context)
{
    /// <summary>Settings › Guide: every feature in short (Core Settings.Guide lists the sections; texts in every language).</summary>
    internal void Build(StackPanel pageHost)
    {
        pageHost.Children.Add(new TextBlock { Text = Strings.Guide_Intro, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8) });
        string Text(string key) => Strings.ResourceManager.GetString(key, System.Globalization.CultureInfo.CurrentUICulture) ?? key;
        foreach (var section in Hotline.Core.Settings.Guide.Sections)
        {
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock
            {
                Text = Text(Hotline.Core.Settings.Guide.TitleKey(section)),
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            });
            foreach (var paragraph in Text(Hotline.Core.Settings.Guide.BodyKey(section)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                body.Children.Add(new TextBlock { Text = paragraph, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            pageHost.Children.Add(new Border { Child = body, Style = context.CardStyle });
        }
    }
}
