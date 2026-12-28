using System.Net;
using Rambutan.Core.Podcasts;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.Spoken.Tests;

public class PodcastFeedClientTests
{
    private const string Url = "https://shows.example/secret-token/feed.xml?key=hush";
    private readonly FakeWeb _web = new();

    private PodcastFeedClient Client(TimeSpan? timeout = null) => new(_web.Web(timeout));

    private async Task<PodcastException> Fails(string url = Url, TimeSpan? timeout = null)
    {
        var ex = await Assert.ThrowsAsync<PodcastException>(() => Client(timeout).ReadAsync(url, null, null, CancellationToken.None));
        // Neither may reach the log: a private feed's address is its password.
        Assert.DoesNotContain("secret-token", ex.ToString());
        Assert.DoesNotContain("hush", ex.ToString());
        return ex;
    }

    [Fact]
    public async Task AsksWithTheLastAnswersValidators()
    {
        _web[Url] = _ => FakeWeb.Text(Feeds.Of("Show", "a"), etag: "\"1\"");
        var first = await Client().ReadAsync(Url, null, null, CancellationToken.None);
        Assert.Equal(("Show", "\"1\"", (string?)null), (first.Feed!.Show.Title, first.ETag, first.MovedTo));
        Assert.Equal("Rambutan/1.0", _web.Requests[0].Headers.UserAgent.ToString());

        _web[Url] = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        var second = await Client().ReadAsync(Url, "\"1\"", "Tue, 03 Nov 2026 06:00:00 GMT", CancellationToken.None);
        Assert.Null(second.Feed);
        Assert.Equal("\"1\"", second.ETag);
        Assert.Equal("\"1\"", _web.Requests[1].Headers.GetValues("If-None-Match").Single());
        Assert.True(_web.Requests[1].Headers.Contains("If-Modified-Since"));
    }

    [Fact]
    public async Task APermanentMoveIsReportedAndATemporaryOneIsNot()
    {
        _web["https://a.example/1"] = _ => FakeWeb.Redirect(HttpStatusCode.MovedPermanently, "/2");
        _web["https://a.example/2"] = _ => FakeWeb.Redirect(HttpStatusCode.Found, "https://b.example/3");
        _web["https://b.example/3"] = _ => FakeWeb.Redirect(HttpStatusCode.PermanentRedirect, "https://b.example/4");
        _web["https://b.example/4"] = _ => FakeWeb.Text(Feeds.Of("Show", "a"));

        var answer = await Client().ReadAsync("https://a.example/1", null, null, CancellationToken.None);

        Assert.Equal("https://a.example/2", answer.MovedTo);
        Assert.Equal("https://a.example/2", answer.Feed!.Show.FeedUrl);
    }

    [Fact]
    public async Task AMoveBackToPlainHttpIsFollowedButNotKept()
    {
        _web["https://a.example/1"] = _ => FakeWeb.Redirect(HttpStatusCode.MovedPermanently, "http://a.example/1");
        _web["http://a.example/1"] = _ => FakeWeb.Text(Feeds.Of("Show", "a"));
        Assert.Null((await Client().ReadAsync("https://a.example/1", null, null, CancellationToken.None)).MovedTo);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://a.example/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://192.168.0.1/admin")]
    [InlineData(Url)]
    public async Task ARedirectNowhereEnds(string to)
    {
        _web[Url] = _ => FakeWeb.Redirect(HttpStatusCode.Found, to);
        Assert.Equal(PodcastFailure.ServerError, (await Fails()).Failure);
        Assert.InRange(_web.Requests.Count, 1, PodcastWeb.MaxRedirects + 1);
    }

    [Theory]
    [InlineData(404, PodcastFailure.NotFound)]
    [InlineData(410, PodcastFailure.NotFound)]
    [InlineData(401, PodcastFailure.NeedsSignIn)]
    [InlineData(403, PodcastFailure.NeedsSignIn)]
    [InlineData(503, PodcastFailure.ServerError)]
    public async Task AStatusHasItsReason(int status, PodcastFailure failure)
    {
        _web[Url] = _ => new HttpResponseMessage((HttpStatusCode)status);
        Assert.Equal(failure, (await Fails()).Failure);
    }

    [Fact]
    public async Task SaysWhatElseWentWrong()
    {
        _web[Url] = _ => FakeWeb.Text("<html></html>", "text/html");
        Assert.Equal(PodcastFailure.NotAFeed, (await Fails()).Failure);
        _web[Url] = _ => throw new HttpRequestException($"no route to {Url}", new IOException(Url));
        Assert.Equal(PodcastFailure.Unreachable, (await Fails()).Failure);
        _web[Url] = _ => FakeWeb.Broken([], PodcastFeedClient.MaxFeedBytes + 1);
        Assert.Equal(PodcastFailure.TooLarge, (await Fails()).Failure);
        _web[Url] = _ => FakeWeb.Broken([1, 2], 100);
        Assert.Equal(PodcastFailure.Unreachable, (await Fails()).Failure);
        _web.Before = (_, ct) => Task.Delay(-1, ct);
        Assert.Equal(PodcastFailure.Unreachable, (await Fails(timeout: TimeSpan.FromMilliseconds(50))).Failure);
    }

    [Fact]
    public async Task LeavingCancels()
    {
        _web.Before = (_, ct) => Task.Delay(-1, ct);
        using var leave = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client().ReadAsync(Url, null, null, leave.Token));
    }

