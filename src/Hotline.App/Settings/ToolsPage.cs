using Hotline.App.Chat;
using Hotline.Core.Chat;
using Hotline.Core.State;
using Hotline.Core.Tools;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class ToolsPage(SettingsPageContext context, McpToolHost? toolHost, string mcpPath, string? odrPath, StateStore? windowState)
{
    /// <summary>MCP servers (mcp.json + Windows agent registry), their status and the approval rules.</summary>
    internal void Build(StackPanel pageHost)
    {
        Button Link(string text, Action action) { var b = new Button { Content = text }; b.Click += (_, _) => action(); return b; }
        pageHost.Children.Add(new TextBlock
        {
            Text = Strings.Tools_Intro,
            TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8),
        });
        pageHost.Children.Add(context.Card(Strings.Tools_Servers, L.F(Strings.Tools_Servers_Desc, mcpPath),
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Link(Strings.Tools_EditMcp, () => CliRunner.OpenInEditor(mcpPath)), Link(Strings.Common_OpenFolder, () => CliRunner.OpenFolder(Path.GetDirectoryName(mcpPath)!)) },
            }));
        pageHost.Children.Add(context.Card(Strings.Tools_Odr,
            odrPath is null ? Strings.Tools_Odr_Missing : L.F(Strings.Tools_Odr_Available, odrPath),
            null));
        if (toolHost is not null)
        {
            var list = new StackPanel { Spacing = 6 };
            void Fill()
            {
                list.Children.Clear();
                if (toolHost.ConfigError is { } error)
                    list.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Error, Message = error });
                var status = toolHost.Status;
                if (status.Count == 0)
                    list.Children.Add(new TextBlock { Text = Strings.Tools_NoneChecked, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
                foreach (var s in status.OrderBy(s => s.Name))
                    list.Children.Add(context.Card(s.DisplayName, s.State switch
                    {
                        Hotline.Core.Tools.McpServerState.Ready => L.F(Strings.Tools_Ready, s.ToolCount),
                        Hotline.Core.Tools.McpServerState.Failed => L.F(Strings.Tools_Failed, s.Error),
                        Hotline.Core.Tools.McpServerState.Disabled => Strings.Tools_Disabled,
                        _ => s.State.ToString(),
                    }, null));
            }
            var check = new Button { Content = Strings.Tools_Check, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); // a server stuck starting can't hold the button forever
                try
                {
                    toolHost.RetryFailedServers();
                    await toolHost.GetToolsAsync(timeout.Token);
                }
                catch (Exception ex) { context.Log.Error("checking MCP servers failed", ex); }
                finally { check.IsEnabled = true; Fill(); }
            };
            pageHost.Children.Add(check);
            pageHost.Children.Add(list);
            Fill();
        }
        BuildToolsGrantsAndSecrets(pageHost);
    }

    private void BuildToolsGrantsAndSecrets(StackPanel pageHost)
    {
        var dataDir = !string.IsNullOrEmpty(mcpPath) ? Path.GetDirectoryName(mcpPath) : Path.GetDirectoryName(context.SettingsFile);
        if (string.IsNullOrEmpty(dataDir) || windowState is not { } state) return;

        BuildGrantsSection(pageHost, state);
        if (!string.IsNullOrEmpty(mcpPath))
            BuildSecretsSection(pageHost, dataDir, state);
    }

    private void BuildGrantsSection(StackPanel pageHost, StateStore state)
    {
        pageHost.Children.Add(new TextBlock
        {
            Text = Strings.Tools_GrantsTitle,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 4),
        });
        var status = new InfoBar { IsOpen = false, IsClosable = true, Severity = InfoBarSeverity.Error };
        var list = new StackPanel { Spacing = 6 };

        void Fill()
        {
            list.Children.Clear();
            var grants = state.GetGrants()
                .OrderBy(g => g.Server, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.Tool, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (grants.Count == 0)
            {
                list.Children.Add(new TextBlock { Text = Strings.Tools_GrantsEmpty, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
                return;
            }
            foreach (var grant in grants)
            {
                var revoke = new Button { Content = Strings.Tools_Revoke };
                revoke.Click += (_, _) =>
                {
                    if (!state.RevokeGrant(grant.Server, grant.Tool, grant.Launch))
                    {
                        status.Message = Strings.Tools_RevokeFailed;
                        status.IsOpen = true;
                        return;
                    }
                    status.IsOpen = false;
                    Fill();
                };
                var shortLaunch = grant.Launch.Length > 8 ? grant.Launch[..8] : grant.Launch;
                list.Children.Add(context.Card($"{grant.Server}/{grant.Tool}", L.F(Strings.Tools_GrantDesc, grant.Server, grant.Tool, shortLaunch), revoke));
            }
        }

        pageHost.Children.Add(status);
        pageHost.Children.Add(list);
        Fill();
    }

    private void BuildSecretsSection(StackPanel pageHost, string dataDir, StateStore state)
    {
        pageHost.Children.Add(new TextBlock
        {
            Text = Strings.Tools_SecretsTitle,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 4),
        });
        var feedback = new InfoBar { IsOpen = false, IsClosable = true };
        var list = new StackPanel { Spacing = 6 };

        void Fill()
        {
            list.Children.Clear();
            var config = McpConfig.Load(mcpPath);
            if (config.Error is not null) return;
            var entries = McpSecrets.FindPlaintextEnv(config);
            if (entries.Count == 0)
            {
                list.Children.Add(new TextBlock { Text = Strings.Tools_SecretsEmpty, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
                return;
            }
            foreach (var entry in entries)
            {
                var move = new Button { Content = Strings.Tools_MoveToLocker };
                move.Click += async (_, _) =>
                {
                    var name = await AskSecretNameAsync(entry);
                    if (name is null) return;
                    var result = McpSecrets.MoveToLocker(dataDir, entry.Server, entry.EnvKey, name, context.Secrets, state);
                    if (!result.Succeeded)
                    {
                        feedback.Severity = result.Status == McpMoveStatus.ChangedNothingMoved ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
                        feedback.Message = result.Error ?? Strings.Tools_MoveToLockerFailed;
                        feedback.IsOpen = true;
                        Fill();
                        return;
                    }
                    feedback.Severity = InfoBarSeverity.Success;
                    feedback.Message = L.F(Strings.Tools_MovedToLocker, entry.Server, entry.EnvKey);
                    feedback.IsOpen = true;
                    Fill();
                };
                list.Children.Add(context.Card($"{entry.Server} › {entry.EnvKey}", L.F(Strings.Tools_EnvPlaintextDesc, entry.Server, entry.EnvKey), move));
            }
        }

        pageHost.Children.Add(feedback);
        pageHost.Children.Add(list);
        Fill();
    }

    private async Task<string?> AskSecretNameAsync(McpPlaintextEnvEntry entry)
    {
        var nameBox = new TextBox { Header = Strings.Tools_SecretName, Text = entry.SuggestedSecretName };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, FontSize = 12 };
        var dialog = new ContentDialog
        {
            Title = Strings.Tools_MoveToLockerTitle,
            PrimaryButtonText = Strings.Tools_MoveToLockerConfirm,
            CloseButtonText = Strings.Common_Cancel,
            DefaultButton = ContentDialogButton.Close,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = L.F(Strings.Tools_MoveToLockerBody, entry.Server, entry.EnvKey), TextWrapping = TextWrapping.Wrap },
                    nameBox,
                    hint,
                },
            },
        };

        void Validate()
        {
            var candidate = nameBox.Text.Trim();
            if (!McpSecrets.IsValidSecretName(candidate))
            {
                dialog.IsPrimaryButtonEnabled = false;
                hint.Text = Strings.Tools_SecretNameInvalid;
                hint.Visibility = Visibility.Visible;
                return;
            }
            dialog.IsPrimaryButtonEnabled = true;
            var exists = false;
            try { exists = context.Secrets.Get(McpSecrets.LockerKey(candidate)) is not null; } catch (Exception) { /* treat unreadable check cleanly */ }
            hint.Text = exists ? Strings.Tools_SecretOverwriteWarn : "";
            hint.Visibility = exists ? Visibility.Visible : Visibility.Collapsed;
        }

        nameBox.TextChanged += (_, _) => Validate();
        Validate();
        return await context.ShowDialogAsync(dialog) == ContentDialogResult.Primary ? nameBox.Text.Trim() : null;
    }
}
