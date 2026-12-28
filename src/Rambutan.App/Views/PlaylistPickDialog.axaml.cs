using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Rambutan.App.ViewModels;
using Rambutan.Core.Models;
using Rambutan.Core.Playlists;

namespace Rambutan.App.Views;

public partial class PlaylistPickDialog : Window
{
    // Designer only
    public PlaylistPickDialog()
    {
        InitializeComponent();
    }

    public PlaylistPickDialog(PlaylistPickOptions options) : this()
    {
        YouTubeGroup.IsVisible = options.OffersYouTube;
        YouTubeList.ItemsSource = options.YouTube;
        YouTubeList.IsVisible = options.YouTube.Count > 0;
        Show(YouTubeNote, options.YouTubeNote);
        YouTubeCreate.IsVisible = options.CanCreateOnYouTube;

        LocalGroup.IsVisible = options.OffersLocal;
        LocalList.ItemsSource = options.Local;
        LocalList.IsVisible = options.Local.Count > 0;
        LocalList.IsEnabled = !options.LocalReadOnly;
        Show(LocalNote, options.LocalNote);
        LocalCreate.IsVisible = !options.LocalReadOnly;

        // Both groups share the height; one alone takes all of it.
        var both = options.OffersYouTube && options.OffersLocal;
        Grid.SetRow(LocalGroup, both ? 2 : 0);
        if (!both)
        {
            Groups.RowDefinitions = new RowDefinitions("*");
            if (options.OffersLocal)
                Height = 400;
        }
        else if (YouTubeList.IsVisible)
        {
            // The local group is usually the shorter list: it takes what it needs,
            // up to half, and the YouTube Music list scrolls in the rest.
            Groups.RowDefinitions = new RowDefinitions("*,16,Auto");
            Groups.RowDefinitions[2].MaxHeight = 220;
        }
        else
        {
            // Only a note above: the local list takes the room.
            Groups.RowDefinitions = new RowDefinitions("Auto,16,*");
        }

        // handledEventsToo: a ListBox keeps Enter to itself, so the dialog's
        // default button never sees it.
        YouTubeList.AddHandler(KeyDownEvent, OnListKeyDown, handledEventsToo: true);
        LocalList.AddHandler(KeyDownEvent, OnListKeyDown, handledEventsToo: true);

        UpdateButtons();
        Opened += (_, _) => FocusFirst();
    }

    private void FocusFirst()
    {
        InputElement first = YouTubeGroup.IsVisible && YouTubeList.IsVisible ? YouTubeList
            : LocalGroup.IsVisible && LocalList is { IsVisible: true, IsEnabled: true } ? LocalList
            : YouTubeGroup.IsVisible && YouTubeCreate.IsVisible ? YouTubeNameBox
            : LocalNameBox;
        if (first is ListBox list)
            list.ContainerFromIndex(0)?.Focus(NavigationMethod.Tab); // shows the focus, selects nothing
        else
            first.Focus();
    }

    /// <summary>A button that has nothing to act on is off, rather than one that
    /// does nothing.</summary>
    private void UpdateButtons()
    {
        AddButton.IsEnabled = YouTubeList.SelectedItem is not null || LocalList.SelectedItem is not null;
        YouTubeCreateButton.IsEnabled = LocalPlaylists.CleanName(YouTubeNameBox.Text) is not null;
        LocalCreateButton.IsEnabled = LocalPlaylists.CleanName(LocalNameBox.Text) is not null;
    }

    private void OnNameChanged(object? sender, TextChangedEventArgs e) => UpdateButtons();

    // Enter in a name box makes that playlist, and never adds to the one selected
    // above it, which is what the dialog's default button would do.
    private void OnNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        if (ReferenceEquals(sender, YouTubeNameBox))
            OnCreateOnYouTube(sender, e);
        else
            OnCreateLocal(sender, e);
    }

    private static void Show(TextBlock note, string? text)
    {
        note.Text = text;
        note.IsVisible = text is not null;
    }

    private void OnYouTubeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (YouTubeList.SelectedItem is not null)
            LocalList.SelectedItem = null;
        UpdateButtons();
    }

    private void OnLocalSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (LocalList.SelectedItem is not null)
            YouTubeList.SelectedItem = null;
        UpdateButtons();
    }

    private void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (YouTubeList.SelectedItem is PlaylistEntry playlist)
            Close(new PlaylistPickResult(playlist, null));
        else if (LocalList.SelectedItem is LocalPlaylist local)
            Close(new PlaylistPickResult(null, null, ExistingLocal: local));
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            OnAdd(sender, e);
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e) => OnAdd(sender, e);

    private void OnCreateOnYouTube(object? sender, RoutedEventArgs e)
    {
        if (LocalPlaylists.CleanName(YouTubeNameBox.Text) is { } name)
            Close(new PlaylistPickResult(null, name));
    }

    private void OnCreateLocal(object? sender, RoutedEventArgs e)
    {
        if (LocalPlaylists.CleanName(LocalNameBox.Text) is { } name)
            Close(new PlaylistPickResult(null, null, NewLocalName: name));
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