    [Fact]
    public async Task ASignInInTheAddressStaysWithItsHost()
    {
        _web["https://me:pa%40ss@a.example/1"] = _ => FakeWeb.Redirect(HttpStatusCode.Found, "https://b.example/2");
        _web["https://b.example/2"] = _ => FakeWeb.Text(Feeds.Of("Show", "a"));
        await Client().ReadAsync("https://me:pa%40ss@a.example/1", null, null, CancellationToken.None);
        Assert.Equal(Convert.ToBase64String("me:pa@ss"u8), _web.Requests[0].Headers.Authorization!.Parameter);
        Assert.Null(_web.Requests[1].Headers.Authorization);
    }

    [Fact]
    public async Task ChecksWhyAnEpisodeDoesNotOpen()
    {
        _web[Url] = r => FakeWeb.Audio(r, [1, 2, 3]);
        Assert.Null(await Client().CheckAudioAsync(Url, CancellationToken.None));
        _web[Url] = _ => FakeWeb.Text("<p>Sign in", "text/html");
        Assert.Equal(PodcastFailure.NotAudio, await Client().CheckAudioAsync(Url, CancellationToken.None));
        _web[Url] = _ => new HttpResponseMessage(HttpStatusCode.Gone);
        Assert.Equal(PodcastFailure.NotFound, await Client().CheckAudioAsync(Url, CancellationToken.None));
    }

    [Fact]
    public async Task TheDirectoryGivesShowsThatHaveAFeed()
    {
        _web["https://itunes.apple.com/search?media=podcast&entity=podcast&limit=50&term=caf%C3%A9%20%26%20tea"] = _ => FakeWeb.Text("""
            {"resultCount":3,"results":[
              {"collectionName":"Tea","artistName":"Ada","feedUrl":"https://a.example/f","artworkUrl600":"https://a.example/600.jpg","trackCount":12,"collectionId":5},
              {"collectionName":"Exclusive"},
              {"collectionName":"Bad","feedUrl":"file:///x"}]}
            """, "text/javascript");
        Assert.Equal([new DirectoryShow("Tea", "Ada", "https://a.example/f", "https://a.example/600.jpg", 12)],
            await new PodcastDirectory(_web.Web()).SearchAsync("café & tea", CancellationToken.None));

        _web["https://itunes.apple.com/lookup?entity=podcast&id=9"] = _ => FakeWeb.Text("""{"resultCount":0,"results":[]}""");
        Assert.Null(await new PodcastDirectory(_web.Web()).LookUpAsync("9", CancellationToken.None));
        _web["https://itunes.apple.com/lookup?entity=podcast&id=9"] = _ => FakeWeb.Text("<html>");
        await Assert.ThrowsAsync<PodcastException>(() => new PodcastDirectory(_web.Web()).LookUpAsync("9", CancellationToken.None));
    }
}
