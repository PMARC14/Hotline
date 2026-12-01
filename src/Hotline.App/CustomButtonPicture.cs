using System.Buffers.Binary;
using System.Runtime.InteropServices.WindowsRuntime;
using Hotline.App.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Hotline.Core.Theming;

namespace Hotline.App;

/// <summary>
/// A custom button's picture (toolbar.json "iconFile", in icons\): read and checked by <see cref="CustomIcons"/> each time,
/// then drawn from those same bytes (no file URI: nothing changes between the check and the drawing, and no image cache
/// keeps an old picture), decoded at the size it is shown. Used by the bar and by Settings.
/// </summary>
internal static class CustomButtonPicture
{
    public static string Folder => CustomIcons.Folder(App.DataDirectory);

    /// <summary>The checked bytes of <paramref name="b"/>'s picture, or null when it has none or it can't be used (logged
    /// with the file name and the reason only).</summary>
    public static byte[]? Read(CustomButton b, Action<string> log)
    {
        if (b.IconFile is null || CustomIcons.IconPath(Folder, b.IconFile) is not { } path) return null;
        var (bytes, problem) = CustomIcons.Read(path);
        if (bytes is null) log($"button rows: picture {b.IconFile} not shown ({problem}); its icon is used");
        return bytes;
    }

    /// <summary>An Image of <paramref name="size"/> DIP square showing a checked PNG (aspect kept); <paramref name="failed"/>
    /// runs on the UI thread if it can't be decoded after all (a damaged pixel stream passes the header check).</summary>
    public static Image View(byte[] png, double size, Action failed)
    {
        var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        Load(png, size, bitmap => image.Source = bitmap, failed);
        return image;
    }

    /// <summary>Decodes a checked PNG at most <paramref name="size"/> DIP on its longer side, then hands it to
    /// <paramref name="loaded"/>, or calls <paramref name="failed"/>. Never throws (it runs as a queued continuation).</summary>
    public static void Load(byte[] png, double size, Action<BitmapImage> loaded, Action failed) => _ = LoadAsync(png, size, loaded, failed);

    private static async Task LoadAsync(byte[] png, double size, Action<BitmapImage> loaded, Action failed)
    {
        var done = false;
        void Fail()
        {
            if (done) return;
            done = true;
            try { failed(); }
            catch (Exception) { } // the glyph fallback itself failed: the button stays as it is
        }
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            // Only the longer side is bounded, so the decoder keeps the aspect (IHDR width and height: bytes 16-23, checked).
            var wide = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)) >= BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20));
            var decode = Math.Max(1, (int)Math.Ceiling(size));
            var bitmap = new BitmapImage { DecodePixelType = DecodePixelType.Logical };
            if (wide) bitmap.DecodePixelWidth = decode;
            else bitmap.DecodePixelHeight = decode;
            bitmap.ImageFailed += (_, _) => Fail(); // a decode error can arrive as this event instead of an exception
            await bitmap.SetSourceAsync(stream);
            loaded(bitmap);
        }
        catch (Exception) { Fail(); }
    }
}
