using Hotline.App.Chat;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class AdvancedPage(SettingsPageContext context, SettingsSchemaCards schema, string logsDir, StateStore? state, Func<string, ValueTask> invalidate)
{
    internal void Build(StackPanel pageHost)
    {
        schema.AddTo(pageHost, SettingsPage.Advanced);
        Button Link(string text, Action action)
        {
            var b = new Button { Content = text };
            b.Click += (_, _) => action();
            return b;
        }
        var folder = context.DataDirectory;
        // What the last read of settings.json and the connection files ignored, at the top of the page (like the panel's notice).
        var problems = context.Settings.Problems;
        if (context.Settings.FileError is not null || problems.Count > 0)
        {
            var lines = new List<string>();
            if (context.Settings.FileError is { } fileError) lines.Add(fileError + " " + Strings.Settings_NoticeKept);
            lines.AddRange(problems.Take(15).Select(p => Hotline.Core.Diagnostics.LogText.Clean(p).Replace("\n    ", " ")));
            if (problems.Count > 15) lines.Add(L.F(Strings.Settings_AndMore, problems.Count - 15));
            context.Banner(Strings.Advanced_ProblemsBody + "\n" + string.Join("\n", lines),
                context.Settings.FileError is not null ? InfoBarSeverity.Error : InfoBarSeverity.Warning, closable: false, Strings.Advanced_ProblemsTitle)
                .ActionButton = Link(Strings.Common_OpenFolder, () => CliRunner.OpenFolder(folder));
        }
        pageHost.Children.Add(context.Card(Strings.Advanced_SettingsFile, context.SettingsFile, new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { Link(Strings.Common_OpenFolder, () => CliRunner.OpenFolder(folder)), Link(Strings.Advanced_EditSettings, () => CliRunner.OpenInEditor(context.SettingsFile)) },
        }));
        var connections = Path.Combine(folder, Hotline.Core.Settings.SettingsStore.ConnectionsFolder);
        pageHost.Children.Add(context.Card(Strings.Nav_Connections, L.F(Strings.Advanced_Connections_Desc, connections),
            Link(Strings.Advanced_OpenConnections, () => CliRunner.OpenFolder(connections))));
        pageHost.Children.Add(context.Card(Strings.Advanced_Logs, logsDir, Link(Strings.Advanced_OpenLogs, () => CliRunner.OpenFolder(logsDir))));
        pageHost.Children.Add(context.Card(Strings.Advanced_Support, Strings.Advanced_Support_Desc, new SupportBundleControl(context, logsDir, state).Create()));
        // Reset, with a backup first; switching between sets of settings is just replacing the files (applied live).
        async Task ResetAsync(bool everything)
        {
            if (!await context.ConfirmAsync(everything ? Strings.Advanced_ResetAllTitle : Strings.Advanced_ResetTitle,
                    everything ? Strings.Advanced_ResetAllBody : Strings.Advanced_ResetBody, Strings.Advanced_ResetConfirm)) return;
            try
            {
                var result = context.Settings.Reset(everything);
                foreach (var id in result.Removed) // every removed connection's key goes, whatever else failed
                {
                    try
                    {
                        context.Secrets.Set(SecretKeys.ApiKey(id), null);
                        await invalidate(id);
                    }
                    catch (Exception ex) { context.Log.Error("removing a connection's key failed", ex); }
                }
                context.ShowPage("Advanced");
                if (result.Failed.Count == 0) context.Banner(L.F(Strings.Advanced_ResetDone, result.Backup), InfoBarSeverity.Success);
                else context.Banner(L.F(Strings.Advanced_ResetPartial, result.Backup, string.Join(", ", result.Failed)), InfoBarSeverity.Warning);
            }
            catch (Exception ex) // also a credential-store failure; this runs fire-and-forget
            {
                context.Log.Error("settings reset failed", ex);
                context.Banner(ex.Message, InfoBarSeverity.Error);
            }
        }
        pageHost.Children.Add(context.Card(Strings.Advanced_Reset, L.F(Strings.Advanced_Reset_Desc, folder, Hotline.Core.Settings.SettingsReset.DefaultsPath(folder)),
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Link(Strings.Advanced_ResetSettings, () => _ = ResetAsync(false)), Link(Strings.Advanced_ResetAll, () => _ = ResetAsync(true)) },
            }));
    }
}
