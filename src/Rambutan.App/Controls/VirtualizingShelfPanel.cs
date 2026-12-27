using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Rambutan.Core.Layout;

namespace Rambutan.App.Controls;

/// <summary>
/// The items panel of a shelf: one row of equal cards in a horizontal ScrollViewer,
/// with the cards in view built and one spare at each end. A shelf the page has
/// scrolled out of view builds one card, for its height.
/// <see cref="RovingFocus"/> moves the focus in it.
/// </summary>
public class VirtualizingShelfPanel : RecyclingPanel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<VirtualizingShelfPanel, double>(nameof(Spacing));

    static VirtualizingShelfPanel() => AffectsMeasure<VirtualizingShelfPanel>(SpacingProperty);

    /// <summary>The gap between two cards.</summary>
    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>From one card's left edge to the next one's; 0 before the first is measured.</summary>
    public double Stride => Cell.Width > 0 ? Cell.Width + Spacing : 0;

    // The row laid on its side: one column of cards, as tall as they are wide.
    protected override CardGrid FitGrid(int count, Size available, Size cell) =>
        new(count, 1, cell.Height, cell.Width, 0, Spacing);

    protected override Size ItemConstraint(Size available) => Size.Infinity;

    protected override (int First, int End) InView(CardGrid grid, Rect viewport) =>
        viewport.Height <= 0 ? (0, 0) : grid.InView(viewport.Left, viewport.Right);

    protected override Rect PlaceOf(int index, Size final) =>
        new(Grid.PositionOf(index).Y, 0, Cell.Width, Math.Max(Cell.Height, final.Height));

    protected override Size TotalSize(Size available) => new(Grid.Height, Cell.Height);

    protected override (int First, int End) Around(int index, Key key) => Grid.Around(index, 1, 1);
}
