using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Rambutan.Core.Appearance;
using Rambutan.Core.Diagnostics;

namespace Rambutan.App.Controls;

/// <summary>
/// The page-background layer: now-playing artwork blurred behind the
/// whole shell, under a scrim, with the shell's panels translucent above it.
///
/// The scrim is what keeps text legible on saturated covers: without it a loud
/// sleeve washes out the sidebar labels.
///
/// Each cover is blurred once, when it arrives (<see cref="BackdropBlur"/>), on
/// its 96px decode, and drawn scaled up. A live blur effect would run again for
/// every frame anything above it causes, and with only the meter moving it
/// took about a third of the app's CPU time. The blur has one width on the window, so the
/// cover is blurred again when the window's size has clearly changed.
///
/// The covers and the scrim are kept as one picture (<see cref="BitmapCache"/>),
/// drawn again only when one of them changes. Without a GPU, scaling the cover
/// up and laying the scrim over it for every frame took about a quarter of
/// Now Playing's time.
///
/// It is the only blurred backdrop: Now Playing is translucent over it.
///
/// A cover with little colour (a pastel) would blur to an olive or khaki that
/// the scrim turns brown. Each cover is measured once when it arrives, and
/// <see cref="CoverBackdrop"/> says how grey and how dim to draw it; a weak
/// one is greyed before it is blurred. A vivid cover keeps its colours.
/// </summary>
public sealed class PageBackground : Panel
{
    public static readonly StyledProperty<string?> UrlProperty =
        AvaloniaProperty.Register<PageBackground, string?>(nameof(Url));

    /// <summary>Scrim over the art. Tuned against a saturated cover, not a dark
    /// one — a near-black sleeve looks the same at any value.</summary>
    public static readonly StyledProperty<IBrush> ScrimProperty =
        AvaloniaProperty.Register<PageBackground, IBrush>(
            nameof(Scrim), new SolidColorBrush(Color.FromArgb(0xA6, 0x0A, 0x0A, 0x0C)));

    /// <summary>How long one cover takes to give way to the next.</summary>
    public static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(400);

    /// <summary>Under reduced motion a cover replaces the last at
    /// once: a whole-window colour wash is exactly the motion the setting asks
    /// to be spared.</summary>
    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<PageBackground, bool>(nameof(ReduceMotion));

    // Two layers, so a track change dissolves instead of hard-cutting the whole
    // window's colour. The outgoing cover fades as soon as the track changes;
    // the incoming one fades in once its bitmap has actually arrived, so a slow
    // or failed fetch shows the scrim rather than the previous song's art.
    private readonly RemoteImage[] _layers = [CreateLayer(), CreateLayer()];
    private int _current;

    // Each layer's opacity for its cover, the cover's own pixels, and the
    // blurred picture of them that the layer draws. The cache's bitmap is
    // shared with other images, so it is never changed.
    private readonly double[] _opacity = [CoverBackdrop.ArtOpacity, CoverBackdrop.ArtOpacity];
    private readonly CoverPixels?[] _pixels = new CoverPixels?[2];
    private readonly WriteableBitmap?[] _blurred = new WriteableBitmap?[2];

    /// <param name="Rgba">Greyed as the cover's treatment says; unpremultiplied.</param>
    /// <param name="Deviation">The blur last worked out from them.</param>
    private sealed record CoverPixels(byte[] Rgba, PixelSize Size, Vector Dpi, double Deviation);

    // Above both layers whichever one is raised to the front.
    private readonly Border _scrim = new() { ZIndex = 2 };

    public PageBackground()
    {
        for (var i = 0; i < _layers.Length; i++)
        {
            var index = i;
            var layer = _layers[i];
            Children.Add(layer);
            layer.PropertyChanged += (_, e) =>
            {
                if (e.Property == Image.SourceProperty)
                    OnSourceChanged(index, e.NewValue);
            };
        }
        Children.Add(_scrim);
        // The covers reach past the window's edge, where X11 has the margin
        // around the window that its shadow is drawn in.
        ClipToBounds = true;
        CacheMode = new BitmapCache();
        _scrim.Bind(Border.BackgroundProperty, this.GetObservable(ScrimProperty));
    }

    private void OnSourceChanged(int index, object? newValue)
    {
        var layer = _layers[index];
        if (newValue is null || !ReferenceEquals(newValue, _blurred[index]))
        {
            // A new cover, or none: what was drawn for the last one goes.
            _blurred[index]?.Dispose();
            _blurred[index] = null;
            _pixels[index] = null;
            if (newValue is not Bitmap cover)
                return;
            layer.Effect = null;
            if (Read(cover) is var (treatment, pixels))
            {
                _opacity[index] = treatment.ArtOpacity;
                _pixels[index] = pixels;
                // Comes back here with the blurred picture.
                Blur(index);
                return;
            }
            // Its pixels can't be read: the slow way, but never a sharp cover.
            _opacity[index] = CoverBackdrop.ArtOpacity;
            layer.Effect = new BlurEffect { Radius = 90 };
        }
        if (index == _current)
            layer.Opacity = _opacity[index];
    }

