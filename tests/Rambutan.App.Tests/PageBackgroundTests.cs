using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Rambutan.App.Controls;
using Rambutan.Core.Appearance;

namespace Rambutan.App.Tests;

/// <summary>The blurred cover behind the shell is a picture made once, not an
/// effect that runs in every frame.</summary>
public class PageBackgroundTests
{
    private static WriteableBitmap Cover() =>
        new(new PixelSize(96, 96), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static (Window Window, PageBackground Background, RemoteImage Layer) Show(double width)
    {
        var background = new PageBackground { Width = width, Height = 700 };
        // On a canvas, so its size is its own and not the window's.
        var window = new Window { Content = new Canvas { Children = { background } } };
        window.Show();
        window.UpdateLayout();
        return (window, background, background.Children.OfType<RemoteImage>().First());
    }

    [Fact]
    public void ACover_IsBlurredIntoAPictureOfItsOwn_WithNoLiveEffect() => Headless.Run(() =>
    {
        var (window, _, layer) = Show(1200);
        using var cover = Cover();

        layer.Source = cover;

        var drawn = Assert.IsType<WriteableBitmap>(layer.Source);
        Assert.NotSame(cover, drawn);
        Assert.Equal(new PixelSize(96 * BackdropBlur.Scale, 96 * BackdropBlur.Scale), drawn.PixelSize);
        Assert.Null(layer.Effect);

        layer.Source = null;
        Assert.Null(layer.Source);
        window.Close();
    });

    [Fact]
    public void AResize_BlursAgain_OnlyOnceItIsClear() => Headless.Run(() =>
    {
        var (window, background, layer) = Show(1200);
        using var cover = Cover();
        layer.Source = cover;
        var first = layer.Source;

        background.Width = 1205;
        window.UpdateLayout();
        Assert.Same(first, layer.Source);

        background.Width = 2400;
        window.UpdateLayout();
        Assert.NotSame(first, layer.Source);
        window.Close();
    });

    /// <summary>Drawn again for every frame above it, it took a quarter of Now
    /// Playing's time without a GPU; unclipped, it painted over the margin X11
    /// draws the window's shadow in.</summary>
    [Fact]
    public void ItIsKeptAsOnePicture_WithinItsBounds() => Headless.Run(() =>
    {
        var background = new PageBackground();

        Assert.IsType<BitmapCache>(background.CacheMode);
        Assert.True(background.ClipToBounds);
    });
}
