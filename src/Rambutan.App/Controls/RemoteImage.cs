using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Rambutan.App.Services;

namespace Rambutan.App.Controls;

public sealed class RemoteImage : Image
{
    public static readonly StyledProperty<string?> UrlProperty =
        AvaloniaProperty.Register<RemoteImage, string?>(nameof(Url));

    /// <summary>
    /// Width in pixels to decode to — set it to roughly 2× the layout size so art
    /// stays sharp on fractional-DPI displays without holding YTM's 544px source
    /// bitmaps in memory. The default suits the 140–150px cards.
    /// </summary>
    public static readonly StyledProperty<int> DecodeWidthProperty =
        AvaloniaProperty.Register<RemoteImage, int>(nameof(DecodeWidth), defaultValue: 320);

    /// <summary>Set once at composition time (App startup).</summary>
    public static ArtworkCache? Cache { get; set; }

    private int _generation;

    public string? Url
    {
        get => GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    public int DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == UrlProperty)
            Load(change.GetNewValue<string?>());
    }

    private async void Load(string? url)
    {
        var generation = Interlocked.Increment(ref _generation);

        if (url is null || Cache is null)
        {
            Source = null;
            return;
        }

        var loading = Cache.GetAsync(url, DecodeWidth);
        // Decoded already: a row or card taking this item over shows it at once,
        // without a frame of its empty slot.
        if (loading is { IsCompletedSuccessfully: true, Result: { } ready })
        {
            Source = ready;
            return;
        }

        Source = null;
        var bitmap = await loading;
        if (generation != _generation)
            return;
        if (bitmap is not null)
            await Dispatcher.UIThread.InvokeAsync(() => Source = bitmap);
        else
            LoadFailed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The cache gave no bitmap for the current <see cref="Url"/>. Raised on the
    /// UI thread; not raised when there is no cache to ask.</summary>
    internal event EventHandler? LoadFailed;
}
