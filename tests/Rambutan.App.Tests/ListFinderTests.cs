using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Collections;
using Rambutan.App.ViewModels;
using Rambutan.Core.Catalog;
using Rambutan.Core.Lists;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Queue;

namespace Rambutan.App.Tests;

/// <summary>Filtering and sorting a page's long list: what shows, what plays,
/// the pages it loads for it, and what it says when nothing matches.</summary>
public sealed class ListFinderTests : IDisposable
{
    private readonly FakeCatalog _catalog = new();
    private readonly QueueModel _queue = new();
    private readonly PlaybackCoordinator _coordinator;
    private readonly ToastHostViewModel _toasts = new(new ManualClock().Schedule);

    public ListFinderTests() => _coordinator = FakePlayback.Coordinator(_queue);

    public void Dispose() => _coordinator.Dispose();

    private static TrackInfo Song(string title, string artist = "Artist") => new()
    {
        VideoId = "id-" + title, Title = title, Artists = [new ArtistRef(artist)], SetVideoId = "set-" + title,
    };

    private static PlaylistPage Page(string? next, params string[] titles) => new()
    {
        PlaylistId = "PLmine", Title = "Mine", IsEditable = true,
        Tracks = titles.Select(t => Song(t)).ToArray(),
        Continuation = next is null ? null : new ContinuationToken(next),
    };

    private async Task<PlaylistPageViewModel> OpenAsync(string? next, params string[] titles)
    {
        _catalog.Playlist = Page(next, titles);
        var actions = new TrackActionsViewModel(_catalog, null!, null!, new TrackRatings(_catalog), _toasts);
        var page = new PlaylistPageViewModel(_catalog, _coordinator, null!, actions, "PLmine");
        await page.LoadAsync();
        return page;
    }

    private static string[] Shown(PlaylistPageViewModel page) => page.Find.Shown.Select(t => t.Title).ToArray();

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public Task AFilter_ShowsTheMatches_WithTheirPlaceInThePlaylist() => Headless.RunAsync(async () =>
    {
        var page = await OpenAsync(null, "Café one", "Two", "Cafe three");
        Assert.Same(page.Tracks, page.Find.Shown);

        page.Find.Text = "cafe";
        await page.Find.Settled;

        Assert.Equal(["Café one", "Cafe three"], Shown(page));
        Assert.Equal([1, 3], page.Find.Numbers!);
        Assert.Equal("2 of 3 shown", page.Find.Status);
        Assert.Equal(3, page.Tracks.Count);

        page.Find.ClearCommand.Execute(null);

        Assert.Same(page.Tracks, page.Find.Shown);
        Assert.Null(page.Find.Numbers);
        Assert.Equal("", page.Find.Status);
    });

    [Fact]
    public Task PlayAndARow_PlayWhatIsShown_InItsOrder() => Headless.RunAsync(async () =>
    {
        var page = await OpenAsync(null, "c song", "other", "a song", "b song");
        page.Find.Text = "song";
        page.Find.Sort = ListSort.Title;
        await page.Find.Settled;

        await page.PlayAllCommand.ExecuteAsync(null);
        Assert.Equal(["a song", "b song", "c song"], _queue.Items.Select(t => t.Title));
        Assert.Equal(0, _queue.CurrentIndex);

        await page.PlayFromCommand.ExecuteAsync(page.Find.Shown[2]);
        Assert.Equal(2, _queue.CurrentIndex);

        await page.ShuffleCommand.ExecuteAsync(null);
        Assert.Equal(["a song", "b song", "c song"], _queue.Items.Select(t => t.Title).Order());
    });

    [Fact]
    public Task Reordering_IsOffWhileFilteredOrSorted_AndTheHelpSaysSo() => Headless.RunAsync(async () =>
    {
        var page = await OpenAsync(null, "b", "a");
        Assert.NotNull(page.DragReorderCommand);
        var help = page.ListHelp;

        page.Find.Sort = ListSort.Title;

        Assert.Null(page.DragReorderCommand);
        Assert.False(page.ReorderCommand.CanExecute(new ReorderRequest(0, 1)));
        Assert.NotEqual(help, page.ListHelp);

        page.Find.Sort = ListSort.Default;

        Assert.NotNull(page.DragReorderCommand);
        Assert.Equal(help, page.ListHelp);
    });

