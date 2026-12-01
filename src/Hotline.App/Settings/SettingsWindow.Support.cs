using Hotline.App.Chat;
using System.Runtime.InteropServices;
using Hotline.Core.Diagnostics;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Hotline.App.Settings;

/// <summary>Settings › Advanced › Support bundle: a zip for a bug report (SupportBundle says what it holds and never holds).</summary>
public sealed partial class SettingsWindow
{
    private Button SupportBundleButton()
    {
        var create = new Button { Content = Strings.Advanced_SupportCreate };
        create.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = Path.GetFileNameWithoutExtension(SupportBundle.FileName(DateTimeOffset.Now)),
                };
                picker.FileTypeChoices.Add(Strings.Advanced_SupportPickerType, [".zip"]);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await picker.PickSaveFileAsync() is not { } file || _closed) return;
                create.IsEnabled = false;
                // The report is made here: the settings change in place on this thread, never while the zip is written.
                var report = SupportBundle.Report(SupportFacts(), _settings.Current);
                var log = Path.Combine(_logsDir, "hotline.log");
                await Task.Run(() =>
                {
                    // Written beside the target and moved over it when complete (as the settings export does).
                    var temp = $"{file.Path}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            SupportBundle.Write(stream, log, report, SupportBundle.Identity.Current);
                        File.Move(temp, file.Path, overwrite: true);
                    }
                    finally
                    {
                        try { File.Delete(temp); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                });
                _log.Info("support bundle created");
                if (_closed || _currentPage != "Advanced") return; // the window or page changed meanwhile
                var folder = Path.GetDirectoryName(file.Path)!;
                var done = Banner(L.F(Strings.Advanced_SupportSaved, file.Name), InfoBarSeverity.Success, announce: true);
                var open = new Button { Content = Strings.Common_OpenFolder };
                open.Click += (_, _) => CliRunner.OpenFolder(folder);
                done.ActionButton = open;
            }
            catch (Exception ex) // an async event handler: nothing may escape
            {
                _log.Error("support bundle failed", ex);
                if (!_closed && _currentPage == "Advanced") Banner(L.F(Strings.Advanced_SupportFailed, ex.Message), InfoBarSeverity.Error, announce: true);
            }
            finally { create.IsEnabled = true; }
        };
        return create;
    }

    private SupportBundle.Facts SupportFacts()
    {
        string version;
        var packaged = true;
        try
        {
            var v = Windows.ApplicationModel.Package.Current.Id.Version;
            version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
        }
        catch (InvalidOperationException) { version = "dev build"; packaged = false; }
        var problems = new List<string>();
        if (_settings.FileError is { } fileError) problems.Add(fileError);
        problems.AddRange(_settings.Problems);
        string toolbar;
        try
        {
            var load = new ToolbarSession(ToolbarPath, state: _state).Load;
            var model = load.Model;
            var placed = Enum.GetValues<Quadrant>().Sum(q => model.Items(q).Count);
            toolbar = $"{placed} items placed, {model.Menu.Count} in the menu, {model.Buttons.Count} custom buttons, {model.Warnings.Count} warnings"
                + (load.Error is null ? "" : ", toolbar.json unreadable");
            problems.AddRange(model.Warnings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { toolbar = "unreadable"; }
        return new SupportBundle.Facts(version, $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            RuntimeInformation.FrameworkDescription, packaged, problems, toolbar);
    }
}
