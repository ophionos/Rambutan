using Rambutan.Core.Layout;

namespace Rambutan.Core.Tests;

public class CardGridTests
{
    private static CardGrid Grid(int count, double width = 716) => CardGrid.Fit(count, width, 176, 250, 4, 8);

    [Theory]
    [InlineData(100, 1)] // narrower than a card
    [InlineData(355, 1)]
    [InlineData(356, 2)] // the last card needs no gap after it
    [InlineData(716, 4)]
    [InlineData(double.PositiveInfinity, 1)]
    public void Columns_AreAsManyAsFit(double width, int columns) => Assert.Equal(columns, Grid(100, width).Columns);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 250)]
    [InlineData(4, 250)]
    [InlineData(5, 508)]
    public void Height_IsThatOfEveryRow(int count, double height) => Assert.Equal(height, Grid(count).Height);

    [Fact]
    public void ACard_IsInItsRowAndColumn() => Assert.Equal((2 * 180d, 258d), Grid(100).PositionOf(6));

    [Theory]
    [InlineData(0, 500, 0, 12)]      // two rows in view, one spare below
    [InlineData(2580, 3080, 36, 52)] // rows 10 and 11, one spare each side
    [InlineData(99999, 100500, 96, 99)] // past the end after the list shrank
    [InlineData(0, 0, 0, 0)]         // nothing in view
    public void InView_IsTheRowsInTheViewportAndASpareOne(double top, double bottom, int first, int end) =>
        Assert.Equal((first, end), Grid(99).InView(top, bottom));

    [Fact]
    public void Around_StopsAtTheEdges()
    {
        var grid = Grid(10);
        Assert.Equal((0, 4), grid.Around(1, 1, 0));
        Assert.Equal((0, 8), grid.Around(1, 0, 1));
        Assert.Equal((8, 10), grid.Around(9, 0, 1));
    }
}