    [Fact]
    public Task RemovingAFilteredRow_TakesItOut_AndKeepsTheOthersInTheList() => Headless.RunAsync(async () =>
    {
        var page = await OpenAsync(null, "song 1", "x", "song 2", "song 3");
        page.Find.Text = "song";
        await page.Find.Settled;
        var shown = page.Find.Shown;

        await page.RemoveTrackCommand.ExecuteAsync(shown[1]);
        await page.Find.Settled;

        // The same list, edited: a new one would lose the focus and the scroll position.
        Assert.Same(shown, page.Find.Shown);
        Assert.Equal(["song 1", "song 3"], Shown(page));
        Assert.Equal([1, 3], page.Find.Numbers!);
        Assert.Equal(["song 1", "x", "song 3"], page.Tracks.Select(t => t.Title));
    });

    [Fact]
    public Task AFilter_LoadsThePagesLeft_AndSaysNothingFoundOnlyAfterThem() => Headless.RunAsync(async () =>
    {
        var pages = new List<TaskCompletionSource<PlaylistPage>>();
        _catalog.PlaylistMore = _ =>
        {
            pages.Add(new());
            return pages[^1].Task;
        };
        var page = await OpenAsync("2", "one");

        page.Find.Text = "nowhere";
        await page.Find.Settled;

        Assert.Single(pages);
        Assert.True(page.Find.IsLooking);
        Assert.False(page.Find.IsNothing);
        Assert.Equal("Loading the rest of the list…", page.Find.Status);

        pages[0].SetResult(Page("3", "two"));
        await Until(() => pages.Count == 2);
        await page.Find.Settled;
        Assert.True(page.Find.IsLooking);
        Assert.False(page.Find.IsNothing);

        pages[1].SetResult(Page(null, "three"));
        await Until(() => !page.Find.IsLoadingRest);
        await page.Find.Settled;
        Assert.True(page.Find.IsNothing);
        Assert.False(page.Find.IsLooking);
        Assert.Equal("0 of 3 shown", page.Find.Status);
        Assert.False(page.Find.HasShown);
    });

    [Fact]
    public Task AMatchOnTheLastPage_IsNeverNothingFound() => Headless.RunAsync(async () =>
    {
        var next = new TaskCompletionSource<PlaylistPage>();
        _catalog.PlaylistMore = _ => next.Task;
        var page = await OpenAsync("2", "one");
        var saidNothing = false;
        page.Find.PropertyChanged += (_, _) => saidNothing |= page.Find.IsNothing || page.Find.IsNothingLoaded;

        page.Find.Text = "two";
        await page.Find.Settled;
        next.SetResult(Page(null, "two"));
        await Until(() => page.Find.HasShown);

        Assert.Equal(["two"], Shown(page));
        Assert.False(saidNothing);
    });

    [Fact]
    public Task AFailedPage_StopsTheLoad_AndTryAgainGoesOn() => Headless.RunAsync(async () =>
    {
        var fail = true;
        _catalog.PlaylistMore = token => fail
            ? Task.FromException<PlaylistPage>(new HttpRequestException("offline"))
            : Task.FromResult(token.Value == "2" ? Page("3", "two") : Page(null, "target"));
        var page = await OpenAsync("2", "one");

        page.Find.Text = "target";
        await Until(() => page.LoadError is not null && !page.Find.IsLoadingRest);
        await page.Find.Settled;
        Assert.True(page.Find.IsNothingLoaded);
        Assert.False(page.Find.IsNothing);

        fail = false;
        page.LoadMoreCommand.Execute(null);
        await Until(() => page.Find.HasShown);

        Assert.Equal(["target"], Shown(page));
        Assert.Null(page.LoadError);
        Assert.False(page.HasMore);
    });

    [Fact]
    public Task LeavingThePageOrClearing_StopsLoading_AndComingBackGoesOn() => Headless.RunAsync(async () =>
    {
        var pages = new List<TaskCompletionSource<PlaylistPage>>();
        _catalog.PlaylistMore = _ =>
        {
            pages.Add(new());
            return pages[^1].Task;
        };
        var page = await OpenAsync("2", "one");
        page.Find.Sort = ListSort.Title;
        Assert.Single(pages);

        page.OnHidden();
        pages[0].SetResult(Page("3", "two"));
        await Until(() => page.Tracks.Count == 2);
        await Task.Delay(50);
        Assert.Single(pages);

        page.OnShown();
        await Until(() => pages.Count == 2);

        page.Find.Sort = ListSort.Default;
        Assert.False(page.Find.IsLoadingRest);
        pages[1].SetResult(Page("4", "three"));
        await Until(() => page.Tracks.Count == 3);
        await Task.Delay(50);
        Assert.Equal(2, pages.Count);
        Assert.Same(page.Tracks, page.Find.Shown);
    });

