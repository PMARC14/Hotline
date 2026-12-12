using Hotline.App.Chat;
using Hotline.Core.Backends;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hotline.App.Settings;

internal sealed class ConnectionPermissions(SettingsPageContext context, ConnectionCommands commands)
{
    /// <summary>
    /// agy runs in the background, where any tool call that would ask for permission is denied. Its allow/deny rules
    /// (in agy's own settings.json) decide what works; "approve everything" skips all checks and is dangerous.
    /// </summary>
    internal void AddAgyPermissions(StackPanel host, ConnectionProfile p)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var agySettings = Hotline.Core.Backends.Agy.AgyPermissions.SettingsPath(home);
        string Summary()
        {
            string? json;
            try { json = File.Exists(agySettings) ? File.ReadAllText(agySettings) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Strings.Agy_ReadFailed; }
            return L.F(Strings.Agy_Summary, Hotline.Core.Backends.Agy.AgyPermissions.Rules(json, "allow").Count,
                Hotline.Core.Backends.Agy.AgyPermissions.Rules(json, "deny").Count);
        }
        var summary = new TextBlock { Text = Summary() }; // the card's description (styled by context.CardWithStatus)
        var addReadOnly = new Button { Content = Strings.Agy_AllowReadOnly };
        ToolTipService.SetToolTip(addReadOnly, Strings.Agy_AllowReadOnly_Tip);
        addReadOnly.Click += async (_, _) =>
        {
            try
            {
                var rules = new ScrollViewer
                {
                    MaxHeight = 320,
                    Content = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = L.F(Strings.Agy_AllowBody, agySettings,
                            string.Join("\n", Hotline.Core.Backends.Agy.AgyPermissions.ReadOnlyCommandRules),
                            string.Join("\n", Hotline.Core.Backends.Agy.AgyPermissions.DenyRules)),
                    },
                };
                if (!await context.ConfirmAsync(Strings.Agy_AllowTitle, rules, Strings.Agy_AddRules)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(agySettings)!);
                var json = File.Exists(agySettings) ? File.ReadAllText(agySettings) : null;
                var updated = Hotline.Core.Backends.Agy.AgyPermissions.AddRules(json,
                    Hotline.Core.Backends.Agy.AgyPermissions.ReadOnlyCommandRules, Hotline.Core.Backends.Agy.AgyPermissions.DenyRules);
                var root = Path.GetDirectoryName(agySettings)!;
                var backup = new Hotline.Core.Files.BackupSet(root, Hotline.Core.Files.BackupReason.Save);
                var written = new Hotline.Core.Files.SafeFile().Replace(agySettings, System.Text.Encoding.UTF8.GetBytes(updated), backup, 1);
                if (written is not (Hotline.Core.Files.SafeFileResult.Written or Hotline.Core.Files.SafeFileResult.Unchanged))
                    throw new IOException(L.F(Strings.Settings_ProblemWriteFailed, Path.GetFileName(agySettings), written));
                summary.Text = Summary();
                await commands.InvalidateAsync(p.Id);
            }
            catch (Exception ex) { context.Fail("editing agy permissions failed", ex); summary.Text = L.F(Strings.Agy_EditFailed, ex.Message); }
        };
        var open = new Button { Content = Strings.Agy_EditRules };
        open.Click += (_, _) => { if (File.Exists(agySettings)) CliRunner.OpenInEditor(agySettings); else CliRunner.OpenFolder(Path.GetDirectoryName(agySettings)!); };
        // Like every other card: title and the rules summary on the left, the actions on the right.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { addReadOnly, open } };
        host.Children.Add(context.CardWithStatus(Strings.Agy_Permissions, summary, buttons));
    }

    /// <summary>
    /// ⚠ Approve everything (every CLI, inherit mode only): skips the CLI's permission checks (agy/Claude Code
    /// --dangerously-skip-permissions, Codex --dangerously-bypass-approvals-and-sandbox). Turning it on asks first.
    /// </summary>
    internal void AddApproveAll(StackPanel host, ConnectionProfile p, Func<Action<ConnectionProfile>, Task> save)
    {
        var cliName = ConnectionTypes.Of(p.Type).DisplayName;
        var approveAll = new ToggleSwitch { IsOn = p.ApproveAllTools, OnContent = "", OffContent = "", MinWidth = 0, IsEnabled = p.Tools == ToolMode.Inherit };
        var reverting = false;
        approveAll.Toggled += async (_, _) =>
        {
            if (reverting) { reverting = false; return; }
            try
            {
                if (approveAll.IsOn)
                {
                    if (!await context.ConfirmAsync(Strings.Agy_ApproveAllTitle, L.F(Strings.Conn_ApproveAllBody, cliName), Strings.Agy_ApproveAllConfirm))
                    { reverting = true; approveAll.IsOn = false; return; }
                }
                await save(x => x.ApproveAllTools = approveAll.IsOn);
            }
            catch (Exception ex) { context.Fail("changing approve-everything failed", ex); }
        };
        host.Children.Add(context.Card(Strings.Agy_ApproveAll, L.F(Strings.Conn_ApproveAll_Desc, cliName), approveAll));
    }
}