    /// <summary>The treatment for <paramref name="cover"/> and its pixels, greyed
    /// as that says; null when they can't be read.</summary>
    private static (BackdropTreatment Treatment, CoverPixels Pixels)? Read(Bitmap cover)
    {
        try
        {
            var size = cover.PixelSize;
            using var copy = new WriteableBitmap(size, cover.Dpi, PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            var rowBytes = size.Width * 4;
            var rgba = new byte[rowBytes * size.Height];
            using (var buffer = copy.Lock())
            {
                cover.CopyPixels(buffer);
                for (var y = 0; y < size.Height; y++)
                    Marshal.Copy(buffer.Address + y * buffer.RowBytes, rgba, y * rowBytes, rowBytes);
            }
            var treatment = CoverBackdrop.For(CoverBackdrop.Chroma(rgba));
            CoverBackdrop.Desaturate(rgba, treatment.Saturation);
            return (treatment, new CoverPixels(rgba, size, cover.Dpi, Deviation: -1));
        }
        catch (Exception ex)
        {
            AppLog.Write("render", $"Couldn't read the background cover's pixels: {ex.Message}");
            return null;
        }
    }

    /// <summary>Blurs the layer's cover for the size the layer has now, unless
    /// that is the blur it already shows.</summary>
    private void Blur(int index)
    {
        if (_pixels[index] is not { } pixels)
            return;
        // Before the first layout there is no size yet; it blurs again after it.
        var area = Bounds.Width > 0 && Bounds.Height > 0 ? Bounds.Size : new Size(1280, 800);
        var (width, height) = (pixels.Size.Width, pixels.Size.Height);
        var deviation = BackdropBlur.Deviation(area.Width, area.Height, width, height);
        if (deviation.Equals(pixels.Deviation))
            return;

        var rgba = BackdropBlur.Blur(pixels.Rgba, width, height, deviation);
        var picture = new WriteableBitmap(
            new PixelSize(width * BackdropBlur.Scale, height * BackdropBlur.Scale), pixels.Dpi,
            PixelFormat.Rgba8888, AlphaFormat.Premul);
        using (var buffer = picture.Lock())
        {
            var rowBytes = picture.PixelSize.Width * 4;
            for (var y = 0; y < picture.PixelSize.Height; y++)
                Marshal.Copy(rgba, y * rowBytes, buffer.Address + y * buffer.RowBytes, rowBytes);
        }

        var last = _blurred[index];
        _pixels[index] = pixels with { Deviation = deviation };
        _blurred[index] = picture;
        _layers[index].Source = picture;
        last?.Dispose();
    }

    private static RemoteImage CreateLayer() => new()
    {
        // Small decode: it is blurred to illegibility anyway. The layer reaches
        // a tenth past each edge of the window, which is the cover's crop.
        DecodeWidth = 96,
        Stretch = Stretch.UniformToFill,
        Opacity = 0,
        RenderTransform = new ScaleTransform(1.2, 1.2),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = FadeDuration },
        ],
    };

    /// <summary>The fade the layers use now: <see cref="FadeDuration"/>, or zero
    /// under reduced motion.</summary>
    public TimeSpan CurrentFade =>
        _layers[0].Transitions is [DoubleTransition fade, ..] ? fade.Duration : TimeSpan.Zero;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            for (var i = 0; i < _layers.Length; i++)
                Blur(i);
        }
        else if (change.Property == UrlProperty)
        {
            ShowArt(change.GetNewValue<string?>());
        }
        else if (change.Property == ReduceMotionProperty)
        {
            var duration = Services.AppearanceSettings.Duration(FadeDuration, change.GetNewValue<bool>());
            foreach (var layer in _layers)
            {
                if (layer.Transitions is [DoubleTransition fade, ..])
                    fade.Duration = duration;
            }
        }
    }

    private void ShowArt(string? url)
    {
        var outgoing = _layers[_current];
        if (outgoing.Url == url)
            return;

        outgoing.Opacity = 0;
        _current = 1 - _current;
        var incoming = _layers[_current];
        incoming.ZIndex = 1;
        outgoing.ZIndex = 0;
        // Already showing this bitmap (back to the previous cover): the
        // Source won't change, so fade it back in directly.
        if (incoming.Url == url && incoming.Source is not null)
            incoming.Opacity = _opacity[_current];
        else
            incoming.Url = url;
    }

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    public string? Url
    {
        get => GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    public IBrush Scrim
    {
        get => GetValue(ScrimProperty);
        set => SetValue(ScrimProperty, value);
    }
}