    [Fact]
    public Task DownloadAll_TakesTheWholePlaylist_WhileAFilterLoadsIt() => Headless.RunAsync(async () =>
    {
        // Both need every page, and each page is asked for once.
        var asked = new List<string>();
        _catalog.PlaylistMore = async token =>
        {
            asked.Add(token.Value);
            await Task.Delay(20);
            return token.Value == "2" ? Page("3", "two") : Page(null, "three");
        };
        var page = await OpenAsync("2", "one");

        page.Find.Text = "one";
        await page.DownloadAllCommand.ExecuteAsync(null);

        Assert.Equal(["2", "3"], asked);
        Assert.Equal(3, page.Tracks.Count);
    });

    [Fact]
    public Task TheLibrarysSongs_FilterAndPlayWhatIsShown() => Headless.RunAsync(async () =>
    {
        var library = new LibraryPageViewModel(_catalog, null!, null!, _coordinator);
        library.SelectedSection = library.Songs;
        foreach (var title in new[] { "b song", "other", "a song" })
            library.Songs.Items.Add(new SongEntry { Title = title, Track = Song(title) });

        library.Songs.Find.Text = "song";
        library.Songs.Find.Sort = ListSort.Title;
        await library.Songs.Find.Settled;
        await library.PlaySongCommand.ExecuteAsync(library.Songs.Find.Shown[1]);

        Assert.Equal(["a song", "b song"], _queue.Items.Select(t => t.Title));
        Assert.Equal(1, _queue.CurrentIndex);
        Assert.False(library.Playlists.Find.IsActive);
    });

    [Fact]
    public Task History_KeepsTheHeadingsOfTheRowsShown() => Headless.RunAsync(async () =>
    {
        var library = new LibraryPageViewModel(_catalog, null!, null!, _coordinator);
        library.SelectedSection = library.History;
        foreach (var (title, played) in new[] { ("a", "Today"), ("b", "Yesterday"), ("ab", "Last week") })
            library.History.Items.Add(new HistoryEntry { Title = title, Track = Song(title, ""), Played = played });

        library.History.Find.Text = "b";
        await library.History.Find.Settled;

        Assert.False(library.History.Find.CanSort);
        Assert.Equal(["Yesterday", "b", "Last week", "ab"], library.History.HistoryRows
            .Select(r => r is HistoryHeading heading ? heading.Played : ((HistoryEntry)r).Title));
    });

    [Fact]
    public Task FiveThousandRows_AreReplacedInOneChange() => Headless.RunAsync(async () =>
    {
        var rows = new ObservableCollection<TrackInfo>(Enumerable.Range(0, 5000).Select(i => Song("song " + i)));
        var find = new ListFinder<TrackInfo>(rows, PlaylistPageViewModel.KeysOf, PlaylistPageViewModel.SongSorts);
        var changes = 0;
        find.PropertyChanged += (_, e) => changes += e.PropertyName == "Shown" ? 1 : 0;

        find.Text = "song 49";
        await find.Settled;

        Assert.Equal(1, changes);
        Assert.Equal(199, find.Shown.Count);
    });

    [Theory]
    [InlineData("abcd", "abXcdY", true)]
    [InlineData("abcd", "ad", true)]
    [InlineData("abcd", "XbYZ", true)]
    [InlineData("", "ab", true)]
    [InlineData("ab", "", true)]
    [InlineData("abc", "cab", false)]
    public void TryEdit_KeepsTheRowsThatStay_UnlessTheyChangedPlaces(string from, string to, bool edits)
    {
        var rows = (from + to).Distinct().ToDictionary(c => c, c => c.ToString());
        var shown = new AvaloniaList<string>(from.Select(c => rows[c]));
        var resets = 0;
        shown.CollectionChanged += (_, e) => resets += e.Action == NotifyCollectionChangedAction.Reset ? 1 : 0;

        Assert.Equal(edits, ListFinder<string>.TryEdit(shown, to.Select(c => rows[c]).ToList()));
        Assert.Equal(edits ? to : from, string.Concat(shown));
        Assert.Equal(0, resets);
    }
}
