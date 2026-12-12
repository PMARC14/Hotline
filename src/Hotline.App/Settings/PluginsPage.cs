using Hotline.App.Chat;
using Hotline.Core.Plugins;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Settings;

internal sealed class PluginsPage(SettingsPageContext context, PluginSession? session)
{
    private string Folder => Path.Combine(context.DataDirectory, "plugins");
    private static string Samples => Path.Combine(AppContext.BaseDirectory, "samples", "plugins");
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;

    internal void Build(StackPanel pageHost)
    {
        var open = new Button { Content = Strings.Common_OpenFolder };
        open.Click += (_, _) => CliRunner.OpenFolder(Folder);
        var install = new Button { Content = Strings.Plugin_InstallSamples };
        install.Click += (_, _) => Install();
        var protocol = new HyperlinkButton
        {
            Content = Strings.Plugin_Protocol,
            NavigateUri = new Uri("https://github.com/PMARC14/Hotline/blob/main/samples/plugins/README.md"),
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { open, install } };
        pageHost.Children.Add(context.Card(Folder, null, actions));
        pageHost.Children.Add(protocol);
        _ = AddInstalledAsync(pageHost, protocol);
    }

    private async Task AddInstalledAsync(StackPanel pageHost, HyperlinkButton protocol)
    {
        try
        {
            var folder = Folder;
            var installed = await Task.Run(() => PluginCatalog.Installed(folder));
            if (!pageHost.Children.Contains(protocol)) return;
            if (installed.Count == 0)
                pageHost.Children.Add(new TextBlock { Text = Strings.Plugin_NoInstalled, TextWrapping = TextWrapping.Wrap });
            foreach (var plugin in installed) pageHost.Children.Add(PluginCard(plugin));
        }
        catch (Exception ex)
        {
            if (pageHost.Children.Contains(protocol)) context.Fail("listing plugins", ex);
        }
    }

    private Border PluginCard(PluginEntry plugin)
    {
        var details = Details(plugin);
        if ((plugin.Problem ?? session?.LastError(plugin)) is { } error)
            details += "\n" + L.F(Strings.Plugin_LastError, error);
        var toggle = new ToggleSwitch { IsOn = IsEnabled(plugin.Id), MinWidth = 0, OnContent = "", OffContent = "" };
        toggle.IsEnabled = toggle.IsOn || plugin.Manifest is not null;
        toggle.Toggled += OnToggled;
        return context.Card(plugin.Manifest?.Name ?? plugin.Id, details, toggle);

        async void OnToggled(object sender, RoutedEventArgs args)
        {
            toggle.Toggled -= OnToggled;
            toggle.IsEnabled = false;
            try
            {
                var enable = toggle.IsOn;
                if (enable)
                {
                    var (review, problem) = await Task.Run(() =>
                    {
                        var execution = PluginHost.ReviewExecution(plugin, out var error);
                        return (execution, error);
                    });
                    if (!context.IsCurrentPage("Plugins")) return;
                    if (review is null)
                    {
                        context.Banner(L.F(Strings.Plugin_ReadFailed, plugin.Id, problem ?? Strings.Plugin_Changed), InfoBarSeverity.Warning);
                        return;
                    }
                    if (!await ConfirmEnableAsync(plugin, review) || !context.IsCurrentPage("Plugins")) return;
                    var folder = Folder;
                    var current = await Task.Run(() =>
                        PluginHost.ReviewExecution(PluginCatalog.Find(folder, [plugin.Id]).SingleOrDefault()));
                    if (!context.IsCurrentPage("Plugins")) return;
                    if (!review.Matches(current))
                    {
                        context.RefreshPage();
                        context.Banner(Strings.Plugin_Changed, InfoBarSeverity.Warning);
                        return;
                    }
                }
                context.Settings.Update(s =>
                {
                    s.Plugins.Enabled.RemoveAll(id => Ids.Equals(id, plugin.Id));
                    if (enable) s.Plugins.Enabled.Add(plugin.Id);
                });
            }
            catch (Exception ex) { context.Fail("changing plugin enablement", ex); }
            finally
            {
                toggle.IsOn = IsEnabled(plugin.Id);
                toggle.IsEnabled = toggle.IsOn || plugin.Manifest is not null;
                toggle.Toggled += OnToggled;
            }
        }
    }

    private bool IsEnabled(string id) => context.Settings.EnabledPlugins.Contains(id, Ids);

    private Task<bool> ConfirmEnableAsync(PluginEntry plugin, PluginExecution review) =>
        context.ConfirmAsync(L.F(Strings.Plugin_EnableTitle, plugin.Manifest!.Name), new ScrollViewer
        {
            MaxHeight = 240,
            Content = new TextBlock
            {
                Text = Details(plugin, review.CommandLine) + "\n\n" + Strings.Plugin_EnableBody,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            },
        }, Strings.Plugin_Enable);

    private static string Details(PluginEntry plugin, string? commandLine = null) => plugin.Manifest is { } manifest
        ? L.F(Strings.Plugin_Details, plugin.Id, string.Join(", ", manifest.ProvidesList), commandLine ?? manifest.CommandLine) : plugin.Id;

    private void Install()
    {
        try
        {
            var plan = PluginSamples.Plan(Samples, Folder);
            if (plan.Count == 0)
            {
                context.Banner(Strings.Plugin_NoNewSamples, InfoBarSeverity.Informational, announce: true);
                return;
            }
            // An id can be enabled in the file even when its folder is absent. Save it as off before putting code there.
            if (context.Settings.Update(s => s.Plugins.Enabled.RemoveAll(id => plan.Contains(id, Ids))).Count > 0) return;
            foreach (var id in plan) PluginSamples.Install(Samples, Folder, id);
            context.RefreshPage();
            context.Banner(L.F(Strings.Plugin_Installed, string.Join(", ", plan)), InfoBarSeverity.Success, announce: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.RefreshPage();
            context.Fail("installing plugin samples", ex);
        }
    }
}
