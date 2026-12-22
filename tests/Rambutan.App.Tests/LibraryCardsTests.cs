using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.ViewModels;
using Rambutan.App.Views;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Queue;

namespace Rambutan.App.Tests;

/// <summary>Library's card tabs build only the cards in view, and still act as the whole grid.</summary>
public sealed class LibraryCardsTests : IDisposable
{
    private readonly FakeCatalog _catalog = new();
    private readonly PlaybackCoordinator _coordinator = FakePlayback.Coordinator(new QueueModel());

    public void Dispose() => _coordinator.Dispose();

    private static AlbumEntry Album(int i) => new() { Title = "Album " + i, BrowseId = "MPREb_" + i };

    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private void Load(LibrarySection section, string? next, IEnumerable<CatalogEntry> entries)
    {
        var loading = section.RefreshAsync();
        _catalog.LibraryCalls.Last().Complete(next, [.. entries]);
        Dispatcher.UIThread.RunJobs();
        Assert.True(loading.IsCompletedSuccessfully);
    }

    private (LibraryPageViewModel Library, LibrarySection Albums) Albums(int count, string? next = null)
    {
        var library = new LibraryPageViewModel(_catalog, null!, null!, _coordinator);
        var albums = library.Section(LibrarySectionKind.Albums);
        library.SelectedSection = albums;
        Load(albums, next, Enumerable.Range(0, count).Select(Album));
        return (library, albums);
    }

    private static (Window Window, ScrollViewer Scroller, ItemsControl List) Show(LibraryPageViewModel library)
    {
        AccessibleNames.Install();
        ShellResources.Ensure();
        var view = new Views.LibraryPage { DataContext = library };
        var window = new Window { Width = 1000, Height = 700, DataContext = new MainViewModel(), Content = view };
        window.Show();
        Settle(window);
        var scroller = view.FindControl<ScrollViewer>("Scroller")!;
        return (window, scroller, scroller.GetVisualDescendants().OfType<ItemsControl>().First());
    }

    private static string? Focused(Window window) =>
        ((window.FocusManager?.GetFocusedElement() as StyledElement)?.DataContext as CatalogEntry)?.Title;

