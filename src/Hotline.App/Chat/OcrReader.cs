using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Hotline.Core.Chat;
using Hotline.Core.Diagnostics;
using Hotline.Core.Windowing;
using Microsoft.Graphics.Imaging;
using Microsoft.Windows.AI;
using Microsoft.Windows.AI.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Hotline.App.Chat;

/// <summary>
/// Reads the text in an image, offline: the Windows AI text recognizer (NPU) when Windows reports it ready, else Windows'
/// classic OCR (the user's OCR languages). Any Windows AI failure falls back to the classic engine and turns Windows AI off
/// for the session. Never starts a model download: a recognizer that isn't installed means classic OCR.
/// </summary>
internal sealed class OcrReader : IImageTextReader
{
    private static readonly object Gate = new();
    private static Task<bool>? _aiReady;
    private static Task<TextRecognizer?>? _recognizer;
    private static bool _aiOff;

    private readonly OcrEngine? _classic;
    private readonly FileLog _log;
    private readonly string _what;

    private OcrReader(OcrEngine? classic, FileLog log, string what) => (_classic, _log, _what) = (classic, log, what);

    /// <summary>
    /// A reader, or null when this PC has neither engine (no OCR language and no ready Windows AI recognizer). The first call
    /// asks Windows once, off the UI thread, whether the recognizer is ready.
    /// </summary>
    /// <param name="what">What is read, for failure logs only ("an attached image", "a PDF page").</param>
    public static async Task<OcrReader?> TryCreateAsync(FileLog log, string what)
    {
        var aiReady = await ProbeAsync(log);
        var classic = OcrEngine.TryCreateFromUserProfileLanguages();
        return classic is null && !aiReady ? null : new OcrReader(classic, log, what);
    }

    private static Task<bool> ProbeAsync(FileLog log)
    {
        lock (Gate)
            return _aiReady ??= Task.Run(() =>
            {
                try
                {
                    var state = TextRecognizer.GetReadyState();
                    log.Info(state == AIFeatureReadyState.Ready
                        ? "OCR engine: Windows AI text recognizer (ready)"
                        : $"OCR engine: classic Windows OCR (Windows AI text recognizer: {state})");
                    return state == AIFeatureReadyState.Ready;
                }
                catch (Exception ex)
                {
                    log.Info($"OCR engine: classic Windows OCR (Windows AI unavailable: {ex.GetType().Name} 0x{ex.HResult:X8})");
                    return false;
                }
            });
    }

    /// <summary>The text, or null (logged) when this image couldn't be read.</summary>
    public async Task<string?> ReadAsync(byte[] image, CancellationToken ct)
    {
        if (await RecognizeWithAiAsync(image) is { } text)
        {
            _log.Info($"OCR: Windows AI read {_what} ({text.Length} chars)");
            return text;
        }
        if (_classic is null)
        {
            _log.Error($"OCR of {_what} failed (no classic OCR language to fall back to)");
            return null;
        }
        try
        {
            text = await RecognizeClassicAsync(_classic, image);
            _log.Info($"OCR: classic Windows OCR read {_what} ({text.Length} chars)");
            return text;
        }
        catch (Exception ex) when (ex is ArgumentException or COMException)
        {
            _log.Error($"OCR of {_what} failed");
            return null;
        }
    }

    /// <summary>Null when Windows AI isn't ready, is off after a failure, or fails on this image.</summary>
    private async Task<string?> RecognizeWithAiAsync(byte[] image)
    {
        if (_aiOff || !await ProbeAsync(_log)) return null;
        try
        {
            Task<TextRecognizer?> created;
            lock (Gate) created = _recognizer ??= CreateRecognizerAsync();
            if (await created is not { } recognizer) return null;
            using var bitmap = await DecodeAsync(image);
            using var buffer = ImageBuffer.CreateForSoftwareBitmap(bitmap);
            var result = await recognizer.RecognizeTextFromImageAsync(buffer);
            return string.Join("\n", result.Lines.Select(l => l.Text));
        }
        catch (Exception ex)
        {
            _aiOff = true;
            _log.Error($"OCR: Windows AI failed on {_what} ({ex.GetType().Name} 0x{ex.HResult:X8}); classic Windows OCR from now on");
            return null;
        }
    }

    private async Task<TextRecognizer?> CreateRecognizerAsync()
    {
        try { return await TextRecognizer.CreateAsync(); }
        catch (Exception ex)
        {
            _aiOff = true;
            _log.Error($"OCR: the Windows AI text recognizer couldn't start ({ex.GetType().Name} 0x{ex.HResult:X8}); classic Windows OCR from now on");
            return null;
        }
    }

    private static async Task<string> RecognizeClassicAsync(OcrEngine engine, byte[] image)
    {
        using var bitmap = await DecodeAsync(image);
        var result = await engine.RecognizeAsync(bitmap);
        return string.Join("\n", result.Lines.Select(l => l.Text));
    }

    private static async Task<SoftwareBitmap> DecodeAsync(byte[] image)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(image.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        // The classic engine has a size limit; scale large screenshots down to it (Windows AI gets the same image).
        var (w, h) = ImageMath.FitWithin((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight, (int)OcrEngine.MaxImageDimension);
        var transform = new BitmapTransform { ScaledWidth = (uint)w, ScaledHeight = (uint)h, InterpolationMode = BitmapInterpolationMode.Fant };
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
    }
}
