using Avalonia;
using Avalonia.Controls;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Controls;

/// <summary>The context menu of a followed show's card, opted into with its key; a
/// found show has none. An episode's rows use <see cref="TrackMenu"/>.</summary>
public static class PodcastMenu
{
    /// <summary>Composition-time hook, like <see cref="TrackMenu.Actions"/>.</summary>
    public static PodcastActionsViewModel? Actions { get; set; }

    public static readonly AttachedProperty<string?> ShowProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Show", typeof(PodcastMenu));

    static PodcastMenu()
    {
        ContextMenuHost.AddSource(
            owner => GetShow(owner) is { } key && Actions is { } actions ? actions.MenuFor(key) : [],
            owner => GetShow(owner) is { } key && Actions?.Library.Find(key)?.Podcast is { } show
                ? new MenuHeading(show.Title, show.Author, show.ArtworkUrl)
                : null);
        ShowProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            if (e.NewValue is not null)
                ContextMenuHost.Install(control);
        });
    }

    public static string? GetShow(Control control) => control.GetValue(ShowProperty);
    public static void SetShow(Control control, string? value) => control.SetValue(ShowProperty, value);
}