    private static void Focus(ItemsControl list, int index) =>
        list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Button>()
            .First(b => b.Classes.Contains("card")).Focus(NavigationMethod.Tab);

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Settle(window);
    }

    private static List<int> Built(ItemsControl list) =>
        [.. Enumerable.Range(0, list.ItemCount).Where(i => list.ContainerFromIndex(i) is not null)];

    private static bool InView(ScrollViewer scroller, Control card)
    {
        var top = card.TranslatePoint(default, scroller)!.Value.Y;
        return top > -1 && top + card.Bounds.Height <= scroller.Bounds.Height + 1;
    }

    [Fact]
    public void OnlyTheCardsInViewAreBuilt_WhereverThePageIsScrolled() => Headless.Run(() =>
    {
        var (window, scroller, list) = Show(Albums(1000).Library);

        Assert.InRange(list.GetVisualDescendants().OfType<EntryCard>().Count(), 5, 40);
        Assert.Equal(0, Built(list)[0]);

        for (var y = 0d; y < scroller.Extent.Height; y += 900)
        {
            scroller.Offset = new Vector(0, y);
            Settle(window);
        }
        scroller.Offset = new Vector(0, scroller.Extent.Height);
        Settle(window);

        Assert.InRange(list.GetVisualDescendants().OfType<EntryCard>().Count(), 5, 40);
        var last = list.ContainerFromIndex(999)!;
        Assert.True(InView(scroller, last));
        Assert.Equal("Album 999", (last.GetVisualDescendants().OfType<EntryCard>().Single().DataContext as AlbumEntry)?.Title);
        window.Close();
    });

    [Fact]
    public void NearTheEnd_TheNextPageLoads_AndItsCardsFollow() => Headless.Run(() =>
    {
        var (library, _) = Albums(200, "next");
        var (window, scroller, list) = Show(library);
        Assert.DoesNotContain(_catalog.LibraryCalls, c => c.What == "albums" && c.Token is not null);
        var height = scroller.Extent.Height;

        scroller.Offset = new Vector(0, scroller.Extent.Height);
        Settle(window);
        Assert.Single(_catalog.LibraryCalls, c => c.What == "albums" && c.Token is not null)
            .Complete(null, [.. Enumerable.Range(200, 100).Select(Album)]);
        Settle(window);

        Assert.Equal(300, list.ItemCount);
        Assert.True(scroller.Extent.Height > height + 500);
        window.Close();
    });

    [Fact]
    public void ArrowsHomeAndEnd_ReachEveryCard() => Headless.Run(() =>
    {
        var (window, scroller, list) = Show(Albums(1000).Library);
        var columns = Enumerable.Range(1, 20).First(i => list.ContainerFromIndex(i)!.Bounds.Y > 0);
        Focus(list, 1);

        for (var row = 1; row <= 12; row++)
        {
            // Down goes through a card's play button first, as it did.
            var from = Focused(window);
            for (var press = 0; press < 2 && Focused(window) == from; press++)
                Press(window, PhysicalKey.ArrowDown);
            Assert.True(InView(scroller, list.ContainerFromIndex(row * columns + int.Parse(Focused(window)!.Split(' ')[1]) % columns)!));
            Assert.Equal(row, int.Parse(Focused(window)!.Split(' ')[1]) / columns);
        }

        Press(window, PhysicalKey.End);
        Assert.Equal("Album 999", Focused(window));
        Assert.True(InView(scroller, list.ContainerFromIndex(999)!));

        Press(window, PhysicalKey.Home);
        Assert.Equal("Album 0", Focused(window));
        Assert.Equal(0, scroller.Offset.Y);
        window.Close();
    });

    [Fact]
    public void TheFocusedCard_StaysWhileThePageScrollsAway_AndTheArrowsGoOnFromIt() => Headless.Run(() =>
    {
        var (window, scroller, list) = Show(Albums(1000).Library);
        Focus(list, 0);

        scroller.Offset = new Vector(0, 20000);
        Settle(window);
        Assert.Equal("Album 0", Focused(window));
        Assert.Equal(0, list.ContainerFromIndex(0)!.Bounds.Y);

        Press(window, PhysicalKey.ArrowRight);
        if (Focused(window) == "Album 0") // its play button
            Press(window, PhysicalKey.ArrowRight);

        Assert.Equal("Album 1", Focused(window));
        Assert.True(scroller.Offset.Y < 100);
        window.Close();
    });

    [Fact]
    public void TheCards_AreInTheListsOrderForTabAndAScreenReader_AfterScrollingBackAndForth() => Headless.Run(() =>
    {
        var (window, scroller, list) = Show(Albums(1000).Library);
        foreach (var y in new[] { 3000, 1200, 9000, 8600, 0, 400 })
        {
            scroller.Offset = new Vector(0, y);
            Settle(window);
            var shown = list.ItemsPanelRoot!.Children.Where(c => c.IsVisible).Select(c => list.IndexFromContainer(c)).ToArray();
            Assert.Equal(shown.Order(), shown);
            Assert.Equal(Built(list), shown);
        }
        window.Close();
    });

    [Fact]
    public void ComingBack_ReturnsToWhereThePageWas() => Headless.Run(() =>
    {
        var (library, _) = Albums(1000);
        var (window, scroller, _) = Show(library);
        scroller.Offset = new Vector(0, 15000);
        Settle(window);
        // As navigation leaves a page: out of the tree, then without its view model.
        var left = (Control)window.Content!;
        window.Content = null;
        left.DataContext = null;
        Settle(window);
        window.Close();

        var (again, scrollerAgain, _) = Show(library);

        Assert.Equal(15000, scrollerAgain.Offset.Y);
        again.Close();
    });

    [Fact]
    public void AnotherTab_ShowsItsOwnCardsFromTheTop() => Headless.Run(() =>
    {
        var (library, _) = Albums(1000);
        var artists = library.Section(LibrarySectionKind.Artists);
        Load(artists, null, Enumerable.Range(0, 300).Select(i => new ArtistEntry { Title = "Artist " + i, BrowseId = "UC" + i }));
        var (window, scroller, list) = Show(library);
        scroller.Offset = new Vector(0, 15000);
        Settle(window);

        library.SelectedSection = artists;
        Settle(window);

        Assert.Equal(0, scroller.Offset.Y);
        Assert.All(Built(list), i => Assert.Equal(
            "Artist " + i, (list.ContainerFromIndex(i)!.GetVisualDescendants().OfType<EntryCard>().Single().DataContext as ArtistEntry)?.Title));
        window.Close();
    });

    private static (Window Window, ItemsControl List) Grid(Func<Panel> panel, ObservableCollection<string> items, double width)
    {
        var list = new ItemsControl
        {
            ItemsSource = items,
            ItemsPanel = new FuncTemplate<Panel?>(panel),
            ItemTemplate = new FuncDataTemplate<string>((_, _) =>
                new Border { Width = 176, Height = 250, [!Control.TagProperty] = new Avalonia.Data.Binding() }),
        };
        var window = new Window { Width = width, Height = 700, Content = new ScrollViewer { Content = list } };
        window.Show();
        Settle(window);
        return (window, list);
    }

    [Theory]
    [InlineData(150)]
    [InlineData(358)]
    [InlineData(1000)]
    [InlineData(3440)]
    public void TheCards_AreWhereAWrapPanelPutsThem(double width) => Headless.Run(() =>
    {
        ShellResources.Ensure();
        var items = new ObservableCollection<string>(Enumerable.Range(0, 100).Select(i => "" + i));
        var (window, list) = Grid(() => new VirtualizingCardPanel { ItemSpacing = 4, LineSpacing = 8 }, items, width);
        var (other, wrapped) = Grid(() => new WrapPanel { ItemSpacing = 4, LineSpacing = 8 }, items, width);

        Assert.Equal(wrapped.Bounds.Height, list.Bounds.Height);
        Assert.All(Built(list), i => Assert.Equal(
            wrapped.ContainerFromIndex(i)!.Bounds.Position, list.ContainerFromIndex(i)!.Bounds.Position));
        window.Close();
        other.Close();
    });

    [Fact]
    public void ChangesToTheList_ShowInTheCards() => Headless.Run(() =>
    {
        ShellResources.Ensure();
        var items = new ObservableCollection<string>(Enumerable.Range(0, 100).Select(i => "" + i));
        var (window, list) = Grid(() => new VirtualizingCardPanel { ItemSpacing = 4, LineSpacing = 8 }, items, 800);

        void Same()
        {
            Settle(window);
            Assert.NotEmpty(Built(list));
            Assert.All(Built(list), i => Assert.Equal(
                items[i], list.ContainerFromIndex(i)!.GetVisualDescendants().OfType<Border>().Single(b => b.Width == 176).Tag));
        }

        items.Insert(2, "new");
        Same();
        items.RemoveAt(0);
        Same();
        items[3] = "replaced";
        Same();
        items.Move(1, 6);
        Same();
        while (items.Count > 1)
            items.RemoveAt(items.Count - 1);
        Same();
        items.Clear();
        Settle(window);
        Assert.Empty(Built(list));
        items.Add("again");
        Same();
        window.Close();
    });
}
