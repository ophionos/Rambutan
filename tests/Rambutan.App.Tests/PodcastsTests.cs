using System.Net;
using System.Text;
using Rambutan.App.Services;
using Rambutan.App.ViewModels;
using Rambutan.Core.Catalog;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Queue;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Podcasts;
using Rambutan.Spoken.Tests;

namespace Rambutan.App.Tests;

/// <summary>The podcasts' pages over a fake web: what they show, what they ask for, and
/// that nothing is asked while podcasts are off.</summary>
public sealed class PodcastsTests : IDisposable
{
    private const string FeedA = "https://a.example/feed.xml";
    private const string FeedB = "https://b.example/feed.xml";

    private readonly string _folder = Directory.CreateTempSubdirectory("rambutan-podcasts").FullName;
    private readonly FakeWeb _web = new();
    private readonly QueueModel _queue = new();
    private readonly SpokenPlaces _places;
    private readonly PlaybackCoordinator _coordinator;
    private readonly NavigationService _navigation;
    private readonly ToastHostViewModel _toasts = new(new ManualClock().Schedule);
    private readonly TrackActionsViewModel _tracks;
    private readonly PodcastService _podcasts;
    private readonly PodcastActionsViewModel _actions;
    private readonly PodcastsPageViewModel _page;

    public PodcastsTests()
    {
        _places = new SpokenPlaces(new MemoryPlaces());
        _coordinator = FakePlayback.Coordinator(_queue);
        var catalog = new FakeCatalog();
        _tracks = new TrackActionsViewModel(catalog, _queue, _coordinator, new TrackRatings(catalog), _toasts);
        _navigation = new NavigationService(catalog, null!, _tracks);
        _podcasts = PodcastService.Create(_folder, "1.0", _places, () => [], PodcastTexts.Problem, _web);
        _actions = new PodcastActionsViewModel(_podcasts, _places, _coordinator, _tracks, _navigation, action => action());
        _page = new PodcastsPageViewModel(_actions);
        _navigation.PodcastsPage = () => _page;
        _web[FeedA] = _ => FakeWeb.Text(Feeds.Of("Show A", "a3", "a2", "a1"));
        _web[FeedB] = _ => FakeWeb.Text(Feeds.Of("Show B", "b1"));
    }

