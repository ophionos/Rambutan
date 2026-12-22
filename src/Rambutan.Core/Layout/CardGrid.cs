namespace Rambutan.Core.Layout;

/// <summary>
/// The arithmetic of a grid of equal cards that is taller than its viewport: how
/// many columns fit, where each card is, and which cards to build.
/// </summary>
public readonly record struct CardGrid(
    int Count, int Columns, double CardWidth, double CardHeight, double ColumnGap, double RowGap)
{
    /// <summary>Rows built past each edge of the viewport, so a wheel turn or an
    /// arrow key finds the next row ready.</summary>
    public const int SpareRows = 1;

    public static CardGrid Fit(
        int count, double width, double cardWidth, double cardHeight, double columnGap, double rowGap)
    {
        var stride = cardWidth + columnGap;
        var columns = stride <= 0 || !double.IsFinite(width)
            ? 1
            // The half pixel takes in layout rounding.
            : Math.Max(1, (int)Math.Floor((width + columnGap + 0.5) / stride));
        return new CardGrid(count, columns, cardWidth, cardHeight, columnGap, rowGap);
    }

    public int Rows => (Count + Columns - 1) / Columns;

    public double Height => Rows == 0 ? 0 : Rows * (CardHeight + RowGap) - RowGap;

    public (double X, double Y) PositionOf(int index) =>
        (index % Columns * (CardWidth + ColumnGap), index / Columns * (CardHeight + RowGap));

    /// <summary>The cards to build for a viewport from <paramref name="top"/> to
    /// <paramref name="bottom"/>: its rows and the spare ones, as whole rows. Empty
    /// when the viewport is.</summary>
    public (int First, int End) InView(double top, double bottom)
    {
        var stride = CardHeight + RowGap;
        if (Count == 0 || stride <= 0 || bottom <= top)
            return (0, 0);
        var firstRow = Math.Clamp((int)Math.Floor(top / stride) - SpareRows, 0, Rows - 1);
        var lastRow = Math.Clamp((int)Math.Floor(bottom / stride) + SpareRows, 0, Rows - 1);
        return RowsOf(firstRow, lastRow);
    }

    /// <summary>The cards in the row of <paramref name="index"/> and in
    /// <paramref name="before"/> rows above and <paramref name="after"/> below it.</summary>
    public (int First, int End) Around(int index, int before, int after)
    {
        var row = index / Columns;
        return RowsOf(Math.Max(0, row - before), Math.Min(Rows - 1, row + after));
    }

    private (int First, int End) RowsOf(int first, int last) =>
        (first * Columns, Math.Min(Count, (last + 1) * Columns));
}
