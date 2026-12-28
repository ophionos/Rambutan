using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.ViewModels;
using Rambutan.App.Views;
using Rambutan.Core.Catalog;
using Rambutan.Core.Models;

namespace Rambutan.App.Tests;

/// <summary>Getting around by keyboard: Back returns to the row that had the focus, also
/// from a text field, and the search field leads down into the results.</summary>
public class FocusMemoryTests
{
    private static async Task SettleAsync(Window window, Func<bool>? until = null)
    {
        for (var i = 0; i < 100; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            if (i > 3 && until?.Invoke() != false)
                return;
            await Task.Delay(20);
        }
    }

    private static async Task<PlaylistPageViewModel> PlaylistAsync(string id)
    {
        var catalog = new FakeCatalog
        {
            Playlist = new Core.Models.PlaylistPage
            {
                PlaylistId = id, Title = id,
                Tracks = Enumerable.Range(1, 100)
                    .Select(i => new TrackInfo { VideoId = $"{id}{i}", Title = $"Song {i}", Artists = [new ArtistRef("Artist")] })
                    .ToList(),
            },
        };
        var page = new PlaylistPageViewModel(catalog, null!, null!, null!, id);
        await page.LoadAsync();
        return page;
    }

    private static MainWindow Show(MainViewModel vm)
    {
        AccessibleNames.Install();
        ShellResources.Ensure();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        return window;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Back_ReturnsToTheRowThatHadTheFocus(bool fromATextField) => Headless.RunAsync(async () =>
    {
        var vm = new MainViewModel();
        vm.Navigation.GoTo(await PlaylistAsync("A"), NavSection.None);
        var window = Show(vm);
        await SettleAsync(window);
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Classes.Contains("tracks"));
        list.ScrollIntoView(40);
        await SettleAsync(window);
        var row = list.ContainerFromIndex(40)!;
        var track = row.DataContext;
        row.Focus(NavigationMethod.Tab);

        vm.Navigation.GoTo(await PlaylistAsync("B"), NavSection.None);
        await SettleAsync(window);
        if (fromATextField)
            window.GetVisualDescendants().OfType<TextBox>().First(t => PageFilter.GetIsField(t) &&
                t.FindAncestorOfType<Views.PlaylistPage>()?.DataContext == vm.Navigation.Current).Focus();
        else
            window.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is TrackInfo { VideoId: "B1" }).Focus();
        window.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
        object? Focused() => (window.FocusManager!.GetFocusedElement() as Control)?.DataContext;
        await SettleAsync(window, () => ReferenceEquals(Focused(), track));

        Assert.Same(track, Focused());
        window.Close();
    });

    [Fact]
    public Task AFilteredSearch_BuildsTheRowsInView_AndDownGoesIntoThem() => Headless.RunAsync(async () =>
    {
        var catalog = new FakeCatalog();
        var page = new SearchPageViewModel(catalog, null!, null!);
        var vm = new MainViewModel();
        vm.Navigation.GoTo(page, NavSection.None);
        var window = Show(vm);
        page.SelectedTab = page.Tabs.Single(t => t.Filter == SearchFilter.Songs);
        page.Query = "daft punk";
        page.SearchCommand.Execute(null);
        catalog.Searches[^1].Result.TrySetResult([.. Enumerable.Range(1, 300).Select(i => (CatalogEntry)new SongEntry
        {
            Title = $"Song {i}", Track = new TrackInfo { VideoId = $"v{i}", Title = $"Song {i}", Artists = [] },
        })]);
        await SettleAsync(window, () => page.Rows.Count == 300);
        await SettleAsync(window);

        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ResultsList");
        Assert.InRange(list.GetRealizedContainers().Count(), 5, 40);

        window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SearchBox").Focus();
        page.CloseDropdown();
        Assert.False(page.IsDropdownOpen);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await SettleAsync(window);
        Assert.Same(list.ContainerFromIndex(0), window.FocusManager!.GetFocusedElement());

        list.ScrollIntoView(250);
        await SettleAsync(window);
        Assert.NotNull(list.ContainerFromIndex(250));
        Assert.InRange(list.GetRealizedContainers().Count(), 5, 40);

        var scroller = list.FindAncestorOfType<ScrollViewer>()!;
        var offset = scroller.Offset.Y;
        var searches = catalog.Searches.Count;
        Assert.True(offset > 5000);
        var row = list.ContainerFromIndex(250)!;
        row.Focus(NavigationMethod.Tab);
        var entry = row.DataContext;
        vm.Navigation.GoTo(await PlaylistAsync("A"), NavSection.None);
        await SettleAsync(window);
        vm.Navigation.BackCommand.Execute(null);
        object? Focused() => (window.FocusManager!.GetFocusedElement() as Control)?.DataContext;
        await SettleAsync(window, () => ReferenceEquals(Focused(), entry));
        scroller = window.GetVisualDescendants().OfType<ScrollViewer>().Last(l => l.Name == "ResultsScroller");
        Assert.Equal(offset, scroller.Offset.Y, 2.0);
        Assert.Same(entry, Focused());
        // Coming back asks YouTube Music nothing.
        Assert.Equal(searches, catalog.Searches.Count);
        window.Close();
    });
}
