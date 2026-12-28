using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Rambutan.App.Controls;

/// <summary>
/// The ring on the control with the keyboard's focus: just inside its edge, since
/// the adorner layer clips it there, and with its corners, where the theme draws a
/// square whatever the shape. A dark line inside the light one shows it on a light
/// control. Styles/Stock.axaml puts it in the adorner layer.
/// </summary>
public sealed class FocusRing : Border
{
    private readonly Border _inner = new() { BorderThickness = new Thickness(1) };

    public FocusRing()
    {
        BorderThickness = new Thickness(2);
        Child = _inner;
        _inner[!BorderBrushProperty] = this[!InnerBrushProperty];
    }

    public static readonly StyledProperty<IBrush?> InnerBrushProperty =
        AvaloniaProperty.Register<FocusRing, IBrush?>(nameof(InnerBrush));

    public IBrush? InnerBrush
    {
        get => GetValue(InnerBrushProperty);
        set => SetValue(InnerBrushProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        CornerRadius = AdornerLayer.GetAdornedElement(this) switch
        {
            TemplatedControl control => control.CornerRadius,
            Border border => border.CornerRadius,
            _ => default,
        };
        double In(double radius) => Math.Max(0, radius - BorderThickness.Left);
        _inner.CornerRadius = new CornerRadius(
            In(CornerRadius.TopLeft), In(CornerRadius.TopRight), In(CornerRadius.BottomRight), In(CornerRadius.BottomLeft));
    }
}
