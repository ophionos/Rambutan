using System;

namespace Rambutan.Core.Layout;

/// <summary>
/// The queue pane's width, and whether a window has room for it beside the page.
/// Without room the page's own columns would leave a song's title nothing, so the
/// queue lies over the page there, at its widest.
/// </summary>
public static class QueuePaneFit
{
    public const double MinWidth = 240;
    public const double MaxWidth = 300;

    /// <summary>The narrowest page beside the queue: a playlist's fixed columns and
    /// margins, and a title of about 120.</summary>
    public const double MinPage = 440;

    /// <summary>The gaps between the panels and at the window's edges.</summary>
    public const double Gaps = 32;

    public static double Width(double window) => Math.Clamp(window / 3, MinWidth, MaxWidth);

    /// <param name="over">The pane lies over the page and takes no room from it.</param>
    public static double Width(double window, bool over) => over ? MaxWidth : Width(window);

    public static bool HasRoom(double window, double sidebar) =>
        window - sidebar - Gaps - Width(window) >= MinPage;
}
