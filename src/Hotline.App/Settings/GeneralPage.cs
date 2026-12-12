using Hotline.App.Interop;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class GeneralPage(SettingsPageContext context, SettingsSchemaCards schema)
{
    internal void Build(StackPanel pageHost)
    {
        schema.AddTo(pageHost, SettingsPage.General);
        BuildCopilotKeyCard(pageHost);
        BuildStartupCard(pageHost);
    }

    /// <summary>Choosing Hotline for the Copilot key happens in Windows Settings; this explains it and opens the page.</summary>
    private void BuildCopilotKeyCard(StackPanel pageHost)
    {
        var open = new Button { Content = Strings.Set_CopilotKeyApp_Open };
        open.Click += (_, _) => _ = Chat.CopilotKeySettings.OpenAsync(context.Log);
        pageHost.Children.Add(context.Card(Strings.Set_CopilotKeyApp, Strings.Set_CopilotKeyApp_Desc, open));
    }

    /// <summary>Start with Windows (the package's StartupTask; not a settings.json value — Windows owns it).</summary>
    private void BuildStartupCard(StackPanel pageHost)
    {
        var status = new TextBlock();
        var toggle = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0 };
        var updating = true;
        async void Refresh()
        {
            try
            {
                var state = await StartupRegistration.GetStateAsync();
                updating = true;
                toggle.IsOn = state is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
                toggle.IsEnabled = state is not (null or Windows.ApplicationModel.StartupTaskState.DisabledByPolicy or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy);
                status.Text = StartupRegistration.Describe(state);
            }
            catch (Exception ex) { context.Log.Error("reading the startup state failed", ex); }
            finally { updating = false; }
        }
        toggle.Toggled += async (_, _) =>
        {
            if (updating) return;
            try
            {
                if (toggle.IsOn)
                {
                    var state = await StartupRegistration.EnableAsync();
                    if (state == Windows.ApplicationModel.StartupTaskState.DisabledByUser)
                        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps"));
                }
                else await StartupRegistration.DisableAsync();
            }
            catch (Exception ex) { context.Fail("changing start with Windows failed", ex); }
            Refresh();
        };
        pageHost.Children.Add(context.CardWithStatus(Strings.Settings_Startup, status, toggle));
        Refresh();
    }
}
