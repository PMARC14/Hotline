using Hotline.App.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.State;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.Storage.Pickers;

namespace Hotline.App.Settings;

internal sealed class SupportBundleControl(SettingsPageContext context, string logsDir, StateStore? state)
{
    internal Button Create()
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
                WinRT.Interop.InitializeWithWindow.Initialize(picker, context.WindowHandle);
                if (await picker.PickSaveFileAsync() is not { } file || context.IsClosed) return;
                create.IsEnabled = false;
                // The report is made here: the settings change in place on this thread, never while the zip is written.
                var report = SupportBundle.Report(SupportFacts(), context.Settings.Current);
                var log = Path.Combine(logsDir, "hotline.log");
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
                context.Log.Info("support bundle created");
                if (!context.IsCurrentPage("Advanced")) return; // the window or page changed meanwhile
                var folder = Path.GetDirectoryName(file.Path)!;
                var done = context.Banner(L.F(Strings.Advanced_SupportSaved, file.Name), InfoBarSeverity.Success, announce: true);
                var open = new Button { Content = Strings.Common_OpenFolder };
                open.Click += (_, _) => CliRunner.OpenFolder(folder);
                done.ActionButton = open;
            }
            catch (Exception ex) // an async event handler: nothing may escape
            {
                context.Log.Error("support bundle failed", ex);
                if (context.IsCurrentPage("Advanced")) context.Banner(L.F(Strings.Advanced_SupportFailed, ex.Message), InfoBarSeverity.Error, announce: true);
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
        if (context.Settings.FileError is { } fileError) problems.Add(fileError);
        problems.AddRange(context.Settings.Problems);
        string toolbar;
        try
        {
            var load = new ToolbarSession(context.ToolbarPath, state: state).Load;
            var model = load.Model;
            var placed = Enum.GetValues<Quadrant>().Sum(q => model.Items(q).Count);
            toolbar = $"{placed} items placed, {model.Menu.Count} in the menu, {model.Buttons.Count} custom buttons, {model.Warnings.Count} warnings"
                + (load.Error is null ? "" : ", toolbar.json unreadable");
            problems.AddRange(model.Warnings.Select(w => w.LogText)); // code and English, whatever the interface language
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { toolbar = "unreadable"; }
        return new SupportBundle.Facts(version, $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            RuntimeInformation.FrameworkDescription, packaged, problems, toolbar);
    }
}
