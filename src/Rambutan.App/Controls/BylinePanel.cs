using System;
using Avalonia;
using Avalonia.Controls;

namespace Rambutan.App.Controls;

/// <summary>
/// The player bar's "artist • album" line, its three children in that order. The
/// artist never gets more than the line has, so a long one ends in an ellipsis;
/// the dot and the album take what is left, and show only when that is enough to
/// read something of the album.
/// </summary>
public sealed class BylinePanel : Panel
{
    /// <summary>The artist's width at most, so a long one leaves room for the album.</summary>
    public const double MaxArtist = 160;

    /// <summary>The least of an album's name worth showing after the dot.</summary>
    public const double MinAlbum = 28;

    private double _wholeAlbum;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 3)
            return base.MeasureOverride(availableSize);
        Children[0].Measure(availableSize.WithWidth(Math.Min(MaxArtist, availableSize.Width)));
        Children[1].Measure(availableSize.WithWidth(double.PositiveInfinity));
        var used = Children[0].DesiredSize.Width + Children[1].DesiredSize.Width;
        Children[2].Measure(availableSize.WithWidth(double.PositiveInfinity));
        _wholeAlbum = Children[2].DesiredSize.Width;
        Children[2].Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - used)));
        var width = used + Children[2].DesiredSize.Width;
        var height = Math.Max(Children[0].DesiredSize.Height,
            Math.Max(Children[1].DesiredSize.Height, Children[2].DesiredSize.Height));
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 3)
            return base.ArrangeOverride(finalSize);
        var artist = Math.Min(Children[0].DesiredSize.Width, finalSize.Width);
        var dot = Children[1].DesiredSize.Width;
        var room = finalSize.Width - artist - dot;
        // A short album's whole name fits in less.
        var shows = room > 0 && room >= Math.Min(MinAlbum, _wholeAlbum);
        Children[0].Arrange(new Rect(0, 0, artist, finalSize.Height));
        Children[1].Arrange(new Rect(artist, 0, shows ? dot : 0, finalSize.Height));
        Children[2].Arrange(new Rect(artist + dot, 0, shows ? room : 0, finalSize.Height));
        // Zero width alone still draws an unclipped text.
        Children[1].Opacity = Children[2].Opacity = shows ? 1 : 0;
        return finalSize;
    }
}
