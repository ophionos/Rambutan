using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Rambutan.Core.Layout;

namespace Rambutan.App.Controls;

/// <summary>
/// The items panel of a ListBox whose rows are all one height, in place of
/// Avalonia's VirtualizingStackPanel: the rows in view and one spare at each edge.
/// A list with headings among its rows, or rows that take a second line, needs
/// that other one: here every row would take the tallest one's height.
/// </summary>
public class VirtualizingRowPanel : RecyclingPanel
{
    private IScrollAnchorProvider? _anchors;

    protected override CardGrid FitGrid(int count, Size available, Size cell) =>
        new(count, 1, cell.Width, cell.Height, 0, 0);

    protected override Size ItemConstraint(Size available) => new(available.Width, double.PositiveInfinity);

    protected override (int First, int End) InView(CardGrid grid, Rect viewport) =>
        grid.InView(viewport.Top, viewport.Bottom);

    protected override Rect PlaceOf(int index, Size final) =>
        new(0, Grid.PositionOf(index).Y, final.Width, Cell.Height);

    protected override Size TotalSize(Size available)
    {
        // The widest now, not ever: a narrower window must be able to shrink the list.
        var width = 0d;
        foreach (var row in GetRealizedContainers()!)
            width = Math.Max(width, row.DesiredSize.Width);
        return new Size(width, Grid.Height);
    }

    protected override (int First, int End) Around(int index, Key key) =>
        Grid.Around(index, key == Key.Up ? 1 : 0, key == Key.Down ? 1 : 0);

    // Tab enters the list at this row, wherever the list is scrolled.
    protected override bool Keeps(Control card) =>
        base.Keeps(card) ||
        ItemsControl is { } list && ReferenceEquals(KeyboardNavigation.GetTabOnceActiveElement(list), card);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _anchors = this.FindAncestorOfType<IScrollAnchorProvider>();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _anchors = null;
    }

    // The anchors keep the rows in view still when others come or go above them.
    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        if (_anchors is not null)
        {
            foreach (var row in GetRealizedContainers()!)
            {
                if (Viewport.Intersects(row.Bounds))
                    _anchors.RegisterAnchorCandidate(row);
                else
                    _anchors.UnregisterAnchorCandidate(row);
            }
        }
        return size;
    }

    protected override void OnRecycled(Control card) => _anchors?.UnregisterAnchorCandidate(card);

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var count = Items.Count;
        var index = from is Control row ? IndexFromContainer(row) : -1;
        int? to = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Next or NavigationDirection.Down when from is not null => index + 1,
            NavigationDirection.Previous or NavigationDirection.Up when from is not null => index - 1,
            NavigationDirection.Left or NavigationDirection.Right => index,
            _ => null,
        };
        if (count == 0 || to is not { } target)
            return null;
        if (target == index)
            return from;
        if (wrap)
            target = target < 0 ? count - 1 : target >= count ? 0 : target;
        return ScrollIntoView(target);
    }
}
