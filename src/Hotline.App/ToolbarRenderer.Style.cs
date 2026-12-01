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

/// <summary>The bar's look: button outline and fill, the accent colour, and the pickers' own brushes.</summary>
internal sealed partial class ToolbarRenderer
{
    // ---- style ----

    /// <summary>The panel theme's accent (#RRGGBB: Hotline's purple, the Windows accent when matching is on, or the user's
    /// own); the default outline colour. Set by the theme (<see cref="SetAccent"/>), never read from Windows here.</summary>
    private string? _accent;

    /// <summary>Takes the theme's accent and redraws the outlines when it changed.</summary>
    public void SetAccent(string? hex)
    {
        if (_accent == hex) return;
        _accent = ToolbarAccent.Theme = hex;
        if (Model is { } model) Restyle(model);
    }

    private void Restyle(ToolbarModel model)
    {
        var accent = AccentOutline();
        foreach (var (id, button) in _builtIn) ApplyStyle(button, model.EffectiveStyle(id), ToolbarPlan.Metrics(model, id), accent);
        foreach (var (id, (button, _)) in _customButtons) ApplyStyle(button, model.EffectiveStyle(id), ToolbarPlan.Metrics(model, id), accent);
        foreach (var (id, box) in _pickers) ApplyPickerStyle(id, box, model.EffectiveStyle(id), accent);
        // The automatic "⋯" starts at one cell, whatever the bar's width; the fitted width below shares the row's room.
        var overflowStyle = model.Style with { Width = 1 };
        ApplyStyle(_top.More, overflowStyle, ToolbarPlan.Metrics(overflowStyle), accent);
        ApplyStyle(_bottom.More, overflowStyle, ToolbarPlan.Metrics(overflowStyle), accent);
        // ApplyStyle set each style's own width: the fitted widths win until the next fit.
        ApplyWidths(_top);
        ApplyWidths(_bottom);
    }

    /// <summary>The outline's thickness: drawn inside the button's fixed width and height, so it never changes the layout.</summary>
    private static readonly Thickness OutlineThickness = new(1.5);

    private void ApplyStyle(ButtonBase button, ButtonStyle style, ButtonMetrics size, Windows.UI.Color accent)
    {
        var key = (button is ToggleButton ? "ToolbarToggle" : "ToolbarButton") + (style.Outline == true ? "Outline" : "") + (style.Filled == true ? "Filled" : "");
        if (_popup.Root.Resources[key] is Style look && button.Style != look) button.Style = look;
        // The size is the item's whole cell; the button is that less the inset on each side, so touching cells keep a visible gap.
        var (width, height) = (ToolbarPlan.Inner(size.Width), ToolbarPlan.Inner(size.Height));
        var inset = new Thickness(ToolbarPlan.CellInset);
        if (button.Margin != inset) button.Margin = inset;
        if (button.Width != width) button.Width = width;
        if (button.Height != height) button.Height = height;
        if (button.FontSize != size.FontSize) button.FontSize = size.FontSize;
        // The outline in a colour (the file's #RRGGBB, validated by Resolve, or the accent) over the style's grey border: a
        // brush made from parsed bytes, never markup. Hover and pressed keep the template's own states.
        if (style.Outline == true)
        {
            var color = style.OutlineColor is { } hex && ThemeColor.TryParse(hex, out var c) ? Windows.UI.Color.FromArgb(0xFF, c.R, c.G, c.B) : accent;
            if (button.ReadLocalValue(Control.BorderBrushProperty) is not SolidColorBrush brush || brush.Color != color) button.BorderBrush = new SolidColorBrush(color);
            if (button.BorderThickness != OutlineThickness) button.BorderThickness = OutlineThickness;
        }
        else
        {
            // Back to the style's own (no) border.
            if (button.ReadLocalValue(Control.BorderBrushProperty) != DependencyProperty.UnsetValue) button.ClearValue(Control.BorderBrushProperty);
            if (button.ReadLocalValue(Control.BorderThicknessProperty) != DependencyProperty.UnsetValue) button.ClearValue(Control.BorderThicknessProperty);
        }
    }

    // ---- the pickers' look ----

    /// <summary>Each picker's own fill and outline brushes. They are the picker's Background and BorderBrush for good, and also stand in
    /// for the theme brushes of its fill and border states (the picker's own resources), so the look survives hover, press and focus:
    /// a look change is a change of the brushes' colours (transparent = no look), never of the control's template or states.</summary>
    private readonly Dictionary<string, (SolidColorBrush Fill, SolidColorBrush Outline)> _pickerBrushes = [];

    private static readonly Windows.UI.Color NoColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);

    private void OwnLookBrushes(string id, ComboBox box)
    {
        var (fill, outline) = (new SolidColorBrush(NoColor), new SolidColorBrush(NoColor));
        _pickerBrushes[id] = (fill, outline);
        box.Background = fill;
        box.BorderBrush = outline;
        // The bar's pickers have transparent theme brushes for these states (PopupWindow.xaml); their own take the look instead.
        // Hover and press keep the theme's own background (ComboBoxBackgroundPointerOver / Pressed).
        foreach (var key in new[] { "ComboBoxBackground", "ComboBoxBackgroundFocused", "ComboBoxBackgroundUnfocused" }) box.Resources[key] = fill;
        foreach (var key in new[] { "ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed", "ComboBoxBorderBrushFocused" }) box.Resources[key] = outline;
    }

    /// <summary>A picker's outline (colour, or the accent; <see cref="OutlineThickness"/> inside its fixed height) and fill (the theme's button
    /// background, like a filled button). Only values that differ are set.</summary>
    private void ApplyPickerStyle(string id, ComboBox box, ButtonStyle style, Windows.UI.Color accent)
    {
        if (!_pickerBrushes.TryGetValue(id, out var brushes)) return;
        var fill = style.Filled == true ? FillColor() : NoColor;
        if (brushes.Fill.Color != fill) brushes.Fill.Color = fill;
        var outline = style.Outline == true
            ? style.OutlineColor is { } hex && ThemeColor.TryParse(hex, out var c) ? Windows.UI.Color.FromArgb(0xFF, c.R, c.G, c.B) : accent
            : NoColor;
        if (brushes.Outline.Color != outline) brushes.Outline.Color = outline;
        var thickness = style.Outline == true ? OutlineThickness : new Thickness(0);
        if (box.BorderThickness != thickness) box.BorderThickness = thickness;
    }

    /// <summary>The colour the filled buttons have (the theme's ButtonBackground), for a filled picker.</summary>
    private static Windows.UI.Color FillColor() =>
        Application.Current.Resources.TryGetValue("ButtonBackground", out var v) && v is SolidColorBrush { Color: var c } ? c
        : Windows.UI.Color.FromArgb(0x30, 0x80, 0x80, 0x80);

    /// <summary>The default outline colour: <see cref="ToolbarAccent"/> (shared with Settings' swatches).</summary>
    private Windows.UI.Color AccentOutline() => ToolbarAccent.Resolve(_accent);
}
