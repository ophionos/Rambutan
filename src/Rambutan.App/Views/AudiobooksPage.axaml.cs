using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Rambutan.App.Controls;
using Rambutan.App.ViewModels;

namespace Rambutan.App.Views;

public partial class AudiobooksPage : UserControl
{
    /// <summary>The shelf's spacing, which a page of it includes.</summary>
    private const double CardSpacing = 4;

    public AudiobooksPage()
    {
        InitializeComponent();
        Shelf.ScrollChanged += (_, _) => UpdateChevrons();
        // The dialog needs a window, which only the view has.
        DataContextChanged += (_, _) =>
        {
            if (DataContext is AudiobooksPageViewModel page)
                page.ShowConnect = again => ConnectAudiobooksDialog.ShowAsync(this, page.NewConnect(again));
        };
    }

    // Esc empties the box first, as in the other searches.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not AudiobooksPageViewModel { Query.Length: > 0 } page)
            return;
        page.Query = "";
        e.Handled = true;
    }

    private void OnPageBack(object? sender, RoutedEventArgs e) => Page(forward: false);

    private void OnPageForward(object? sender, RoutedEventArgs e) => Page(forward: true);

    private void Page(bool forward)
    {
        var stride = ShelfItems.ContainerFromIndex(0) is { } first ? first.Bounds.Width + CardSpacing : 0;
        Shelf.Offset = new Vector(
            ScrollPaging.PageTarget(Shelf.Offset.X, Shelf.Viewport.Width, Shelf.Extent.Width, stride, forward), 0);
    }

    private void UpdateChevrons()
    {
        var end = Shelf.Extent.Width - Shelf.Viewport.Width;
        PageBack.IsVisible = PageForward.IsVisible = end > 1;
        PageBack.IsEnabled = Shelf.Offset.X > 1;
        PageForward.IsEnabled = Shelf.Offset.X < end - 1;
    }
}
