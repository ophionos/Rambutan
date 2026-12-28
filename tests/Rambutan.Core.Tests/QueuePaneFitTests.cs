using Rambutan.Core.Layout;

namespace Rambutan.Core.Tests;

public class QueuePaneFitTests
{
    [Theory]
    [InlineData(1280, 68, true)]
    [InlineData(1280, 240, true)]
    [InlineData(860, 68, true)]
    [InlineData(860, 240, false)]
    [InlineData(700, 68, false)]
    public void TheQueue_HasRoom_WhileThePageKeepsItsColumns(double window, double sidebar, bool room) =>
        Assert.Equal(room, QueuePaneFit.HasRoom(window, sidebar));

    [Theory]
    [InlineData(600, 240)]
    [InlineData(810, 270)]
    [InlineData(1920, 300)]
    public void TheQueue_NarrowsWithTheWindow(double window, double width) =>
        Assert.Equal(width, QueuePaneFit.Width(window));
}
