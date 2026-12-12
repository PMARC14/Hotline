using Hotline.App.Chat;
using Hotline.App.Interop;
using Hotline.Core.Chat;
using Hotline.Core.State;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class AboutPage(SettingsPageContext context, string? odrPath, StateStore? state)
{
    /// <summary>About: version, license, where Hotline lives, and how to support it.</summary>
    internal void Build(StackPanel pageHost)
    {
        string version;
        try
        {
            var v = Windows.ApplicationModel.Package.Current.Id.Version;
            version = $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch (InvalidOperationException) { version = Strings.About_DevBuild; } // not packaged
        pageHost.Children.Add(new TextBlock
        {
            Text = L.F(Strings.About_Intro, version),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8),
        });
        HyperlinkButton Link(string text, Uri uri) => new() { Content = text, NavigateUri = uri, Padding = new Thickness(4, 2, 4, 2) };
        if (SupportLinks.DonationsLive)
        {
            Button Donate(string text, Uri uri, bool accent)
            {
                var button = new Button { Content = text };
                if (accent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style s) button.Style = s;
                button.Click += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(uri);
                return button;
            }
            var reminder = new ToggleSwitch { IsOn = context.Settings.Current.General.SupportReminder, OnContent = "", OffContent = "", MinWidth = 0 };
            reminder.Toggled += (_, _) =>
            {
                context.Settings.Update(s => s.General.SupportReminder = reminder.IsOn);
                if (reminder.IsOn) state?.SetShown(Hotline.Core.State.ShownFlag.SupportNote, null); // asked for again: show it once more
            };
            pageHost.Children.Add(context.Card(Strings.About_Support, Strings.About_Support_Desc,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { Donate("GitHub Sponsors", SupportLinks.GitHubSponsors, accent: true), Donate("Ko-fi", SupportLinks.KoFi, accent: false) },
                }));
            pageHost.Children.Add(context.Card(Strings.About_SupportReminder, Strings.About_SupportReminder_Desc, reminder));
        }
        pageHost.Children.Add(context.Card(Strings.About_Project, Strings.About_Project_Desc,
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Link("GitHub", SupportLinks.Repository), Link(Strings.About_ReportProblem, SupportLinks.Issues) },
            }));
        var report = new StackPanel { Spacing = 4 };
        report.Children.Add(new TextBlock { Text = Strings.About_Checking, Opacity = 0.7 });
        pageHost.Children.Add(new Border
        {
            Style = context.CardStyle,
            Child = new StackPanel { Spacing = 6, Children = { new TextBlock { Text = Strings.About_ThisPc }, report } },
        });
        _ = FillReportAsync(report);
        pageHost.Children.Add(context.Card(Strings.About_License, Strings.About_License_Desc,
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Link(Strings.About_License, SupportLinks.License), Link(Strings.About_ThirdParty, SupportLinks.ThirdPartyNotices) },
            }));
    }

    /// <summary>"This PC": which Windows features Hotline can use here, and what to do about the missing ones.</summary>
    private async Task FillReportAsync(StackPanel host)
    {
        IReadOnlyList<PcFeature> features;
        try { features = await ThisPc.CheckAsync(odrPath); }
        catch (Exception ex) { context.Log.Error("this-PC report failed", ex); host.Children.Clear(); host.Children.Add(new TextBlock { Text = Strings.About_CheckFailed }); return; }
        host.Children.Clear();
        foreach (var f in features)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = f.Available ? "✓" : "✗", Opacity = f.Available ? 1 : 0.6, VerticalAlignment = VerticalAlignment.Top });
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = f.Name + "  " });
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = f.Detail, FontSize = 12 });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            host.Children.Add(row);
        }
    }
}