    public void Dispose()
    {
        _podcasts.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string LastToast => _toasts.Toasts[^1].Message;

    private async Task OnAsync()
    {
        _podcasts.SetEnabled(true);
        await _podcasts.Library.Loaded;
    }

    private async Task<PodcastShowPageViewModel> ShowPageAsync(string feed)
    {
        _actions.OpenShow(feed);
        var page = Assert.IsType<PodcastShowPageViewModel>(_navigation.Current);
        await Feeds.Until(() => !page.IsLoading);
        return page;
    }

    // ---- Off ----

    [Fact]
    public async Task While_off_nothing_opens_and_nothing_is_asked()
    {
        _actions.OpenShow(FeedA);
        _actions.OpenEpisode(SpokenIds.Podcast("0a", "01"));
        await Task.Delay(50);

        Assert.Null(_navigation.Current);
        Assert.Empty(_web.Requests);
        Assert.True(_podcasts.HidesCover("podcast:0a:01"));
        Assert.False(_podcasts.HidesCover("dQw4w9WgXcQ"));
        Assert.Null(_podcasts.Shown(new TrackInfo { VideoId = "podcast:0a:01", Title = "x", Artists = [], ThumbnailUrl = "https://a.example/c.jpg" }).ThumbnailUrl);
    }

    [Fact]
    public async Task Turned_off_its_pages_leave_the_history_and_Home_shows_in_place_of_one()
    {
        await OnAsync();
        var home = new Page();
        _navigation.GoTo(home, NavSection.Home);
        _navigation.OpenAlbum("MPREb_a");
        var album = _navigation.Current;
        await ShowPageAsync(FeedA);
        var settings = new Page();
        _navigation.GoTo(settings, NavSection.Settings);

        _navigation.RemovePages(p => p is PodcastShowPageViewModel);

        Assert.Same(settings, _navigation.Current);
        _navigation.Back();
        Assert.Same(album, _navigation.Current);
        _navigation.Back();
        Assert.Same(home, _navigation.Current);
        Assert.False(_navigation.CanGoBack);
    }

    // ---- The root page ----

    [Fact]
    public async Task With_nothing_followed_the_page_is_empty_and_asks_nothing()
    {
        await OnAsync();
        _navigation.GoPodcasts();
        await Feeds.Until(() => _page.IsEmpty);
        Assert.Empty(_web.Requests);
        Assert.False(_page.RefreshCommand.CanExecute(null));
        Assert.False(_page.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_followed_show_brings_its_card_and_latest_episodes()
    {
        await OnAsync();
        _navigation.GoPodcasts();
        Assert.True(await _actions.FollowAsync(FeedA));

        Assert.Equal("Show A", Assert.Single(_page.Shows).Title);
        Assert.Equal(["a3", "a2", "a1"], _page.Latest.Select(r => r.Title));
        Assert.Contains("Show A", LastToast);
        Assert.False(_page.IsEmpty);
    }

    [Fact]
    public async Task A_change_keeps_the_rows_so_the_focus_stays()
    {
        await OnAsync();
        _navigation.GoPodcasts();
        await _actions.FollowAsync(FeedA);
        var before = _page.Latest;

        _places.MarkFinished(before[0].Id, null);

        Assert.Same(before, _page.Latest);
        Assert.True(before[0].IsFinished);
    }

    [Fact]
    public async Task Words_ask_the_directory_only_once_searched_for()
    {
        const string search = "https://itunes.apple.com/";
        await OnAsync();
        _navigation.GoPodcasts();
        _page.Query = "tea";
        await Task.Delay(30);
        Assert.Empty(_web.Requests);

        await _page.SearchCommand.ExecuteAsync(null);

        Assert.StartsWith(search, Assert.Single(_web.Requests).RequestUri!.AbsoluteUri);
        Assert.True(_page.IsSearchOpen);
        // The fake web answers 404.
        Assert.NotNull(_page.SearchError);
        Assert.False(_page.IsSearching);

        _page.CloseSearchCommand.Execute(null);
        Assert.False(_page.IsSearchOpen);
        Assert.Null(_page.SearchError);
        Assert.Equal("", _page.Query);
    }

    [Fact]
    public async Task A_pasted_feed_opens_its_show_and_asks_only_that_server()
    {
        await OnAsync();
        _navigation.GoPodcasts();
        _page.Query = FeedA;
        await _page.SearchCommand.ExecuteAsync(null);

        var show = Assert.IsType<PodcastShowPageViewModel>(_navigation.Current);
        await Feeds.Until(() => show.IsLoaded);
        Assert.Equal("Show A", show.Title);
        Assert.False(show.IsFollowed);
        Assert.All(_web.Requests, r => Assert.Equal("a.example", r.RequestUri!.Host));
    }

    [Fact]
    public async Task An_import_says_what_was_followed_and_what_was_not()
    {
        await OnAsync();
        _navigation.GoPodcasts();
        await _actions.FollowAsync(FeedA);
        _page.PickImportFile = () => Task.FromResult<Stream?>(new MemoryStream(Encoding.UTF8.GetBytes(
            $"<opml><body><outline text='A' xmlUrl='{FeedA}'/><outline text='B' xmlUrl='{FeedB}'/>" +
            "<outline text='Gone' xmlUrl='https://c.example/feed'/></body></opml>")));

        await _page.ImportCommand.ExecuteAsync(null);

        Assert.Equal(2, _page.Shows.Count);
        Assert.StartsWith("Gone", Assert.Single(_page.ImportFailures));
        Assert.True(_page.ShowsImport);
        Assert.False(_page.IsImporting);

        _page.DismissImportCommand.Execute(null);
        Assert.False(_page.ShowsImport);
    }

    [Fact]
    public async Task A_file_that_is_no_list_says_so_and_follows_nothing()
    {
        await OnAsync();
        _page.PickImportFile = () => Task.FromResult<Stream?>(new MemoryStream("not xml"u8.ToArray()));
        await _page.ImportCommand.ExecuteAsync(null);
        Assert.False(string.IsNullOrEmpty(LastToast));
        Assert.False(_page.ShowsImport);
        Assert.Empty(_web.Requests);
    }

    // ---- A show's page ----

    [Fact]
    public async Task A_show_filters_sorts_and_names_what_Play_plays()
    {
        await OnAsync();
        var page = await ShowPageAsync(FeedA);
        Assert.Equal(["a3", "a2", "a1"], page.Rows.Select(r => r.Title));
        Assert.Equal("a3", page.Next!.Title);

        _places.MarkFinished(page.Rows[0].Id, null);
        Assert.Equal("a2", page.Next!.Title);
        page.Filter = EpisodeFilter.Unplayed;
        Assert.Equal(["a2", "a1"], page.Rows.Select(r => r.Title));

        page.ToggleSortCommand.Execute(null);
        Assert.Equal(["a1", "a2"], page.Rows.Select(r => r.Title));
        Assert.Equal("a1", page.Next!.Title);

        page.Filter = EpisodeFilter.Downloaded;
        Assert.True(page.ShowsNoEpisodes);
    }

    [Fact]
    public async Task Oldest_first_queues_the_episodes_after_it_and_newest_first_only_the_one()
    {
        await OnAsync();
        var page = await ShowPageAsync(FeedA);
        await page.PlayCommand.ExecuteAsync(page.Rows[1]);
        Assert.Equal(["a2"], _queue.Items.Select(t => t.Title));

        page.ToggleSortCommand.Execute(null);
        await page.PlayCommand.ExecuteAsync(page.Rows[0]);
        Assert.Equal(["a1", "a2", "a3"], _queue.Items.Select(t => t.Title));
    }

    [Fact]
    public async Task A_feed_that_fails_shows_an_error_and_Try_again_reads_it()
    {
        await OnAsync();
        _web[FeedA] = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        var page = await ShowPageAsync(FeedA);
        Assert.NotNull(page.LoadError);
        Assert.False(page.IsLoaded);

        _web[FeedA] = _ => FakeWeb.Text(Feeds.Of("Show A", "a1"));
        await page.LoadCommand.ExecuteAsync(null);
        Assert.Null(page.LoadError);
        Assert.Single(page.Rows);
    }

    [Fact]
    public async Task Unfollowing_offers_Undo_which_brings_the_show_back()
    {
        await OnAsync();
        var page = await ShowPageAsync(FeedA);
        await page.ToggleFollowCommand.ExecuteAsync(null);
        Assert.True(page.IsFollowed);

        await page.ToggleFollowCommand.ExecuteAsync(null);
        Assert.False(page.IsFollowed);
        Assert.Empty(_podcasts.Library.Shows);

        _toasts.Toasts[^1].ActCommand.Execute(null);
        await Feeds.Until(() => page.IsFollowed);
        Assert.Single(_podcasts.Library.Shows);
    }

    // ---- An episode ----

    [Fact]
    public async Task An_episode_shows_its_notes_and_marks_it_played()
    {
        await OnAsync();
        var show = await ShowPageAsync(FeedA);
        _actions.OpenEpisode(show.Rows[0].Id);
        var page = Assert.IsType<EpisodePageViewModel>(_navigation.Current);
        await Feeds.Until(() => page.Notes is not null);
        Assert.Equal("Notes of a3", page.Notes);
        Assert.Equal("Show A", page.ShowTitle);

        page.ToggleMarkCommand.Execute(null);
        Assert.True(page.Row!.IsFinished);
        page.ToggleMarkCommand.Execute(null);
        Assert.False(page.Row.IsFinished);
    }

    [Fact]
    public async Task An_episode_nothing_is_kept_of_says_so()
    {
        await OnAsync();
        _actions.OpenEpisode(SpokenIds.Podcast("00000000000000aa", "00000000000000bb"));
        var page = Assert.IsType<EpisodePageViewModel>(_navigation.Current);
        await Feeds.Until(() => page.IsGone);
        Assert.False(page.IsLoading);
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task The_menu_leaves_out_the_page_it_is_on_and_offers_a_download_only_of_a_followed_show()
    {
        await OnAsync();
        var page = await ShowPageAsync(FeedA);
        var track = page.Rows[0].Track;
        string[] Labels() => [.. _actions.MenuFor(track, new TrackMenuExtras())!.SelectMany(g => g).Select(e => e.Header)];

        var unfollowed = Labels();
        Assert.DoesNotContain(Localization.Strings.Get("podcasts.menu.goToShow"), unfollowed);
        Assert.Contains(Localization.Strings.Get("podcasts.menu.details"), unfollowed);
        Assert.DoesNotContain(Localization.Strings.Get("podcasts.episode.download"), unfollowed);

        await _actions.FollowAsync(FeedA);
        Assert.Contains(Localization.Strings.Get("podcasts.episode.download"), Labels());
        Assert.Null(_actions.MenuFor(new TrackInfo { VideoId = "dQw4w9WgXcQ", Title = "x", Artists = [] }, new TrackMenuExtras()));
    }

    // ---- Settings ----

    [Fact]
    public async Task Settings_switch_at_once_and_Remove_all_asks_first()
    {
        await OnAsync();
        await _actions.FollowAsync(FeedA);
        var episode = _podcasts.Library.Latest(1)[0];
        _web["https://cdn.example/a3.mp3"] = r => FakeWeb.Audio(r, new byte[2000]);
        _podcasts.Downloads.Enqueue(episode.Id, episode.Episode);
        await Feeds.Until(() => _podcasts.Downloads.StateOf(episode.Id).Kind is EpisodeDownloadKind.Downloaded);

        var app = new AppSettings { PodcastsEnabled = true };
        var saves = 0;
        var vm = new PodcastSettingsViewModel(app, _podcasts.Downloads, _podcasts.SetEnabled, () => saves++, a => a());
        Assert.True(vm.HasDownloads);

        vm.Confirm = (_, _) => Task.FromResult(false);
        await vm.RemoveAllCommand.ExecuteAsync(null);
        Assert.True(vm.HasDownloads);

        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.RemoveAllCommand.ExecuteAsync(null);
        Assert.False(vm.HasDownloads);
        Assert.False(vm.RemoveAllCommand.CanExecute(null));

        vm.IsEnabled = false;
        Assert.False(_podcasts.IsEnabled);
        Assert.False(app.PodcastsEnabled);
        Assert.Equal(1, saves);
    }

    private sealed class Page : ViewModelBase;
}
