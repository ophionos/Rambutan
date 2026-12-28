using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rambutan.App.Controls;
using Rambutan.App.ViewModels;
using Rambutan.App.Views;
using Rambutan.Core.Lists;
using Rambutan.Core.Models;

namespace Rambutan.App.Tests;

/// <summary>The filter field at the head of a long list: Ctrl+F to it, Esc and
/// Down out of it, and the rows and the hero while it filters.</summary>
public class FindBarTests
{
    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private sealed record Rig(MainWindow Window, MainViewModel Vm, PlaylistPageViewModel Page, FindBar Bar, TextBox Field, ListBox List)
    {
        public object? Focused => Window.FocusManager!.GetFocusedElement();

        public ListBoxItem? FocusedRow => Focused as ListBoxItem;

        public async Task TypeAsync(string text)
        {
            Window.KeyTextInput(text);
            await Page.Find.Settled;
            Settle(Window);
        }

        public async Task PressAsync(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, physical, null);
            await Page.Find.Settled;
            await Task.Yield();
            Settle(Window);
        }

        public string?[] RowNumbers => List.GetRealizedContainers()
            .OrderBy(List.IndexFromContainer)
            .Select(c => c.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("tracknumber")).Text)
            .ToArray();
    }

    private static async Task<Rig> ShowAsync(int count = 120)
    {
        AccessibleNames.Install();
        ShellResources.Ensure();
        var catalog = new FakeCatalog
        {
            Playlist = new Core.Models.PlaylistPage
            {
                PlaylistId = "PL1", Title = "Road trip",
                Tracks = Enumerable.Range(1, count)
                    .Select(i => new TrackInfo { VideoId = $"v{i}", Title = $"Song {i}", Artists = [new ArtistRef("Artist")] })
                    .ToList(),
            },
        };
        var page = new PlaylistPageViewModel(catalog, null!, null!, null!, "PL1");
        await page.LoadAsync();
        var vm = new MainViewModel();
        vm.Navigation.GoTo(page, NavSection.None);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        Settle(window);
        var view = window.GetVisualDescendants().OfType<Views.PlaylistPage>().Single();
        var bar = view.GetVisualDescendants().OfType<FindBar>().Single();
        return new Rig(window, vm, page, bar,
            bar.GetVisualDescendants().OfType<TextBox>().Single(),
            view.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "TrackList"));
    }

    [Fact]
    public Task InANarrowWindow_TheCountHasRoom() => Headless.RunAsync(async () =>
    {
        var rig = await ShowAsync(140);
        rig.Window.Width = 640;
        Settle(rig.Window);
        rig.Field.Focus();
        var width = rig.Field.Bounds.Width;
        await rig.TypeAsync("Song 1");

        var status = rig.Bar.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("headermeta"));
        Assert.Equal(width, rig.Field.Bounds.Width);
        Assert.Equal("60 of 140 shown", status.Text);
        Assert.True(status.Bounds.Width >= status.DesiredSize.Width - status.Margin.Left - 1);
        Assert.False(status.TextLayout.TextLines[0].HasCollapsed);
        rig.Window.Close();
    });

    [Fact]
    public Task CtrlF_FiltersThePage_AndTheKeysLeadToTheListAndBack() => Headless.RunAsync(async () =>
    {
        var rig = await ShowAsync();

        await rig.PressAsync(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        Assert.Same(rig.Field, rig.Focused);
        Assert.Same(rig.Page, rig.Vm.Navigation.Current);

        await rig.TypeAsync("song 11");
        Assert.Equal(11, rig.List.ItemCount);
        Assert.Equal(["11", "110", "111"], rig.RowNumbers.Take(3));
        Assert.Same(rig.Field, rig.Focused);

        // Down goes to the first match.
        await rig.PressAsync(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Song 11", (rig.FocusedRow?.DataContext as TrackInfo)?.Title);

        // Ctrl+F again; Esc clears, and the second one goes to the list.
        await rig.PressAsync(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await rig.PressAsync(Key.Escape, PhysicalKey.Escape);
        Assert.Equal("", rig.Page.Find.Text);
        Assert.Equal(120, rig.List.ItemCount);
        Assert.Same(rig.Field, rig.Focused);
        Assert.Equal(["1", "2", "3"], rig.RowNumbers.Take(3));

        await rig.PressAsync(Key.Escape, PhysicalKey.Escape);
        Assert.NotNull(rig.FocusedRow);
        rig.Window.Close();
    });

    [Fact]
    public Task CtrlF_WithoutAFilterOnThePage_OpensSearch() => Headless.RunAsync(async () =>
    {
        var rig = await ShowAsync(count: 0);
        var searched = false;
        rig.Vm.Navigation.PropertyChanged += (_, _) => searched |= rig.Vm.Navigation.Section == NavSection.Search;

        await rig.PressAsync(Key.F, PhysicalKey.F, RawInputModifiers.Control);

        Assert.True(searched);
        rig.Window.Close();
    });

    [Fact]
    public Task TheListGoesToItsTop_AndTheBarStaysUpWhileFiltering() => Headless.RunAsync(async () =>
    {
        var rig = await ShowAsync();
        var hero = rig.Window.GetVisualDescendants().OfType<CollapsingHero>().Single();
        var scroll = (ScrollViewer)rig.List.Scroll!;
        scroll.Offset = new Vector(0, 2000);
        Settle(rig.Window);
        Assert.True(hero.IsCollapsed);

        await rig.PressAsync(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await rig.TypeAsync("song");

        Assert.Equal(0, scroll.Offset.Y);
        Assert.True(hero.IsCollapsed);
        Assert.Same(rig.Field, rig.Focused);

        await rig.PressAsync(Key.Escape, PhysicalKey.Escape);
        Assert.False(hero.IsCollapsed);
        rig.Window.Close();
    });

    [Fact]
    public Task TheSortButton_NamesTheOrder_AndItsMenuSetsIt() => Headless.RunAsync(async () =>
    {
        var rig = await ShowAsync(count: 12);
        var button = rig.Bar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SortButton");
        Assert.Equal("Sort: Default order", AutomationProperties.GetName(button));

        var entries = rig.Bar.BuildSorts();
        Assert.Equal(["Default order"], entries.Where(m => m.IsChecked).Select(m => m.Header));
        entries.Single(m => (string?)m.Header == "Title").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await rig.Page.Find.Settled;
        Settle(rig.Window);

        Assert.Equal(ListSort.Title, rig.Page.Find.Sort);
        Assert.Equal("Sort: Title", AutomationProperties.GetName(button));
        Assert.Equal(["1", "10", "11"], rig.RowNumbers.Take(3));
        rig.Window.Close();
    });

    [Fact]
    public Task WithNoMatch_ThePageSaysSo_AndOffersToClear() => Headless.RunAsync(async () =>
    {
        var rig = await ShowAsync();
        await rig.PressAsync(Key.F, PhysicalKey.F, RawInputModifiers.Control);
        await rig.TypeAsync("nowhere");

        var outcome = rig.Window.GetVisualDescendants().OfType<FindOutcome>().Single();
        var clear = Assert.Single(outcome.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible);
        clear.Command!.Execute(null);
        Settle(rig.Window);

        Assert.Equal(120, rig.List.ItemCount);
        Assert.DoesNotContain(outcome.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible);
        rig.Window.Close();
    });
}
