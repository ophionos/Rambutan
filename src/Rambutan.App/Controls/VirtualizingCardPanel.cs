using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Rambutan.Core.Layout;

namespace Rambutan.App.Controls;

/// <summary>
/// The items panel of a long grid of equal cards inside a page's ScrollViewer: as
/// many columns as fit, and the rows in view built, with one spare at each edge.
/// <see cref="RovingFocus"/> moves the focus in it.
/// </summary>
public class VirtualizingCardPanel : RecyclingPanel
{
    public static readonly StyledProperty<double> ItemSpacingProperty =
        AvaloniaProperty.Register<VirtualizingCardPanel, double>(nameof(ItemSpacing));

    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<VirtualizingCardPanel, double>(nameof(LineSpacing));

    static VirtualizingCardPanel() =>
        AffectsMeasure<VirtualizingCardPanel>(ItemSpacingProperty, LineSpacingProperty);

    /// <summary>The gap between two cards in a row.</summary>
    public double ItemSpacing
    {
        get => GetValue(ItemSpacingProperty);
        set => SetValue(ItemSpacingProperty, value);
    }

    /// <summary>The gap between two rows.</summary>
    public double LineSpacing
    {
        get => GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    protected override CardGrid FitGrid(int count, Size available, Size cell) =>
        CardGrid.Fit(count, available.Width, cell.Width, cell.Height, ItemSpacing, LineSpacing);

    protected override Size ItemConstraint(Size available) => Size.Infinity;

    protected override (int First, int End) InView(CardGrid grid, Rect viewport) =>
        grid.InView(viewport.Top, viewport.Bottom);

    protected override Rect PlaceOf(int index, Size final)
    {
        var (x, y) = Grid.PositionOf(index);
        return new Rect(x, y, Cell.Width, Cell.Height);
    }

    protected override Size TotalSize(Size available) =>
        new(double.IsFinite(available.Width) ? available.Width : Cell.Width, Grid.Height);

    protected override (int First, int End) Around(int index, Key key) =>
        Grid.Around(index, key == Key.Up ? 1 : 0, key == Key.Down ? 1 : 0);
}
