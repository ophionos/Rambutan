using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Rambutan.App.Services;
using Rambutan.App.Services.Demo;
using Rambutan.App.ViewModels;
using Rambutan.Core.Playback;
using Rambutan.Core.Queue;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;
using Xunit;

namespace Rambutan.App.Tests;

/// <summary>The audiobook pages over the demo's two servers.</summary>
public sealed class AudiobookPagesTests : IDisposable
{
    private const string Shelf = "https://shelf.demo/audiobookshelf";
    private const string Orbit = "http://orbit.demo";
    private readonly string _folder = Directory.CreateTempSubdirectory("rambutan-books").FullName;
    private readonly HashSet<string> _failing = [];
    private readonly Store _store = new();
    private readonly Counting _requests;
    private readonly AppSettings _settings = new() { AudiobooksEnabled = true };
    private readonly PlaybackCoordinator _playback = FakePlayback.Coordinator(new QueueModel());
    private readonly AudiobookFeature _feature;
    private readonly AudiobookActions _actions;
    private readonly List<string> _opened = [];

    public AudiobookPagesTests()
    {
        _requests = new Counting(new DemoAudiobookServers(new DemoOptions(false, "", TimeSpan.Zero, _failing)));
        _feature = new AudiobookFeature(
            _settings, _store, new AudiobookHttp("1.0", _requests), new SpokenPlaces(new Places()), () => _playback, _folder);
        _actions = new AudiobookActions(_feature, _playback, new ToastHostViewModel(), url =>
        {
            _opened.Add(url);
            return Task.FromResult(true);
        });
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A cover still on its way is written after the test.
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Now(Action action) => action();

    private async Task<ConnectedServer> ConnectAsync(string address)
    {
        var found = await _feature.Servers.FindAsync(address, Ct);
        await _feature.Servers.ConnectWithPasswordAsync(found, "demo", "demo", Ct);
        return _feature.Servers.All.Single(s => s.Address.Host == found.Address.Host);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
            await Task.Delay(10, Ct);
        Assert.True(done());
    }

    private async Task<AudiobooksPageViewModel> ShownPageAsync()
    {
        var page = new AudiobooksPageViewModel(_actions, Now);
        page.Shown();
        await Until(() => page.IsLoaded && !page.IsRefreshing);
        return page;
    }

    private async Task<AudiobookPageViewModel> BookPageAsync(ConnectedServer server, string bookId)
    {
        var page = new AudiobookPageViewModel(_actions, server.Key, bookId, Now);
        await page.LoadAsync();
        return page;
    }

    [Fact]
    public async Task Without_a_server_the_page_offers_to_connect_one()
    {
        var page = await ShownPageAsync();

        Assert.True(page.ShowsConnect);
        Assert.False(page.ShowsSkeleton);
        Assert.Empty(page.Books);
        Assert.Equal(0, _requests.Count);
    }

    [Fact]
    public async Task Two_servers_make_one_list_that_the_picker_narrows()
    {
        var shelf = await ConnectAsync(Shelf);
        await ConnectAsync(Orbit);
        var page = await ShownPageAsync();

        Assert.Equal(24, page.Books.Count);
        Assert.True(page.ShowsLibraries);
        Assert.Equal(4, page.Libraries.Count);
        // The places heard elsewhere came with the list.
        Assert.Equal(["Small Hours", "The Meridian Thief"], page.Continue.Select(c => c.Book.Title).Order());

        page.Library = page.Libraries.Single(l => l.LibraryId == "essays");
        Assert.InRange(page.Books.Count, 1, 11);
        Assert.All(page.Books, b => Assert.Equal(("essays", shelf), (b.Book.LibraryId, b.Server)));

        await _feature.DisconnectAsync(shelf);
        await Until(() => page.Books.Count == 12 && !page.IsRefreshing);
        Assert.False(page.ShowsLibraries);
        Assert.Equal("The Meridian Thief", Assert.Single(page.Continue).Book.Title);
    }

    [Fact]
    public async Task Search_and_sort_answer_without_a_request()
    {
        await ConnectAsync(Shelf);
        var page = await ShownPageAsync();
        var before = _requests.Count;

        page.Query = "aegir";
        Assert.Equal("Ægir's Daughters", Assert.Single(page.Books).Book.Title);
        Assert.False(page.ShowsContinue);

        page.Query = "nothing at all";
        Assert.True(page.ShowsNoMatch);
        Assert.Contains("nothing at all", page.NoMatchText);

        page.ClearQueryCommand.Execute(null);
        page.Sort = page.Sorts.Single(s => s.Sort == Core.Audiobooks.BookSort.Author);
        Assert.Equal("Augustin Pell-Harrington", page.Books[0].Book.AuthorLine);
        Assert.Equal(before, _requests.Count);
    }

    [Fact]
    public async Task A_server_that_stops_answering_leaves_its_list_and_says_so()
    {
        await ConnectAsync(Shelf);
        var page = await ShownPageAsync();

        _failing.Add(DemoAudiobookServers.Area);
        await page.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(12, page.Books.Count);
        Assert.True(Assert.Single(page.Notices).CanRetry);
        Assert.Null(page.LoadError);

        _failing.Clear();
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(page.Notices);
    }

    [Fact]
    public async Task A_server_never_listed_shows_the_error_whole()
    {
        await ConnectAsync(Shelf);
        _failing.Add(DemoAudiobookServers.Area);
        var page = await ShownPageAsync();

        Assert.NotNull(page.LoadError);
        Assert.Empty(page.Notices);
        Assert.False(page.ShowsEmpty);
    }

    [Fact]
    public async Task A_book_page_has_the_details_and_marks_the_chapter_of_the_place()
    {
        var shelf = await ConnectAsync(Shelf);
        await shelf.RefreshAsync(Ct);
        var page = await BookPageAsync(shelf, "li-09");

        Assert.Equal("Small Hours", page.Title);
        Assert.Contains("Leela Raman", page.Narrators);
        Assert.Equal(5, page.Chapters.Count);
        // 21 minutes into five chapters of 11.
        Assert.Equal(2, Assert.Single(page.Chapters, c => c.IsCurrent).Number);
        Assert.True(page.IsBegun);
        Assert.Equal(21.0 / 55, page.Fraction, 3);

        await page.ToggleFinishedCommand.ExecuteAsync(null);
        Assert.True(page.IsFinished);
        await page.ToggleFinishedCommand.ExecuteAsync(null);
        Assert.False(page.IsFinished);
        Assert.False(page.IsBegun);
    }

    [Fact]
    public async Task Files_without_chapters_are_parts_and_a_chapter_plays_from_its_start()
    {
        var orbit = await ConnectAsync(Orbit);
        await orbit.RefreshAsync(Ct);
        var page = await BookPageAsync(orbit, "101");

        Assert.Equal(["Part 1", "Part 2", "Part 3"], page.Chapters.Select(c => c.Title));
        await page.PlayChapterCommand.ExecuteAsync(page.Chapters[1]);

        Assert.Equal(page.Id, _playback.NowPlaying?.VideoId);
        Assert.Null(_playback.NowPlaying!.ThumbnailUrl);
        Assert.DoesNotContain("orbit", _playback.NowPlaying.ToString());
    }

    [Fact]
    public async Task Offline_the_book_page_keeps_what_the_list_knows()
    {
        var shelf = await ConnectAsync(Shelf);
        await shelf.RefreshAsync(Ct);
        _failing.Add(DemoAudiobookServers.Area);
        var page = await BookPageAsync(shelf, "li-01");

        Assert.True(page.HasBook);
        Assert.True(page.DetailsError!.IsOffline);
        Assert.False(page.ShowsNoChapters);
    }

    [Fact]
    public async Task Opening_on_the_server_goes_to_the_browser()
    {
        var shelf = await ConnectAsync(Shelf);
        await shelf.RefreshAsync(Ct);
        var page = await BookPageAsync(shelf, "li-01");

        await page.OpenOnServerCommand.ExecuteAsync(null);

        Assert.StartsWith(Shelf + "/", Assert.Single(_opened));
    }

    [Fact]
    public async Task The_dialog_finds_then_signs_in_and_keeps_no_password()
    {
        var dialog = new ConnectAudiobooksViewModel(_feature) { Address = "shelf.demo" };
        var closed = false;
        dialog.Succeeded += () => closed = true;

        await dialog.AcceptCommand.ExecuteAsync(null);
        Assert.True(dialog.IsFound);
        Assert.False(dialog.ShowsPlainWarning);

        await dialog.AcceptCommand.ExecuteAsync(null);
        Assert.NotNull(dialog.SignInError);

        dialog.Username = "demo";
        dialog.Password = "wrong";
        await dialog.AcceptCommand.ExecuteAsync(null);
        Assert.NotNull(dialog.SignInError);
        Assert.Empty(dialog.Password);
        Assert.False(closed);

        dialog.Password = "demo";
        await dialog.AcceptCommand.ExecuteAsync(null);
        Assert.True(closed);
        Assert.Empty(dialog.Password);
        Assert.NotEmpty(_store.Saved);
        Assert.DoesNotContain(_store.Saved, s => s.ToString().Contains("wrong", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_dialog_warns_about_http_and_forgets_what_it_found_at_another_address()
    {
        var dialog = new ConnectAudiobooksViewModel(_feature) { Address = "orbit.demo" };
        await dialog.AcceptCommand.ExecuteAsync(null);
        Assert.True(dialog.ShowsPlainWarning);

        dialog.Address = "website.demo";
        Assert.False(dialog.IsFound);
        await dialog.AcceptCommand.ExecuteAsync(null);
        Assert.False(dialog.IsFound);
        Assert.NotNull(dialog.AddressError);
    }

    [Fact]
    public async Task Turned_off_nothing_is_asked_and_a_playing_book_stops()
    {
        var shelf = await ConnectAsync(Shelf);
        await shelf.RefreshAsync(Ct);
        var page = await BookPageAsync(shelf, "li-01");
        await page.PlayCommand.ExecuteAsync(null);
        var persisted = 0;
        var settings = new AudiobooksSettingsViewModel(_feature, () => persisted++, Now);

        settings.IsEnabled = false;
        await Until(() => _playback.State is not PlaybackState.Playing);

        Assert.False(_settings.AudiobooksEnabled);
        Assert.Equal(1, persisted);
        var before = _requests.Count;
        await _feature.ResumeAsync();
        await Assert.ThrowsAsync<SpokenUnavailableException>(() => _feature.Source.ResolveAsync(page.Id, false, Ct));
        Assert.Equal(before, _requests.Count);
    }

    [Fact]
    public async Task Disconnecting_asks_first()
    {
        await ConnectAsync(Shelf);
        var settings = new AudiobooksSettingsViewModel(_feature, () => { }, Now);
        var answer = false;
        settings.Confirm = (_, _) => Task.FromResult(answer);

        await settings.DisconnectCommand.ExecuteAsync(Assert.Single(settings.Servers));
        Assert.Single(settings.Servers);

        answer = true;
        await settings.DisconnectCommand.ExecuteAsync(settings.Servers[0]);
        Assert.Empty(settings.Servers);
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public async Task Turning_off_takes_the_pages_out_of_the_history()
    {
        var shelf = await ConnectAsync(Shelf);
        var root = new AudiobooksPageViewModel(_actions, Now);
        var nav = new NavigationService(new FakeCatalog(), null!, new TrackActionsViewModel())
        {
            AudiobooksPage = () => root,
            AudiobookPage = (server, book) => new AudiobookPageViewModel(_actions, server, book, Now),
        };
        nav.OpenAlbum("MPREb_a");
        var album = nav.Current;
        nav.GoAudiobooks();
        nav.OpenAudiobook(shelf.Key, "li-01");
        var book = nav.Current;
        nav.OpenAudiobook(shelf.Key, "li-01");
        Assert.Same(book, nav.Current);
        Assert.Equal(NavSection.Audiobooks, nav.Section);
        nav.OpenAlbum("MPREb_b");

        nav.RemovePages(page => page is AudiobooksPageViewModel or AudiobookPageViewModel);
        nav.Back();

        Assert.Same(album, nav.Current);
    }

    private sealed class Store : IAudiobookServerStore
    {
        public IReadOnlyList<AudiobookServer> Saved { get; private set; } = [];
        public IReadOnlyList<AudiobookServer> Load() => Saved;

        public bool Save(IReadOnlyList<AudiobookServer> servers)
        {
            Saved = servers;
            return true;
        }
    }

    private sealed class Places : ISpokenPlaceStore
    {
        public IReadOnlyList<SpokenPlace> Load() => [];
        public void Save(IReadOnlyList<SpokenPlace> places) { }
    }

    private sealed class Counting(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _count);
            return base.SendAsync(request, ct);
        }
    }
}
