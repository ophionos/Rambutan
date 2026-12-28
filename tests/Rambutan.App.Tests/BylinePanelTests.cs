using Avalonia;
using Avalonia.Controls;
using Rambutan.App.Controls;

namespace Rambutan.App.Tests;

/// <summary>The player bar's "artist • album" line at each width.</summary>
public class BylinePanelTests
{
    private static BylinePanel Line(double artist, double album, double width)
    {
        var panel = new BylinePanel
        {
            Children = { new Fits(artist), new Fits(10), new Fits(album) },
        };
        panel.Measure(new Size(width, 20));
        panel.Arrange(new Rect(0, 0, width, 20));
        return panel;
    }

    /// <summary>Text that trims: as wide as it needs, or as it may be.</summary>
    private sealed class Fits(double width) : Control
    {
        protected override Size MeasureOverride(Size availableSize) =>
            new(Math.Min(width, availableSize.Width), 14);
    }

    [Fact]
    public void BothFit_OneAfterTheOther() => Headless.Run(() =>
    {
        var line = Line(artist: 60, album: 80, width: 300);
        Assert.Equal(new Rect(0, 0, 60, 20), line.Children[0].Bounds);
        Assert.Equal(70, line.Children[2].Bounds.X);
        Assert.Equal(1, line.Children[2].Opacity);
    });

    [Fact]
    public void ALongArtist_TrimsToTheLine_AndLeavesNoDotBehind() => Headless.Run(() =>
    {
        var line = Line(artist: 200, album: 80, width: 115);
        Assert.Equal(115, line.Children[0].Bounds.Width);
        Assert.Equal(115, line.Children[0].DesiredSize.Width);
        Assert.Equal(0, line.Children[1].Opacity);
        Assert.Equal(0, line.Children[2].Opacity);
    });

    [Fact]
    public void AnAlbumWithNoReadableRoom_GoesWithItsDot_AShortOneStays() => Headless.Run(() =>
    {
        Assert.Equal(0, Line(artist: 60, album: 80, width: 90).Children[1].Opacity);
        Assert.Equal(1, Line(artist: 60, album: 18, width: 90).Children[1].Opacity);
    });

    [Fact]
    public void ALongArtist_LeavesRoomForTheAlbum_OnAWideLine() => Headless.Run(() =>
    {
        var line = Line(artist: 400, album: 80, width: 300);
        Assert.Equal(BylinePanel.MaxArtist, line.Children[0].Bounds.Width);
        Assert.Equal(1, line.Children[2].Opacity);
    });
}
