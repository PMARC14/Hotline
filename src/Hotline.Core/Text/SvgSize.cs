using System.Globalization;
using System.Text.RegularExpressions;

namespace Hotline.Core.Text;

/// <summary>
/// The size an SVG drawing from a model is shown at, in scaled pixels (DIPs): its own width and height (plain numbers or
/// px), else its viewBox, else the browser default 300 x 150, shrunk to fit the box the chat gives it (never enlarged).
/// The panel also rasterizes it at this size: without one, Windows' SvgImageSource rasterized every drawing at about
/// 2,900 px square, 33 MB of memory each, measured with the self-test (?memorykinds).
/// </summary>
public static partial class SvgSize
{
    public const double DefaultWidth = 300, DefaultHeight = 150;

    public static (double Width, double Height) Display(string markup, double maxWidth, double maxHeight)
    {
        var tag = SvgTag().Match(markup ?? "") is { Success: true } m ? m.Value : "";
        double? width = Length(Attribute(tag, "width")), height = Length(Attribute(tag, "height"));
        var box = ViewBox(Attribute(tag, "viewBox"));
        maxWidth = Math.Max(1, maxWidth);
        maxHeight = Math.Max(1, maxHeight);
        if (box is { } aspect && width.HasValue != height.HasValue)
        {
            // Bound both sides before using the viewBox ratio to infer the missing side.
            var widthLimit = Math.Min(width ?? maxWidth, maxWidth);
            var heightLimit = Math.Min(height ?? maxHeight, maxHeight);
            return (Math.Max(1, FitSide(widthLimit, heightLimit, aspect.W, aspect.H)),
                Math.Max(1, FitSide(heightLimit, widthLimit, aspect.H, aspect.W)));
        }
        (double W, double H) size = (width, height, box) switch
        {
            ({ } w, { } h, _) => (w, h),
            (null, null, { } b) => (b.W, b.H),
            ({ } w, null, null) => (w, DefaultHeight),
            (null, { } h, null) => (DefaultWidth, h),
            _ => (DefaultWidth, DefaultHeight),
        };
        var fit = Math.Min(1, Math.Min(maxWidth / size.W, maxHeight / size.H));
        return (Math.Clamp(size.W * fit, 1, maxWidth), Math.Clamp(size.H * fit, 1, maxHeight));
    }

    private static double FitSide(double limit, double otherLimit, double side, double otherSide)
    {
        if (!double.IsFinite(otherLimit)) return Math.Min(limit, otherLimit);

        // Keep the exponent separate so even extreme viewBox ratios stay representable.
        var sideExponent = Math.ILogB(side);
        var otherSideExponent = Math.ILogB(otherSide);
        var otherLimitExponent = Math.ILogB(otherLimit);
        var ratio = Math.ScaleB(side, -sideExponent) / Math.ScaleB(otherSide, -otherSideExponent);
        var projected = Math.ScaleB(otherLimit, -otherLimitExponent) * ratio;
        var exponent = otherLimitExponent + sideExponent - otherSideExponent;

        // The projected significand is below 4. Compare at its scale before restoring the exponent.
        if (exponent >= Math.ILogB(limit) - 1 && projected >= Math.ScaleB(limit, -exponent)) return limit;
        return Math.Min(limit, Math.ScaleB(projected, exponent));
    }

    /// <summary>The rasterization size in physical pixels for a display size at a monitor scale.</summary>
    public static (int Width, int Height) Pixels((double Width, double Height) display, double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        return ((int)Math.Ceiling(display.Width * scale), (int)Math.Ceiling(display.Height * scale));
    }

    private static string? Attribute(string tag, string name) =>
        Regex.Match(tag, $@"\s{name}\s*=\s*(""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase) is { Success: true } m
            ? (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value) : null;

    /// <summary>A positive length in plain numbers or px; anything else (%, em, mm) is left to the viewBox.</summary>
    private static double? Length(string? value)
    {
        var v = value?.Trim();
        if (v is null) return null;
        if (v.EndsWith("px", StringComparison.OrdinalIgnoreCase)) v = v[..^2].Trim();
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n > 0 ? n : null;
    }

    private static (double W, double H)? ViewBox(string? value)
    {
        var parts = (value ?? "").Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4
            && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && double.IsFinite(w) && w > 0
            && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && double.IsFinite(h) && h > 0
            ? (w, h) : null;
    }

    [GeneratedRegex(@"<svg\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex SvgTag();
}
