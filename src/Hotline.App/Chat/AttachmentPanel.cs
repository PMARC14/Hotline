using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Hotline.App.Capture;
using Hotline.WindowsInterop;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Plugins;
using Hotline.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace Hotline.App.Chat;

/// <summary>
/// What will be sent with the next message: the tray of attachments and its chips, and every way something gets
/// there — files, paste, drag and drop, screen captures, the selection from the app you came from — plus the OCR
/// step that turns images into text for models that can't see them.
/// </summary>
internal sealed class AttachmentPanel(PopupWindow popup, AttachmentTray tray, HotlineSettings settings, NoticeArea notices,
    AttachmentVisuals visuals, PanelTheme theme, UiTasks tasks, FileLog log, PluginSession plugins, Func<long> destinationVersion)
{
    private static readonly AttachmentLimits Limits = new();
    private static readonly PdfPageRenderer PdfRenderer = new();
    private bool _regionCaptureOpen;
    private bool _ocrMissingNoted;
    private CancellationTokenSource _draftPluginRequests = new();

    public IReadOnlyList<Attachment> Items => tray.Items;

    public void CancelPendingFiles() => tray.CancelPendingIntake();

    public void Initialize()
    {
        popup.Input.Paste += Input_Paste;
        popup.Root.DragOver += Root_DragOver;
        popup.Root.Drop += Root_Drop;
        popup.AttachFilesItem.Click += (_, _) => tasks.Run("pick files", PickFilesAsync);
        _ = new FlyoutHold(popup, popup.AttachMenu);
        popup.Hiding += EndPluginRequests;
        popup.AppWindow.Changed += (_, _) => { if (!popup.IsOnScreen) EndPluginRequests(); };
        var menuVersion = 0;
        popup.AttachMenu.Closed += (_, _) => menuVersion++;
        popup.AttachMenu.Opening += (_, _) =>
        {
            var menu = popup.AttachPluginItem;
            menu.Items.Clear();
            menu.Visibility = Visibility.Collapsed;
            var version = ++menuVersion;
            tasks.Run("list text plugins", async () =>
            {
                await plugins.DiscoverAsync(CancellationToken.None);
                if (version != menuVersion || !popup.IsOnScreen) return;
                foreach (var plugin in plugins.TextChoices())
                {
                    var item = new MenuFlyoutItem { Text = plugin.Manifest!.Name };
                    item.Click += (_, _) => RequestPluginText(plugin.Id);
                    menu.Items.Add(item);
                }
                menu.Visibility = menu.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        };
        popup.CaptureWindowItem.Click += (_, _) => tasks.Run("capture window", () => CaptureAsync(window: true));
        popup.CaptureScreenItem.Click += (_, _) => tasks.Run("capture screen", () => CaptureAsync(window: false));
        popup.CaptureRegionItem.Click += (_, _) => tasks.Run("capture region", CaptureRegionAsync);
        popup.CaptureRegionButton.Click += (_, _) => tasks.Run("capture region", CaptureRegionAsync);
        popup.CaptureWindowButton.Click += (_, _) => tasks.Run("capture window", () => CaptureAsync(window: true));
        popup.CaptureScreenButton.Click += (_, _) => tasks.Run("capture screen", () => CaptureAsync(window: false));
        popup.CaptureRequested += window => tasks.Run("capture", () => CaptureAsync(window));
        popup.RegionCaptureRequested += () => tasks.Run("capture region", CaptureRegionAsync);
    }

    /// <summary>Everything in the tray, which is then empty.</summary>
    public IReadOnlyList<Attachment> TakeAll()
    {
        EndPluginRequests();
        var all = tray.TakeAll();
        Refresh();
        return all;
    }

    // ---- sources ------------------------------------------------------------------------------

    public void RequestPluginText(string id) => tasks.Run("attach plugin text", async () =>
    {
        if (!popup.IsOnScreen) return;
        var destination = destinationVersion();
        var ct = _draftPluginRequests.Token;
        PluginTextResult? result;
        try { result = await plugins.RequestTextAsync(id, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        if (ct.IsCancellationRequested || !popup.IsOnScreen || destination != destinationVersion() || result is null ||
            (result.Plugin is { } plugin && !plugins.IsCurrent(plugin))) return;
        if (result.Answer is TextAnswer.Success text)
            Add(text.ToAttachment());
        else if (PluginSession.TextNotice(id, result.Answer) is { } notice)
            notices.Show(notice, InfoBarSeverity.Warning);
    });

    private async Task PickFilesAsync()
    {
        var intakeToken = tray.IntakeToken;
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*"); // Includes Office documents and files identified by content type alone.
        WinRT.Interop.InitializeWithWindow.Initialize(picker, popup.Hwnd);
        IReadOnlyList<StorageFile> files = [];
        using (popup.Modal())
        {
            popup.HideForDialog(); // the normal Windows dialog, not one boxed in by the small always-on-top panel
            try { files = await picker.PickMultipleFilesAsync(); }
            finally { popup.ShowPopup(readSelection: false); } // back from the dialog: never copy from whatever had focus
            await AddFilesAsync(files, intakeToken);
        }
    }

    private async Task CaptureAsync(bool window)
    {
        var intakeToken = tray.IntakeToken;
        var target = popup.RevalidateCaptureTarget();
        var usedWindow = false;
        var png = await popup.WithHiddenAsync(async () =>
        {
            target = popup.RevalidateCaptureTarget(target);
            Hotline.Core.Windowing.RectI w = default;
            usedWindow = window && ScreenCapture.TryGetWindowRect(target, out w);
            var rect = usedWindow ? w
                : PopupWindow.ValidMonitor(popup.UserMonitor) is { } opened ? ScreenCapture.MonitorRectOf(opened.Monitor) // opened from that monitor's desktop/taskbar
                : ScreenCapture.MonitorRect(target != 0 ? target : popup.Hwnd);
            var bgra = ScreenCapture.GrabBgra(rect);
            return await ImageProcessor.EncodeBgraPngAsync(bgra, rect.Width, rect.Height, settings.Chat.MaxImagePixels);
        });
        if (window && !usedWindow)
            notices.Show(Strings.Attach_WindowGone, InfoBarSeverity.Informational);
        var name = usedWindow ? $"window-{DateTime.Now:HHmmss}.png" : $"screen-{DateTime.Now:HHmmss}.png";
        Add(AttachmentFactory.FromBytes(name, "image/png", png, Limits), intakeToken);
    }

    /// <summary>Region capture: freeze the monitor under the mouse, let the user drag a rectangle, attach it.</summary>
    private async Task CaptureRegionAsync()
    {
        if (_regionCaptureOpen) return; // one picker at a time (e.g. the key pressed again while it's up)
        _regionCaptureOpen = true;
        var intakeToken = tray.IntakeToken;
        try
        {
            var png = await popup.WithHiddenAsync(async () =>
            {
                var monitor = ScreenCapture.CursorMonitorRect();
                var bgra = ScreenCapture.GrabBgra(monitor);
                // The picker makes alpha opaque in place; EncodeBgraPngAsync ignores alpha.
                var picker = new RegionSelectWindow(bgra, monitor);
                if (await picker.SelectAsync() is not { } r) return null;
                var crop = Hotline.Core.Windowing.RegionMath.CropBgra(bgra, monitor.Width, monitor.Height, r);
                return await ImageProcessor.EncodeBgraPngAsync(crop, r.Width, r.Height, settings.Chat.MaxImagePixels);
            });
            if (png is not null) Add(AttachmentFactory.FromBytes($"region-{DateTime.Now:HHmmss}.png", "image/png", png, Limits), intakeToken);
        }
        finally { _regionCaptureOpen = false; }
    }

    private void Input_Paste(object sender, TextControlPasteEventArgs e)
    {
        DataPackageView content;
        try { content = Clipboard.GetContent(); }
        catch (Exception ex) { log.Error("clipboard unavailable", ex); return; } // busy clipboard: default paste
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            e.Handled = true;
            var intakeToken = tray.IntakeToken;
            tasks.Run("paste files", async () => await AddStorageItemsAsync(await content.GetStorageItemsAsync(), intakeToken));
        }
        else if (content.Contains(StandardDataFormats.Text))
        {
            return; // text wins (Excel/Office copy text plus a bitmap): normal paste into the box
        }
        else if (content.Contains(StandardDataFormats.Bitmap))
        {
            e.Handled = true;
            var intakeToken = tray.IntakeToken;
            tasks.Run("paste image", async () =>
                await AddBytesAsync($"pasted-{DateTime.Now:HHmmss}.png", "image/png", await BitmapBytesAsync(content), intakeToken));
        }
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Contains(StandardDataFormats.Bitmap)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Attach_DropCaption;
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var intakeToken = tray.IntakeToken;
                await AddStorageItemsAsync(await e.DataView.GetStorageItemsAsync(), intakeToken);
            }
            else if (e.DataView.Contains(StandardDataFormats.Bitmap)) // an image dragged from a browser or viewer, no file
            {
                var intakeToken = tray.IntakeToken;
                await AddBytesAsync($"dropped-{DateTime.Now:HHmmss}.png", "image/png", await BitmapBytesAsync(e.DataView), intakeToken);
            }
        }
        catch (Exception ex) { log.Error("drop failed", ex); notices.Show(L.F(Strings.Attach_DropFailed, ex.Message), InfoBarSeverity.Error); }
        finally { deferral.Complete(); }
    }

    private static async Task<byte[]> BitmapBytesAsync(DataPackageView content)
    {
        var reference = await content.GetBitmapAsync();
        using var stream = await reference.OpenReadAsync();
        AttachmentFactory.RequireBitmapSize(stream.Size);
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    private async Task AddStorageItemsAsync(IReadOnlyList<IStorageItem> items, CancellationToken intakeToken)
    {
        if (intakeToken.IsCancellationRequested) return;
        var folders = items.OfType<StorageFolder>().Select(f => f.Name).ToList();
        if (folders.Count > 0) notices.Show(L.F(Strings.Attach_NoFolders, string.Join(", ", folders)), InfoBarSeverity.Warning);
        await AddFilesAsync(items.OfType<StorageFile>().ToList(), intakeToken);
    }

    private async Task AddFilesAsync(IReadOnlyList<StorageFile> files, CancellationToken intakeToken)
    {
        foreach (var file in files)
        {
            if (intakeToken.IsCancellationRequested) return;
            try
            {
                var size = (await file.GetBasicPropertiesAsync()).Size;
                if (intakeToken.IsCancellationRequested) return;
                var maxInput = AttachmentFactory.MaxInputBytes(file.Name, file.ContentType, Limits);
                if (size > maxInput)
                {
                    notices.Show(L.F(Strings.Attach_TooLarge, file.Name, size / (1024 * 1024), maxInput / (1024 * 1024)), InfoBarSeverity.Warning);
                    continue;
                }
                var buffer = await FileIO.ReadBufferAsync(file);
                if (intakeToken.IsCancellationRequested) return;
                await AddBytesAsync(file.Name, file.ContentType, buffer.ToArray(), intakeToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
            {
                if (intakeToken.IsCancellationRequested) return;
                log.Error("could not read an attached file", ex);
                notices.Show(L.F(Strings.Attach_Unreadable, file.Name), InfoBarSeverity.Warning);
            }
        }
    }

    /// <summary>A file's bytes as an attachment (images are normalized to PNG within the size limit).</summary>
    private async Task AddBytesAsync(string name, string? mime, byte[] data, CancellationToken intakeToken = default)
    {
        if (await CreateFromBytesAsync(name, mime, data, intakeToken) is { } attachment) Add(attachment, intakeToken);
    }

    public async Task<Attachment?> CreateFromBytesAsync(string name, string? mime, byte[] data, CancellationToken intakeToken = default)
    {
        try
        {
            if (OfficeText.Supports(Path.GetExtension(name)))
                return await Task.Run(() => AttachmentFactory.FromBytes(name, mime, data, Limits, intakeToken), intakeToken);
            return AttachmentFactory.IsImage(name, mime)
                ? await AttachmentFactory.FromImageAsync(name, data, Limits,
                    bytes => ImageProcessor.NormalizeAsync(bytes, settings.Chat.MaxImagePixels))
                : AttachmentFactory.FromBytes(name, string.IsNullOrEmpty(mime) ? null : mime, data, Limits);
        }
        catch (OperationCanceledException) when (intakeToken.IsCancellationRequested) { }
        catch (AttachmentRejectedException ex) { if (!intakeToken.IsCancellationRequested) notices.Show(ex.Message, InfoBarSeverity.Warning); }
        catch (Exception ex) when (ex is ArgumentException or COMException)
        {
            if (!intakeToken.IsCancellationRequested) notices.Show(L.F(Strings.Attach_NotImage, name), InfoBarSeverity.Warning);
        }
        return null;
    }

    /// <summary>The selection from the app you came from, as a chip; replaces the previous selection chip.</summary>
    public void AttachSelection(string text, string? app)
    {
        if (SelectionAttachment.Create(text, app) is not { } attachment) return;
        try
        {
            if (!tray.SetSelection(attachment)) return; // the same selection again
        }
        catch (AttachmentRejectedException ex)
        {
            notices.Show(ex.Message, InfoBarSeverity.Warning);
            Refresh();
            return;
        }
        Refresh();
        log.Info($"attachment added: {attachment.Kind} {attachment.Data.Length} bytes");
    }

    public void AttachActionText(Hotline.Core.Activation.AppActionRequest action)
    {
        if (action.Text is not { } text) return;
        if (action.FromWindows) AttachSelection(text, null);
        else if (action.TextAttachment() is { } attachment) Add(attachment);
    }

    public void Consume(IReadOnlyList<Attachment> snapshot)
    {
        EndPluginRequests();
        tray.Consume(snapshot);
        Refresh();
    }

    public void EndPluginRequests()
    {
        var old = _draftPluginRequests;
        _draftPluginRequests = new CancellationTokenSource();
        old.Cancel();
        old.Dispose();
    }

    public bool Add(Attachment attachment, CancellationToken intakeToken = default)
    {
        try { if (!tray.TryAdd(attachment, intakeToken)) return false; }
        catch (AttachmentRejectedException ex) { notices.Show(ex.Message, InfoBarSeverity.Warning); return false; }
        Refresh();
        log.Info($"attachment added: {attachment.Kind} {attachment.Data.Length} bytes");
        return true;
    }

    // ---- chips --------------------------------------------------------------------------------

    public void Refresh()
    {
        popup.ChipsPanel.Children.Clear();
        foreach (var a in tray.Items)
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            chip.Children.Add(a.Kind == AttachmentKind.Image ? visuals.Thumbnail(a.Data, 28) : visuals.FileTile(a.Name, 28));
            chip.Children.Add(new TextBlock { Text = a.Name, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
            var remove = new Button
            {
                Content = new FontIcon { Glyph = Glyphs.Close, FontSize = 10 }, Padding = new Thickness(4), BorderThickness = new Thickness(0),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            ToolTipService.SetToolTip(remove, Strings.Common_Remove);
            AutomationProperties.SetName(remove, L.F(Strings.Attachment_RemoveNamed, a.Name));
            var id = a.Id;
            remove.Click += (_, _) => { tray.Remove(id); Refresh(); };
            chip.Children.Add(remove);
            popup.ChipsPanel.Children.Add(new Border
            {
                Child = chip, Padding = new Thickness(6, 3, 2, 3), CornerRadius = new CornerRadius(8),
                Background = PanelTheme.Brush(theme.Tokens.SurfaceStrong),
            });
        }
        popup.ChipsPanel.Visibility = tray.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- OCR before sending ---------------------------------------------------------------------

    /// <summary>A send's prepared attachments (null stops the send and retains the tray) and the notes to show only if the send
    /// goes ahead ("Sent the first 10 of 37 pages …"). Each preparation has its own, so an abandoned one can't show or clear them.</summary>
    public sealed record PreparedSend(IReadOnlyList<Attachment>? Attachments, IReadOnlyList<string> Notes);

    public void ShowPreparedNotes(PreparedSend prepared)
    {
        foreach (var note in prepared.Notes) notices.Show(note, InfoBarSeverity.Informational);
    }

    /// <summary>Prepare detached attachments from the send snapshot: a PDF's pages for a connection that can't read PDFs, then
    /// screenshot text. <paramref name="ct"/> ends it (new chat, another connection, Stop).</summary>
    public async Task<PreparedSend> PrepareForSendAsync(IReadOnlyList<Attachment> snapshot, BackendCapabilities? capabilities, CancellationToken ct)
    {
        var notes = new List<string>();
        return new PreparedSend(await PrepareCoreAsync(snapshot, capabilities, notes, ct), notes);
    }

    private async Task<IReadOnlyList<Attachment>?> PrepareCoreAsync(IReadOnlyList<Attachment> snapshot, BackendCapabilities? capabilities,
        List<string> notes, CancellationToken ct)
    {
        var takesImages = DraftPolicy.TakesImages(capabilities);
        // Unchanged for a connection that reads PDFs; a retry's old pages are dropped when none can be made now.
        var pdf = await PdfPagePlan.PrepareAsync(snapshot, capabilities, settings.Chat.Ocr, PdfRenderer,
            () => OcrReader.TryCreateEngine() is { } ocr ? new PageTextReader(ocr, log) : null,
            settings.Chat.MaxImagePixels, Limits, ct);
        ct.ThrowIfCancellationRequested();
        foreach (var notice in pdf.Notices)
            if (notice.Warning) notices.Show(notice.Text, InfoBarSeverity.Warning);
            else notes.Add(notice.Text);
        if (pdf.OcrMissing)
        {
            if (!_ocrMissingNoted || !takesImages) notices.Show(Strings.Attach_NoOcr, InfoBarSeverity.Warning);
            _ocrMissingNoted = true;
        }
        if (pdf.Attachments is null) return null;
        if (pdf.Attachments.Sum(a => a.Pages?.Count ?? 0) is > 0 and var pages)
            log.Info($"PDF pages: {pages} page attachment(s) for a connection that can't read PDFs");
        snapshot = pdf.Attachments;
        var images = snapshot.Where(a => a.Kind == AttachmentKind.Image).ToList();
        var (run, keepImages) = OcrPlan.Decide(settings.Chat.Ocr, takesImages);
        if (images.Count == 0 || !run) return snapshot;
        // A retry can already have OCR text for these images.
        var recognized = snapshot.Select(a => a.OcrSourceImageId).OfType<string>().ToHashSet();
        var unread = images.Where(image => !recognized.Contains(image.Id)).ToArray();
        if (unread.Length == 0)
            return keepImages ? snapshot : snapshot.Where(a => a.Kind != AttachmentKind.Image).ToArray();
        if (OcrReader.TryCreateEngine() is not { } engine)
        {
            if (!_ocrMissingNoted || !takesImages)
                notices.Show(Strings.Attach_NoOcr, InfoBarSeverity.Warning);
            _ocrMissingNoted = true;
            return takesImages ? snapshot : null;
        }
        var prepared = new AttachmentTray(Limits);
        foreach (var attachment in snapshot)
            if (keepImages || attachment.Kind != AttachmentKind.Image) prepared.Add(attachment);
        foreach (var image in unread)
        {
            ct.ThrowIfCancellationRequested();
            string text;
            try { text = await OcrReader.RecognizeAsync(engine, image.Data); }
            catch (Exception ex) when (ex is ArgumentException or COMException)
            {
                log.Error("OCR of an attached image failed");
                notices.Show(L.F(Strings.Attach_OcrFailed, image.Name), InfoBarSeverity.Warning);
                if (!takesImages) return null;
                continue;
            }
            ct.ThrowIfCancellationRequested();
            try { prepared.Add(OcrPlan.TextAttachment(image, text)); }
            catch (AttachmentRejectedException ex)
            {
                notices.Show(ex.Message, InfoBarSeverity.Warning);
                return null;
            }
            log.Info($"OCR: {text.Length} chars from an attached image ({(keepImages ? "with" : "instead of")} the image)");
        }
        return prepared.TakeAll();
    }

    private sealed class PageTextReader(Windows.Media.Ocr.OcrEngine engine, FileLog log) : IImageTextReader
    {
        public async Task<string?> ReadAsync(byte[] image, CancellationToken ct)
        {
            try { return await OcrReader.RecognizeAsync(engine, image); }
            catch (Exception ex) when (ex is ArgumentException or COMException)
            {
                log.Error("OCR of a PDF page failed");
                return null;
            }
        }
    }
}
