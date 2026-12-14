using Hotline.App.Chat;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Hotline.App.Settings;

internal sealed class WindowPage(SettingsPageContext context, SettingsSchemaCards schema, StateStore? state, Func<double>? barRoom)
{
    /// <summary>At most this many of toolbar.json's problems are listed in the page's InfoBar (then "(and N more)").</summary>
    private const int MaxToolbarProblemLines = 10;


    internal void Build(StackPanel pageHost)
    {
        schema.AddTo(pageHost, SettingsPage.Window);
        BuildToolbarSection(pageHost);
    }

    /// <summary>
    /// Window › Button rows: the quadrant editor (<see cref="ToolbarQuadrantEditor"/>) on toolbar.json, read anew each time
    /// the page is shown (an edit made in the file while the page is open shows on the next visit; the bar itself follows
    /// the file at once). An unreadable file gets only the error and Reset, so nothing overwrites it by accident; the fixes
    /// Resolve made to a readable one are listed.
    /// </summary>
    private void BuildToolbarSection(StackPanel pageHost)
    {
        pageHost.Children.Add(new TextBlock
        {
            Text = Strings.Bar_RowsTitle, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 16, 0, 4),
        });
        var session = new ToolbarSession(context.ToolbarPath, state: state);
        if (session.Error is { } error)
        {
            pageHost.Children.Add(context.Card(Strings.Bar_FileError, L.F(Strings.Bar_FileError_Desc, error), ResetToolbarButton()));
            return;
        }
        var warnings = session.Model.ResolveShortcuts().Warnings;
        if (warnings.Count > 0)
            pageHost.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                Message = Strings.Bar_Warnings + "\n" + string.Join("\n", warnings.Take(MaxToolbarProblemLines).Select(w => w.Text()))
                    + (warnings.Count > MaxToolbarProblemLines
                        ? "\n" + L.F(Strings.Settings_AndMore, warnings.Count - MaxToolbarProblemLines) : ""),
            });
        var actions = new QuickActions(Path.Combine(context.DataDirectory, "actions"));
        // The session notes the file as this page read or last saved it: an edit made while the page is open is never overwritten.
        pageHost.Children.Add(new ToolbarQuadrantEditor(session, () => [.. actions.List().Select(a => a.Name)], context.ShowDialogAsync,
            context.CardStyle, context.Log, () => context.RefreshPage(), barRoom)); // unreadable now: the page shows the error and Reset
        pageHost.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { ResetToolbarButton() } });
    }

    private Button ResetToolbarButton()
    {
        var reset = new Button { Content = Strings.Bar_Reset };
        reset.Click += (_, _) =>
        {
            try
            {
                var result = new ToolbarSession(context.ToolbarPath, state: state).ResetLayout();
                if (result.Error is { } problem) throw new IOException(problem);
                context.RefreshPage(); // only on success: a rebuilt page would hide the error
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { context.Fail("saving toolbar.json failed", ex); }
        };
        return reset;
    }
}
