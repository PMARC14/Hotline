using Hotline.App.Chat;
using Hotline.Core.Chat;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;

namespace Hotline.App.Settings;

/// <summary>Exports and imports settings packages.</summary>
internal sealed class BackupPage(SettingsPageContext context, StateStore? state)
{
    private string? _importPath;

    internal void Build(StackPanel pageHost)
    {
        pageHost.Children.Add(new TextBlock { Text = Strings.Backup_Intro, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 8) });
        var status = new StackPanel { Spacing = 8 }; // the result InfoBars go here, under both cards

        // ---- export ----
        var boxes = new Dictionary<SettingsCategory, CheckBox>();
        var export = new Button { Content = Strings.Backup_ExportButton };
        AutomationProperties.SetAutomationId(export, "backup-export");
        void Refresh() => export.IsEnabled = boxes.Values.Any(b => b.IsChecked == true);
        var list = new StackPanel { Spacing = 4 };
        foreach (var category in SettingsPackage.All)
        {
            var box = new CheckBox { Content = SettingsPackage.Name(category), IsChecked = true };
            AutomationProperties.SetAutomationId(box, "backup-export-" + category.ToString().ToLowerInvariant());
            box.Checked += (_, _) => Refresh();
            box.Unchecked += (_, _) => Refresh();
            boxes[category] = box;
            list.Children.Add(box);
            var note = category switch { SettingsCategory.Mcp => Strings.Backup_McpWarn, SettingsCategory.Connections => Strings.Backup_ConnNote, _ => null };
            if (note is not null)
                list.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7, Margin = new Thickness(28, 0, 0, 4) });
        }
        Button SetAll(string text, bool on)
        {
            var b = new Button { Content = text };
            b.Click += (_, _) => { foreach (var box in boxes.Values) box.IsChecked = on; };
            return b;
        }
        export.Click += async (_, _) =>
        {
            var chosen = boxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key).ToList();
            try
            {
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = Path.GetFileNameWithoutExtension(SettingsPackage.FileName(DateTimeOffset.Now)) };
                picker.FileTypeChoices.Add(Strings.Backup_ExportPickerType, [".zip"]);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, context.WindowHandle);
                if (await picker.PickSaveFileAsync() is not { } file) return;
                export.IsEnabled = false;
                var data = context.DataDirectory;
                var result = await Task.Run(() =>
                {
                    // Written beside the target and moved over it when complete: a failure half way never destroys an earlier backup.
                    // A name of its own (CreateNew): an unrelated "<name>.tmp" beside it is never truncated or deleted.
                    var temp = $"{file.Path}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        ExportResult written;
                        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            written = SettingsPackage.Export(data, chosen, stream);
                        File.Move(temp, file.Path, overwrite: true);
                        return written;
                    }
                    finally
                    {
                        try { File.Delete(temp); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                });
                context.Log.Info($"settings exported: {result.FileCount} files, {result.Skipped.Count} left out");
                foreach (var s in result.Skipped.Take(20)) context.Log.Info($"export left out {SettingsPackage.LogName(s.Path)}: {s.Reason}");
                var exported = result.Skipped.Count == 0
                    ? L.F(Strings.Backup_Exported, file.Path, result.FileCount)
                    : L.F(Strings.Backup_ExportedSkipped, file.Path, result.FileCount, result.Skipped.Count);
                if (result.Skipped.Count > 0)
                    exported += "\n" + string.Join("\n", result.Skipped.Take(5).Select(s => L.F(Strings.Backup_ImportSkipped, SettingsPackage.LogName(s.Path) + " - " + s.Text)));
                if (result.PlaintextEnv.Count > 0)
                    exported += "\n" + L.F(Strings.Backup_PlaintextEnv, string.Join(", ", result.PlaintextEnv.Select(e => $"{e.Server}/{e.EnvKey}")));
                ShowStatus(status, result.Skipped.Count == 0 && result.PlaintextEnv.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, exported);
            }
            catch (Exception ex)
            {
                // A handler of its own: nothing may escape an async event handler.
                context.Log.Error("settings export failed", ex);
                ShowStatus(status, InfoBarSeverity.Error, L.F(Strings.Backup_ExportFailed, ex.Message));
            }
            finally { Refresh(); }
        };
        pageHost.Children.Add(new Border
        {
            Style = context.CardStyle,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Strings.Backup_Export_Title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    new TextBlock { Text = Strings.Backup_Export_Desc, Opacity = 0.7 },
                    list,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { SetAll(Strings.Backup_SelectAll, true), SetAll(Strings.Backup_SelectNone, false), export } },
                },
            },
        });

        // ---- import ----
        var contents = new StackPanel { Spacing = 4 };
        var choose = new Button { Content = Strings.Backup_Choose };
        AutomationProperties.SetAutomationId(choose, "backup-import-choose");
        var run = new Button { Content = Strings.Backup_ImportButton, IsEnabled = false, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(run, "backup-import-run");
        var importBoxes = new Dictionary<SettingsCategory, CheckBox>();
        void RefreshImport() => run.IsEnabled = _importPath is not null && importBoxes.Values.Any(b => b.IsChecked == true);

        choose.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileOpenPicker { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add(".zip");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, context.WindowHandle);
                if (await picker.PickSingleFileAsync() is not { } file) return;
                // The previous package goes first: if reading this one fails, the old one must not stay importable.
                contents.Children.Clear();
                importBoxes.Clear();
                _importPath = null;
                run.Visibility = Visibility.Collapsed;
                RefreshImport();
                var info = await Task.Run(() =>
                {
                    using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return SettingsPackage.Inspect(stream);
                });
                if (!info.IsValid)
                {
                    ShowStatus(status, InfoBarSeverity.Error, L.F(Strings.Backup_PackageInvalid, string.Join(" ", info.Problems.Take(3))));
                    return;
                }
                if (info.Counts.Count == 0)
                {
                    ShowStatus(status, InfoBarSeverity.Informational, Strings.Backup_PackageEmpty);
                    return;
                }
                _importPath = file.Path;
                contents.Children.Add(new TextBlock
                {
                    Text = L.F(Strings.Backup_PackageInfo, info.Created?.ToLocalTime().ToString("g") ?? "?", info.AppVersion ?? "?"),
                    Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
                });
                foreach (var category in SettingsPackage.All.Where(info.Counts.ContainsKey))
                {
                    var box = new CheckBox { Content = L.F(Strings.Backup_PackageCount, SettingsPackage.Name(category), info.Counts[category]), IsChecked = true };
                    AutomationProperties.SetAutomationId(box, "backup-import-" + category.ToString().ToLowerInvariant());
                    box.Checked += (_, _) => RefreshImport();
                    box.Unchecked += (_, _) => RefreshImport();
                    importBoxes[category] = box;
                    contents.Children.Add(box);
                }
                run.Visibility = Visibility.Visible;
                RefreshImport();
            }
            catch (Exception ex)
            {
                context.Log.Error("reading a settings package failed", ex);
                ShowStatus(status, InfoBarSeverity.Error, L.F(Strings.Backup_PackageInvalid, ex.Message));
            }
        };
        run.Click += async (_, _) =>
        {
            if (_importPath is not { } path) return;
            var chosen = importBoxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key).ToList();
            run.IsEnabled = false;
            try
            {
                var data = context.DataDirectory;
                var plan = await Task.Run(() =>
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return SettingsPackage.PrepareImport(data, stream, chosen, context.Secrets);
                });
                if (plan.RequiresExecutionConfirmation && !await ConfirmExecutionImportAsync(plan.ExecutionReview)) return;
                // The file watcher must not replay pending or queued automatic edits over files the import is still writing.
                context.Settings.BeginImport();
                var (result, needKeys, needSecrets) = await Task.Run(() =>
                {
                    var r = SettingsPackage.Import(plan, Path.Combine(data, SettingsReset.BackupsFolder),
                        executionConfirmed: plan.RequiresExecutionConfirmation, state: state);
                    return (r, r.Error is null ? SettingsPackage.ConnectionsNeedingKey(data, r, context.Secrets) : [],
                        r.Written.Contains("mcp.json") ? SettingsPackage.ServersNeedingSecrets(plan, context.Secrets) : []);
                });
                context.Log.Info($"settings imported: {result.Written.Count} files, {result.Skipped.Count} skipped" + (result.Error is null ? "" : ", refused"));
                foreach (var s in result.Skipped.Take(20)) context.Log.Info($"import skipped: {s.Reason}");
                if (result.Error is { } error)
                {
                    ShowStatus(status, InfoBarSeverity.Error, L.F(Strings.Backup_ImportFailed, error));
                    return;
                }
                // Edits a failed save left pending must not be replayed over the imported settings by the watcher's reload.
                if (result.Written.Any(f => f.Equals(SettingsStore.FileName, StringComparison.OrdinalIgnoreCase)
                        || f.StartsWith(SettingsStore.ConnectionsFolder + "/", StringComparison.OrdinalIgnoreCase)))
                    context.Settings.TakeImported();
                var lines = new List<string> { L.F(Strings.Backup_ImportDone, result.Written.Count, result.Skipped.Count) };
                lines.AddRange(result.Skipped.Take(5).Select(s => L.F(Strings.Backup_ImportSkipped, SettingsPackage.LogName(s.Path) + " - " + s.Text)));
                if (result.BackupFolder is { } backup) lines.Add(L.F(Strings.Backup_ImportBackupAt, backup));
                if (needKeys.Count > 0) lines.Add(L.F(Strings.Backup_NeedKeys, string.Join(", ", needKeys)));
                if (needSecrets.Count > 0) lines.Add(L.F(Strings.Backup_MissingSecrets, string.Join(", ", needSecrets)));
                lines.Add(Strings.Backup_LiveNote);
                var bar = ShowStatus(status, needKeys.Count > 0 || needSecrets.Count > 0 || result.Skipped.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success, string.Join("\n", lines));
                if (result.BackupFolder is { } folder)
                {
                    var open = new Button { Content = Strings.Backup_OpenBackup };
                    open.Click += (_, _) => CliRunner.OpenFolder(folder);
                    bar.ActionButton = open;
                }
            }
            catch (Exception ex)
            {
                context.Log.Error("settings import failed", ex);
                ShowStatus(status, InfoBarSeverity.Error, L.F(Strings.Backup_ImportFailed, ex.Message));
            }
            finally
            {
                // Resumes reloads unless TakeImported already did; the reload restarts backends, so it is guarded like the watcher's.
                try { context.Settings.EndImport(); }
                catch (Exception ex) { context.Log.Error("reloading settings after import failed", ex); }
                RefreshImport();
            }
        };
        pageHost.Children.Add(new Border
        {
            Style = context.CardStyle,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Strings.Backup_Import_Title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    new TextBlock { Text = Strings.Backup_Import_Desc, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Strings.Backup_ConnNote, Opacity = 0.7, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                    choose, contents, run,
                },
            },
        });
        pageHost.Children.Add(status);
        Refresh();
    }

    /// <summary>
    /// Asks the user to review and confirm any executable programs or tool permissions in the backup before writing.
    /// Cancel is the default; review text is selectable and never logged.
    /// </summary>
    private async Task<bool> ConfirmExecutionImportAsync(string review)
    {
        var content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Strings.Backup_ExecutionBody, TextWrapping = TextWrapping.Wrap },
                    new ScrollViewer
                    {
                        MaxHeight = 320,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new TextBlock
                        {
                            Text = review,
                            IsTextSelectionEnabled = true,
                            TextWrapping = TextWrapping.Wrap,
                            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
                        },
                    },
                },
            };
        return await context.ConfirmAsync(Strings.Backup_ExecutionTitle, content, Strings.Backup_ImportButton);
    }

    /// <summary>Replaces the status area's content with one InfoBar.</summary>
    private static InfoBar ShowStatus(StackPanel host, InfoBarSeverity severity, string message)
    {
        var bar = new InfoBar { IsOpen = true, IsClosable = true, Severity = severity, Message = message };
        host.Children.Clear();
        host.Children.Add(bar);
        return bar;
    }
}
