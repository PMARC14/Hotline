using System.Runtime.InteropServices.WindowsRuntime;
using Hotline.Core.Chat;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Hotline.WindowsInterop;

/// <summary>PDF pages to PNG with Windows' built-in renderer (Windows.Data.Pdf), one page at a time: about 150 DPI, fit
/// within the image size setting and <see cref="PdfPagePlan.MaxPagePixels"/>.</summary>
internal sealed class PdfPageRenderer : IPdfPageRenderer
{
    /// <summary>The size of the test render that measures the renderer's display scale.</summary>
    private const uint ProbePixels = 64;

    public async Task<IPdfDocument> OpenAsync(byte[] pdf, CancellationToken ct)
    {
        var input = new InMemoryRandomAccessStream();
        try
        {
            await input.WriteAsync(pdf.AsBuffer()).AsTask(ct);
            input.Seek(0);
            // A password-protected PDF throws here: it has no password to open it with.
            var document = await PdfDocument.LoadFromStreamAsync(input).AsTask(ct);
            return new Document(document, input);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            input.Dispose();
            throw new PdfUnreadableException("The PDF couldn't be rendered.", ex);
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    private sealed class Document(PdfDocument document, IRandomAccessStream input) : IPdfDocument
    {
        private double? _scale;

        public int PageCount => (int)document.PageCount;

        public async Task<RenderedPage> RenderPageAsync(int index, int maxPixels, long maxBytes, CancellationToken ct)
        {
            try
            {
                using var page = document.GetPage((uint)index);
                var (width, height) = PdfPagePlan.RenderSize(page.Size.Width, page.Size.Height, maxPixels);
                // The renderer multiplies the size asked for by the display scale (2x at 200 %): measured once with a tiny
                // render, and divided out before the real one, so its raster is never larger than the target.
                _scale ??= await MeasureScaleAsync(page, ct);
                if (PdfPagePlan.RenderRequest(width, height, _scale.Value) is not { } request)
                    throw new InvalidOperationException("The PDF renderer's display scale is out of range.");
                using var rendered = new InMemoryRandomAccessStream();
                // PNG by default, on a white background; fit to the exact size below.
                await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions { DestinationWidth = request.Width, DestinationHeight = request.Height }).AsTask(ct);
                return await ExactSizeAsync(rendered, width, height, maxBytes, ct);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or PdfUnreadableException))
            {
                throw new PdfUnreadableException("The PDF page couldn't be rendered.", ex);
            }
        }

        private static async Task<double> MeasureScaleAsync(PdfPage page, CancellationToken ct)
        {
            using var probe = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(probe, new PdfPageRenderOptions { DestinationWidth = ProbePixels, DestinationHeight = ProbePixels }).AsTask(ct);
            probe.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(probe).AsTask(ct);
            return Math.Max(decoder.PixelWidth, decoder.PixelHeight) / (double)ProbePixels;
        }

        public void Dispose() => input.Dispose();
    }

    private static async Task<RenderedPage> ExactSizeAsync(IRandomAccessStream png, int width, int height, long maxBytes, CancellationToken ct)
    {
        png.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(png).AsTask(ct);
        // The header says the raster's size before any pixels are decoded: refuse one far past the limit.
        if ((long)decoder.PixelWidth * decoder.PixelHeight > PdfPagePlan.MaxPagePixels * 2)
            throw new PdfUnreadableException("The PDF renderer made a page image larger than allowed.");
        if (decoder.PixelWidth == width && decoder.PixelHeight == height) return await ReadAllAsync(png, maxBytes, ct);
        var transform = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height, InterpolationMode = BitmapInterpolationMode.Fant };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(ct);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync().AsTask(ct);
        return await ReadAllAsync(output, maxBytes, ct);
    }

    /// <summary>The PNG's bytes, or only its size when that is over <paramref name="maxBytes"/> (never copied).</summary>
    private static async Task<RenderedPage> ReadAllAsync(IRandomAccessStream stream, long maxBytes, CancellationToken ct)
    {
        var size = (long)stream.Size;
        if (size > maxBytes) return new RenderedPage(null, size);
        var bytes = new byte[size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)size).AsTask(ct);
        reader.ReadBytes(bytes);
        return new RenderedPage(bytes, size);
    }
}
