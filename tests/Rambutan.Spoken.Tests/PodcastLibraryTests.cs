using System.Net;
using Rambutan.Core.Playback;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.Spoken.Tests;

public sealed class PodcastLibraryTests : IDisposable
{
    private const string A = "https://a.example/feed";
    private const string B = "https://b.example/feed";

    private readonly string _folder = Directory.CreateTempSubdirectory("rambutan-podcasts").FullName;
    private readonly FakeWeb _web = new();
    private readonly TestClock _clock = new();
    private readonly SpokenPlaces _places = new(new MemoryPlaces());
    private readonly HashSet<string> _downloaded = [];
    private readonly List<string> _queue = [];

    public PodcastLibraryTests()
    {
        _web[A] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a2", "a1"), etag: "\"a\"");
        _web[B] = _ => FakeWeb.Text(Feeds.Of("Beta", "b1"));
    }

    public void Dispose()
    {
        _places.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private PodcastLibrary New() =>
        new(new PodcastStore(_folder), new PodcastFeedClient(_web.Web()), _places, _downloaded.Contains, () => _queue, _clock);

    private async Task<PodcastLibrary> Started()
    {
        var library = New();
        await library.StartAsync();
        return library;
    }

    private static async Task<PodcastShow> Follow(PodcastLibrary library, string url) =>
        (await library.FollowAsync(url, CancellationToken.None)).Show;

    [Fact]
    public async Task AsksNothingUntilStartedAndNothingAfterItStops()
    {
        var library = New();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Follow(library, A));
        await library.RefreshAllAsync();
        Assert.Empty(_web.Requests);

        await library.StartAsync();
        await Follow(library, A);
        library.Stop();
        var asked = _web.Requests.Count;
        await library.RefreshAllAsync();
        _clock.Advance(TimeSpan.FromHours(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.OpenAsync(B, CancellationToken.None));
        Assert.Equal(asked, _web.Requests.Count);
        // What is kept stays on hand for the queue and for the next start.
        Assert.Single(library.Shows);
    }

    [Fact]
    public async Task AFollowedShowIsThereAgainWithItsNotesOnDemand()
    {
        var library = await Started();
        var show = await Follow(library, A);
        Assert.False((await library.FollowAsync("http://a.example/feed/", CancellationToken.None)).IsNew);

        var again = await Started();
        var kept = Assert.Single(again.Shows);
        Assert.Equal(("Alpha", 2, (DateTimeOffset?)Feeds.Now), (kept.Podcast.Title, kept.Episodes.Count, kept.FollowedSince));
        Assert.Null(kept.Episodes[0].Description);
        Assert.Equal("Notes of a2", await again.NotesAsync(kept.Episodes[0].IdIn(show.Podcast), CancellationToken.None));
    }

    [Fact]
    public async Task AShowThatMovedKeepsItsKeyAndIsStillFollowed()
    {
        var library = await Started();
        var key = (await Follow(library, A)).Podcast.Key;
        _web[A] = _ => FakeWeb.Redirect(HttpStatusCode.MovedPermanently, "https://new.example/feed");
        _web["https://new.example/feed"] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a3", "a2", "a1"));

        await library.RefreshAllAsync();

        var show = Assert.Single(library.Shows);
        Assert.Equal((key, "https://new.example/feed", 3), (show.Podcast.Key, show.Podcast.FeedUrl, show.Episodes.Count));
        Assert.Equal(key, library.FindByFeed("https://new.example/feed")!.Podcast.Key);
    }

    [Fact]
    public async Task RefreshesOnlyWhatIsOlderThanAnHourAndByItselfOnceAnHour()
    {
        var library = await Started();
        await Follow(library, A);
        await library.RefreshOldAsync();
        Assert.Single(_web.Requests);

        _web[A] = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        _clock.Advance(TimeSpan.FromHours(1));
        await Feeds.Until(() => _web.Requests.Count == 2 && !library.IsRefreshing);
        Assert.Equal("\"a\"", _web.Requests[1].Headers.GetValues("If-None-Match").Single());
        Assert.Equal(_clock.GetUtcNow(), library.Shows[0].RefreshedAt);
        Assert.Equal(2, library.Shows[0].Episodes.Count);
    }

    [Fact]
    public async Task AFailedRefreshKeepsTheEpisodesAndSaysWhyForThatShowOnly()
    {
        var library = await Started();
        await Follow(library, A);
        await Follow(library, B);
        _web[A] = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        _clock.Advance(TimeSpan.FromMinutes(1));

        await library.RefreshAllAsync();
        Assert.Equal([PodcastFailure.NotFound, null], library.Shows.Select(s => s.Failure));
        Assert.Equal(2, library.Shows[0].Episodes.Count);

        _web[A] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a2", "a1"));
        await library.RefreshShowAsync(library.Shows[0].Podcast.Key);
        Assert.Null(library.Shows[0].Failure);
    }

    [Fact]
    public async Task EpisodesTheFeedDropsStayOnlyWhenBegunOrDownloaded()
    {
        _web[A] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a4", "a3", "a2", "a1"));
        var library = await Started();
        var show = await Follow(library, A);
        string Id(int i) => show.Episodes[i].IdIn(show.Podcast);
        _downloaded.Add(Id(3));
        _places.Report(Id(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(50));
        _web[A] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a5", "a4"));

        await library.RefreshAllAsync();

        Assert.Equal(["a5", "a4", "a2", "a1"], library.Shows[0].Episodes.Select(e => e.Title));
        Assert.Equal("Notes of a1", await library.NotesAsync(Id(3), CancellationToken.None));
    }

    [Fact]
    public async Task NewIsWhatCameOutSinceTheFollowAndWasNeverHeard()
    {
        var library = await Started();
        var show = await Follow(library, A);
        Assert.Equal(0, library.NewCount(show));

        _clock.Advance(TimeSpan.FromDays(2));
        _web[A] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a3", "a2", "a1").Replace(
            $"{Feeds.Now.AddDays(-1):r}", $"{Feeds.Now.AddDays(1):r}"));
        await library.RefreshAllAsync();

        show = library.Shows[0];
        Assert.Equal(1, library.NewCount(show));
        Assert.Equal("a3", library.Latest(1).Single().Episode.Title);
        _places.MarkFinished(show.Episodes[0].IdIn(show.Podcast));
        Assert.Equal(0, library.NewCount(show));
    }

    [Fact]
    public async Task LeavingAShowCanBeUndoneAndForgettingItKeepsWhatIsQueued()
    {
        var library = await Started();
        var show = await Follow(library, A);
        await Follow(library, B);
        var id = show.Episodes[0].IdIn(show.Podcast);

        var left = await library.UnfollowAsync(show.Podcast.Key);
        Assert.Single(library.Shows);
        Assert.NotNull(library.FindEpisode(id));
        await library.FollowAgainAsync(left!);
        Assert.Equal(["Alpha", "Beta"], library.Shows.Select(s => s.Podcast.Title));

        await library.UnfollowAsync(show.Podcast.Key);
        _queue.Add(id);
        await library.ForgetAsync(show.Podcast.Key);
        var again = await Started();
        Assert.Single(again.Shows);
        Assert.Equal("a2", (await again.FindKeptAsync(id, CancellationToken.None))!.Title);

        _queue.Clear();
        Assert.Null(await (await Started()).FindKeptAsync(id, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABegunEpisodeStaysAfterARestart_ThoughItsShowIsNotFollowed(bool wasFollowed)
    {
        var library = await Started();
        var show = wasFollowed ? await Follow(library, A) : await library.OpenAsync(A, CancellationToken.None);
        var id = show.Episodes[1].IdIn(show.Podcast);
        _places.Report(id, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(60));
        if (wasFollowed)
        {
            await library.UnfollowAsync(show.Podcast.Key);
            await library.ForgetAsync(show.Podcast.Key);
        }
        library.Stop();
        await library.StartAsync();
        Assert.Equal(id, Assert.Single(library.InProgress()).Id);

        var again = await Started();
        var begun = Assert.Single(again.InProgress());
        Assert.Equal((id, "Alpha", false), (begun.Id, begun.Show.Podcast.Title, begun.Show.IsFollowed));
        Assert.Empty(again.Shows);
        // The feed dropped it since: opening the show doesn't lose it.
        _web[A] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a3"));
        await again.OpenAsync(A, CancellationToken.None);
        Assert.Single((await Started()).InProgress());

        _places.MarkFinished(id);
        Assert.Empty((await Started()).InProgress());
        Assert.Empty(new PodcastStore(_folder).KeptShowKeys());
    }

    [Fact]
    public async Task AnOpenedShowIsNotFollowed()
    {
        var library = await Started();
        var show = await library.OpenAsync(A, CancellationToken.None);
        Assert.False(show.IsFollowed);
        Assert.Empty(library.Shows);
        Assert.Same(show, library.Find(show.Podcast.Key));
    }

    [Fact]
    public async Task ImportsWhatItCanAndNamesWhatFailed()
    {
        var library = await Started();
        await Follow(library, B);
        var progress = new System.Collections.Concurrent.ConcurrentBag<int>();
        var result = await library.ImportAsync(
            [new("Gone", "https://gone.example/f"), new("Alpha", A), new("Beta", B)], progress.Add, CancellationToken.None);

        Assert.Equal((1, 1), (result.Followed, result.Already));
        Assert.Equal((new OpmlFeed("Gone", "https://gone.example/f"), PodcastFailure.NotFound), (result.Failed.Single().Feed, result.Failed[0].Failure));
        Assert.Equal(3, progress.Max());
        Assert.Equal(2, Opml.Read(library.Export("Mine")).Count);
    }

    [Fact]
    public async Task ANewerBuildsListIsNotChanged()
    {
        File.WriteAllText(Path.Combine(_folder, "podcasts.json"), """{"version":99}""");
        var library = await Started();
        Assert.False(library.CanChange);
        await Assert.ThrowsAsync<PodcastsReadOnlyException>(() => Follow(library, A));
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task AFollowThatCannotBeSavedIsTakenBack()
    {
        var library = await Started();
        Directory.CreateDirectory(Path.Combine(_folder, "podcasts.json"));
        Directory.CreateDirectory(Path.Combine(_folder, "podcasts.json", "in-the-way"));
        Assert.Equal(PodcastFailure.Disk, (await Assert.ThrowsAsync<PodcastException>(() => Follow(library, A))).Failure);
        Assert.Empty(library.Shows);
    }

    // ---- The source ----

    private (PodcastSource Source, EpisodeDownloads Downloads) Source(PodcastLibrary library)
    {
        var client = new PodcastFeedClient(_web.Web());
        var downloads = new EpisodeDownloads(_folder, _web.Web(), client);
        return (new PodcastSource(library, downloads, client, "Rambutan/1.0", p => p.ToString()), downloads);
    }

    [Fact]
    public async Task PlaysTheServersFileAndThenTheDownloadedOne()
    {
        var library = await Started();
        var show = await Follow(library, A);
        var id = show.Episodes[0].IdIn(show.Podcast);
        var (source, downloads) = Source(library);

        var media = await source.ResolveAsync(id, fresh: false, CancellationToken.None);
        Assert.Equal("https://cdn.example/a2.mp3", media.Url);
        Assert.Equal("Rambutan/1.0", media.Headers!["User-Agent"]);

        _web["https://cdn.example/a2.mp3"] = r => FakeWeb.Audio(r, new byte[1000]);
        await downloads.StartAsync(_ => null);
        downloads.Enqueue(id, show.Episodes[0]);
        await Feeds.Until(() => downloads.IsDownloaded(id));
        Assert.True(source.IsAvailableOffline(id));
        Assert.EndsWith(".mp3", (await source.ResolveAsync(id, fresh: false, CancellationToken.None)).Url);
        Assert.StartsWith("https", (await source.ResolveAsync(id, fresh: true, CancellationToken.None)).Url);
    }

    [Fact]
    public async Task SaysWhyAnEpisodeCannotPlay()
    {
        var library = await Started();
        var show = await Follow(library, A);
        var id = show.Episodes[0].IdIn(show.Podcast);
        var (source, _) = Source(library);
        async Task<string> Why(bool fresh, string of) =>
            (await Assert.ThrowsAsync<SpokenUnavailableException>(() => source.ResolveAsync(of, fresh, CancellationToken.None))).Message;

        Assert.Equal("Gone", await Why(false, SpokenIds.Podcast("0abc", "0def")));
        Assert.Equal("NotFound", await Why(true, id));
        _web["https://cdn.example/a2.mp3"] = _ => throw new HttpRequestException("x");
        await Assert.ThrowsAsync<OfflineException>(() => source.ResolveAsync(id, true, CancellationToken.None));
        library.Stop();
        Assert.Equal("FeatureOff", await Why(false, id));
    }

    [Fact]
    public async Task ChaptersComeWithThePlay()
    {
        _web[A] = _ => FakeWeb.Text(Feeds.Of("Alpha", "a1").Replace("<guid>", "<podcast:chapters url=\"https://cdn.example/c.json\"/><guid>"));
        var library = await Started();
        var show = await Follow(library, A);
        var id = show.Episodes[0].IdIn(show.Podcast);
        var (source, _) = Source(library);

        // One that failed is asked for again.
        Assert.Empty(await source.LoadChaptersAsync(id, show.Episodes[0]));
        _web["https://cdn.example/c.json"] = _ => FakeWeb.Text("""{"chapters":[{"startTime":0,"title":"One"}]}""");
        await source.ResolveAsync(id, false, CancellationToken.None);
        await Feeds.Until(() => source.ChaptersOf(id).Count == 1);
    }
}
