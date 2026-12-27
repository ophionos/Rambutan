using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.Views;
using Rambutan.Core.Models;

namespace Rambutan.App.Tests;

/// <summary>Rows and shelf cards scrolled in take over the controls of those
/// scrolled out, and the list still acts as if all of them were there.</summary>
public sealed class RecyclingPanelTests
{
    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static (Window Window, ListBox List, ScrollViewer Scroller, Func<int> Made) Rows(
        ObservableCollection<string> items)
    {
        ShellResources.Ensure();
        var made = 0;
        var list = new ListBox
        {
            ItemsSource = items,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingRowPanel()),
            ItemTemplate = new FuncDataTemplate<string>((_, _) =>
            {
                made++;
                return new TextBlock { Height = 30, [!TextBlock.TextProperty] = new Avalonia.Data.Binding() };
            }, supportsRecycling: true), // as a DataTemplate in XAML does
        };
        var window = new Window { Width = 500, Height = 400, Content = list };
        window.Show();
        Settle(window);
        return (window, list, list.GetVisualDescendants().OfType<ScrollViewer>().First(), () => made);
    }

    private static ObservableCollection<string> Items(int count) => [.. Enumerable.Range(0, count).Select(i => "Row " + i)];

    private static string? TextOf(ListBox list, int index) =>
        list.ContainerFromIndex(index)?.GetVisualDescendants().OfType<TextBlock>().Single().Text;

    private static int[] Built(ItemsControl list) =>
        [.. Enumerable.Range(0, list.ItemCount).Where(i => list.ContainerFromIndex(i) is not null)];

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Settle(window);
    }

    [Fact]
    public void ScrollingThroughAList_BuildsNoRowsAnew_AndEachShowsItsOwnItem() => Headless.Run(() =>
    {
        var items = Items(1000);
        var (window, list, scroller, made) = Rows(items);
        // Halfway into a row and back once: as many rows as any position needs.
        scroller.Offset = new Vector(0, 15 * 30 + 7);
        Settle(window);
        var before = made();
        Assert.InRange(before, 8, 40);

        foreach (var y in new[] { 900, 1800, 15000, 14000, 40, 0, scroller.Extent.Height })
        {
            scroller.Offset = new Vector(0, y);
            Settle(window);
            Assert.All(Built(list), i => Assert.Equal(items[i], TextOf(list, i)));
        }

        Assert.InRange(made(), before, before + 2);
        Assert.Equal("Row 999", TextOf(list, 999));
        window.Close();
    });

    [Fact]
    public void ASelectedRow_StaysSelected_AndNoOtherLooksSelected_WhenItScrollsAway() => Headless.Run(() =>
    {
        var (window, list, scroller, _) = Rows(Items(1000));
        list.SelectedIndex = 2;
        Settle(window);

        foreach (var y in new[] { 9000, 20000, 3000 })
        {
            scroller.Offset = new Vector(0, y);
            Settle(window);
            Assert.Equal(2, list.SelectedIndex);
            Assert.DoesNotContain(Built(list), i => i != 2 && ((ListBoxItem)list.ContainerFromIndex(i)!).IsSelected);
        }
        scroller.Offset = default;
        Settle(window);

        Assert.True(((ListBoxItem)list.ContainerFromIndex(2)!).IsSelected);
        window.Close();
    });

    [Fact]
    public void TheKeys_ReachEveryRow() => Headless.Run(() =>
    {
        var (window, list, scroller, _) = Rows(Items(500));
        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);

        for (var i = 1; i <= 30; i++)
        {
            Press(window, PhysicalKey.ArrowDown);
            Assert.Equal(i, list.SelectedIndex);
            Assert.Same(list.ContainerFromIndex(i), window.FocusManager!.GetFocusedElement());
        }
        Press(window, PhysicalKey.End);
        Assert.Equal(499, list.SelectedIndex);
        Assert.Same(list.ContainerFromIndex(499), window.FocusManager!.GetFocusedElement());
        Press(window, PhysicalKey.ArrowUp);
        Assert.Equal(498, list.SelectedIndex);
        Press(window, PhysicalKey.Home);
        Assert.Equal(0, list.SelectedIndex);
        Assert.Equal(0, scroller.Offset.Y);
        window.Close();
    });

    [Fact]
    public void TheFocusedRow_KeepsTheFocus_WhileTheListScrollsAway() => Headless.Run(() =>
    {
        var (window, list, scroller, _) = Rows(Items(500));
        var row = list.ContainerFromIndex(1)!;
        row.Focus(NavigationMethod.Tab);

        scroller.Offset = new Vector(0, 9000);
        Settle(window);
        Assert.Same(row, window.FocusManager!.GetFocusedElement());
        Press(window, PhysicalKey.ArrowDown);

        Assert.Same(list.ContainerFromIndex(2), window.FocusManager!.GetFocusedElement());
        Assert.True(scroller.Offset.Y < 200);
        window.Close();
    });

    [Fact]
    public void ChangesToTheList_ShowInTheRows_InTheirOrder() => Headless.Run(() =>
    {
        var items = Items(100);
        var (window, list, scroller, _) = Rows(items);
        scroller.Offset = new Vector(0, 600);

        void Same()
        {
            Settle(window);
            Assert.NotEmpty(Built(list));
            Assert.All(Built(list), i => Assert.Equal(items[i], TextOf(list, i)));
            var shown = list.ItemsPanelRoot!.Children.Where(c => c.IsVisible).Select(list.IndexFromContainer).ToArray();
            Assert.Equal(Built(list), shown);
        }

        Same();
        items.Insert(0, "first");
        Same();
        items.RemoveAt(25);
        Same();
        items[26] = "replaced";
        Same();
        items.Move(24, 30);
        Same();
        items.Move(90, 24);
        Same();
        while (items.Count > 3)
            items.RemoveAt(0);
        Same();
        items.Clear();
        Settle(window);
        Assert.Empty(Built(list));
        items.Add("again");
        Same();
        window.Close();
    });

    private static (Window Window, List<ShelfView> Shelves, ScrollViewer Page) Shelves(int shelves, int cards)
    {
        ShellResources.Ensure();
        AccessibleNames.Install();
        var views = Enumerable.Range(0, shelves).Select(s => new ShelfView
        {
            DataContext = new Shelf("Shelf " + s, [.. Enumerable.Range(0, cards).Select(i => FakeCatalog.Entry($"{s}-{i}"))]),
        }).ToList();
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        stack.Children.AddRange(views);
        var page = new ScrollViewer { Content = stack };
        var window = new Window { Width = 800, Height = 600, Content = page };
        window.Show();
        Settle(window);
        return (window, views, page);
    }

    private static int Cards(ShelfView shelf) => shelf.GetVisualDescendants().OfType<EntryCard>().Count(c => c.IsEffectivelyVisible);

    [Fact]
    public void AShelfOutOfView_BuildsOneCard_AndItsRowOnceItComesIn() => Headless.Run(() =>
    {
        var (window, shelves, page) = Shelves(shelves: 10, cards: 30);

        Assert.InRange(Cards(shelves[0]), 3, 8);
        Assert.InRange(Cards(shelves[9]), 0, 1);
        Assert.Equal(shelves[0].Bounds.Height, shelves[9].Bounds.Height);

        page.Offset = new Vector(0, page.Extent.Height);
        Settle(window);
        Assert.InRange(Cards(shelves[9]), 3, 8);
        window.Close();
    });

    [Fact]
    public void TheArrowKeysAndEnd_ReachEveryCardOfAShelf() => Headless.Run(() =>
    {
        var (window, shelves, _) = Shelves(shelves: 1, cards: 30);
        var list = shelves[0].GetVisualDescendants().OfType<ItemsControl>().First();
        string? Focused() => ((window.FocusManager!.GetFocusedElement() as StyledElement)?.DataContext as CatalogEntry)?.Title;
        list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("card"))
            .Focus(NavigationMethod.Tab);

        for (var i = 1; i < 30; i++)
        {
            // Right goes through a card's play button first.
            var from = Focused();
            for (var press = 0; press < 2 && Focused() == from; press++)
                Press(window, PhysicalKey.ArrowRight);
            Assert.Equal($"0-{i}", Focused());
        }
        Press(window, PhysicalKey.Home);
        Assert.Equal("0-0", Focused());
        Press(window, PhysicalKey.End);
        Assert.Equal("0-29", Focused());
        window.Close();
    });

    [Theory]
    [InlineData(new int[0], new bool[0])]
    [InlineData(new[] { 1, 2, 3 }, new[] { true, true, true })]
    [InlineData(new[] { 9, 1, 2, 3 }, new[] { false, true, true, true })]
    [InlineData(new[] { 1, 2, 0, 3 }, new[] { true, true, false, true })]
    public void OnlyTheRowsOutOfOrder_AreMoved(int[] places, bool[] stay) =>
        Assert.Equal(stay, RecyclingPanel.LongestIncreasing(places));
}
