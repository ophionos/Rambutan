using System.Runtime;
using Avalonia.Controls;
using Avalonia.Threading;
using Rambutan.App.Services;

namespace Rambutan.App.Tests;

/// <summary>The hold is the whole process's, and other tests allocate beside
/// these, so it may have ended by itself; what matters is that it never stays.</summary>
public class StartupCollectionTests
{
    [Fact]
    public void TheFirstFrame_EndsTheHold() => Headless.Run(() =>
    {
        var window = new Window();
        StartupCollection.ReleaseAfterFirstFrame(window);
        StartupCollection.Hold();

        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.NotEqual(GCLatencyMode.NoGCRegion, GCSettings.LatencyMode);
        window.Close();
    });

    [Fact]
    public void Release_WithNothingHeld_DoesNothing()
    {
        StartupCollection.Release();
        StartupCollection.Release();

        Assert.NotEqual(GCLatencyMode.NoGCRegion, GCSettings.LatencyMode);
    }

    [Fact]
    public void Hold_WhileHeld_IsHarmless()
    {
        StartupCollection.Hold();
        StartupCollection.Hold();
        StartupCollection.Release();

        Assert.NotEqual(GCLatencyMode.NoGCRegion, GCSettings.LatencyMode);
    }
}
