using System;
using System.Runtime;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Rambutan.App.Services;

/// <summary>
/// Holds the garbage collector off until the first frame is on screen. Building
/// the shell allocates about 20 MB, most of it kept, so the one collection that
/// fell in the middle of it copied nearly everything and freed little, for about
/// a seventh of the startup.
/// </summary>
internal static class StartupCollection
{
    /// <summary>What a startup may allocate before the runtime collects anyway
    /// and ends this by itself: room above what it takes, not a limit.</summary>
    internal const long Budget = 48L * 1024 * 1024;

    public static void Hold()
    {
        try
        {
            GC.TryStartNoGCRegion(Budget);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidOperationException)
        {
            // More than the collector can hold back here (a small memory limit),
            // or held already: startup collects as it otherwise would.
        }
    }

    /// <summary>Releases after <paramref name="window"/>'s first frame. A start
    /// that shows no window ends with the budget.</summary>
    public static void ReleaseAfterFirstFrame(Window window)
    {
        window.Opened += OnOpened;

        void OnOpened(object? sender, EventArgs e)
        {
            window.Opened -= OnOpened;
            // Background runs after this frame's layout and render work.
            Dispatcher.UIThread.Post(Release, DispatcherPriority.Background);
        }
    }

    public static void Release()
    {
        if (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion)
            return;
        try
        {
            GC.EndNoGCRegion();
        }
        catch (InvalidOperationException)
        {
            // Another thread used up the budget since the check: already over.
        }
    }
}
