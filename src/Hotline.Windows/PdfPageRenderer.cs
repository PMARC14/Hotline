using System.Runtime.InteropServices.WindowsRuntime;
using Hotline.Core.Chat;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Hotline.WindowsInterop;

/// <summary>PDF pages to PNG with Windows' built-in renderer (Windows.Data.Pdf): about 150 DPI, fit within the image size setting.</summary>
internal sealed class PdfPageRenderer : IPdfPageRenderer
{
    public async Task<PdfPages> RenderAsync(byte[] pdf, int maxPages, int maxPixels, CancellationToken ct)
    {
        try
        {
            using var input = new InMemoryRandomAccessStream();
            await input.WriteAsync(pdf.AsBuffer()).AsTask(ct);
            input.Seek(0);
            // A password-protected PDF throws here: it has no password to open it with.
            var document = await PdfDocument.LoadFromStreamAsync(input).AsTask(ct);
            var total = (int)document.PageCount;
            var pages = new List<byte[]>();
            for (uint i = 0; i < Math.Min(total, maxPages); i++)
            {
                ct.ThrowIfCancellationRequested();
                using var page = document.GetPage(i);
                var (width, height) = PdfPagePlan.RenderSize(page.Size.Width, page.Size.Height, maxPixels);
                using var rendered = new InMemoryRandomAccessStream();
                // PNG by default, on a white background. The renderer scales its output by the display scale, so the
                // result is fit to the exact size below.
                await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions { DestinationWidth = (uint)width, DestinationHeight = (uint)height }).AsTask(ct);
                var bytes = await ExactSizeAsync(rendered, width, height, ct);
                pages.Add(bytes);
            }
            return new PdfPages(pages, total);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new PdfUnreadableException("The PDF couldn't be rendered.", ex);
        }
    }

    private static async Task<byte[]> ExactSizeAsync(IRandomAccessStream png, int width, int height, CancellationToken ct)
    {
        png.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(png).AsTask(ct);
        if (decoder.PixelWidth == width && decoder.PixelHeight == height) return await ReadAllAsync(png, ct);
        var transform = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height, InterpolationMode = BitmapInterpolationMode.Fant };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(ct);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync().AsTask(ct);
        return await ReadAllAsync(output, ct);
    }

    private static async Task<byte[]> ReadAllAsync(IRandomAccessStream stream, CancellationToken ct)
    {
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size).AsTask(ct);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
