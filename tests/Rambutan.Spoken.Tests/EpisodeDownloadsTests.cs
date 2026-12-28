using System.Net;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.Spoken.Tests;

public sealed class EpisodeDownloadsTests : IDisposable
{
    private const string Url = "https://cdn.example/1.mp3";
    private static readonly string Id = SpokenIds.Podcast("0a", "01");
    private static readonly byte[] File1 = [.. Enumerable.Range(0, 400_000).Select(i => (byte)(i * 7 % 251))];

    private readonly string _folder = Directory.CreateTempSubdirectory("rambutan-downloads").FullName;
    private readonly FakeWeb _web = new();
    private readonly List<TimeSpan> _waits = [];
    private long? _free = long.MaxValue;
    private EpisodeDownloads _downloads;

    public EpisodeDownloadsTests() => _downloads = New();

    public void Dispose()
    {
        _downloads.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private EpisodeDownloads New() => new(_folder, _web.Web(), new PodcastFeedClient(_web.Web()), _ => _free, (wait, _) =>
    {
        _waits.Add(wait);
        return Task.CompletedTask;
    }, TimeSpan.FromSeconds(2));

    private static Episode Episode(string url = Url, string? chapters = null) => new("01", "One", url, ChaptersUrl: chapters);

    private string Audio(string name) => Path.Combine(_folder, "podcasts", "audio", "0a", name);

    private async Task<EpisodeDownload> Run(Episode? episode = null)
    {
        await _downloads.StartAsync(_ => null);
        _downloads.Enqueue(Id, episode ?? Episode());
        await Feeds.Until(() => _downloads.StateOf(Id).Kind is EpisodeDownloadKind.Downloaded or EpisodeDownloadKind.Failed);
        return _downloads.StateOf(Id);
    }

    [Fact]
    public async Task KeepsAWholeEpisodeAndFindsItAgain()
    {
        _web[Url] = r => FakeWeb.Audio(r, File1);
        _web["https://cdn.example/c.json"] = _ => FakeWeb.Text("{}");
        Assert.Equal(EpisodeDownloadKind.Downloaded, (await Run(Episode(chapters: "https://cdn.example/c.json"))).Kind);
        Assert.Equal(File1, File.ReadAllBytes(Audio("01.mp3")));
        Assert.False(File.Exists(Audio("01.part")));

        _downloads = New();
        await _downloads.ScanAsync();
        Assert.Equal((1, (long)File1.Length), _downloads.Used);
        Assert.Equal(Audio("01.mp3"), _downloads.PathOf(Id));
        Assert.Equal("{}"u8.ToArray(), _downloads.ReadChapters(Id));

        Assert.Equal(0, _downloads.RemoveAll());
        Assert.False(Directory.Exists(Audio("")));
        Assert.Equal(default, _downloads.StateOf(Id));
    }

    [Fact]
    public async Task AFileDeletedOutsideTheAppIsNoDownload()
    {
        _web[Url] = r => FakeWeb.Audio(r, File1);
        await Run();
        File.Delete(Audio("01.mp3"));
        Assert.Null(_downloads.PathOf(Id));
        Assert.False(_downloads.IsDownloaded(Id));
    }

    [Fact]
    public async Task GoesOnWhereItBrokeOff()
    {
        var asked = 0;
        _web[Url] = r => asked++ == 0 ? FakeWeb.Broken(File1[..300_000], File1.Length) : FakeWeb.Audio(r, File1);
        Assert.Equal(EpisodeDownloadKind.Downloaded, (await Run()).Kind);
        Assert.Equal(300_000 - EpisodeDownloads.OverlapBytes, _web.Requests[1].Headers.Range!.Ranges.Single().From);
        Assert.Equal(File1, File.ReadAllBytes(Audio("01.mp3")));
        Assert.Single(_waits);
    }

    [Fact]
    public async Task StartsOverWhenTheServerHasAnotherFileNow()
    {
        var other = File1.Select(b => (byte)(b ^ 1)).ToArray();
        var asked = 0;
        _web[Url] = r => asked++ == 0 ? FakeWeb.Broken(File1[..300_000], File1.Length) : FakeWeb.Audio(r, other);
        await Run();
        Assert.Equal(other, File.ReadAllBytes(Audio("01.mp3")));
    }

    [Fact]
    public async Task StartsOverWhenTheServerCannotResume()
    {
        var asked = 0;
        _web[Url] = r =>
        {
            r.Headers.Range = null;
            return asked++ == 0 ? FakeWeb.Broken(File1[..300_000], File1.Length) : FakeWeb.Audio(r, File1);
        };
        await Run();
        Assert.Equal(File1, File.ReadAllBytes(Audio("01.mp3")));
    }

    [Fact]
    public async Task ADownloadCutShortByTheAppsEndIsTakenUp()
    {
        Directory.CreateDirectory(Audio(""));
        File.WriteAllBytes(Audio("01.part"), File1[..200_000]);
        _web[Url] = r => FakeWeb.Audio(r, File1);
        await _downloads.StartAsync(id => id == Id ? Episode() : null);
        await Feeds.Until(() => _downloads.IsDownloaded(Id));
        Assert.Equal(File1, File.ReadAllBytes(Audio("01.mp3")));
        Assert.NotNull(_web.Requests[0].Headers.Range);
    }

    [Fact]
    public async Task GivesUpAfterAFewTriesAndCanBeTriedAgain()
    {
        _web[Url] = _ => FakeWeb.Broken([1, 2, 3], 100);
        Assert.Equal(new(EpisodeDownloadKind.Failed, null, PodcastFailure.Interrupted), await Run());
        Assert.Equal(4, _web.Requests.Count);

        _web[Url] = r => FakeWeb.Audio(r, File1);
        Assert.Equal(EpisodeDownloadKind.Downloaded, (await Run()).Kind);
    }

    [Fact]
    public async Task SaysWhyItFailed()
    {
        _web[Url] = _ => FakeWeb.Text("<html>", "text/html");
        Assert.Equal(PodcastFailure.NotAudio, (await Run()).Failure);
        _web[Url] = _ => throw new HttpRequestException("x");
        Assert.Equal(PodcastFailure.Unreachable, (await Run()).Failure);
        _web[Url] = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Equal(PodcastFailure.NotFound, (await Run()).Failure);
        // Nothing is left for the next start to ask for again.
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.part", SearchOption.AllDirectories));
        _free = 1000;
        _web[Url] = r => FakeWeb.Audio(r, File1);
        Assert.Equal(PodcastFailure.DiskFull, (await Run()).Failure);
        Assert.False(File.Exists(Audio("01.mp3")));
    }

    [Fact]
    public async Task OneAtATimeAndCancelLeavesNothing()
    {
        var second = SpokenIds.Podcast("0a", "02");
        _web.Before = (_, ct) => Task.Delay(-1, ct);
        await _downloads.StartAsync(_ => null);
        _downloads.Enqueue(Id, Episode());
        await Feeds.Until(() => _web.Requests.Count == 1);
        _downloads.Enqueue(second, Episode("https://cdn.example/2.mp3"));
        Assert.Equal(EpisodeDownloadKind.Queued, _downloads.StateOf(second).Kind);
        await Task.Delay(50);
        Assert.Single(_web.Requests);

        _downloads.Cancel(second);
        _downloads.Cancel(Id);
        Assert.Equal(default, _downloads.StateOf(Id));
        await Feeds.Until(() => !File.Exists(Audio("01.part")) && !File.Exists(Audio("02.part")));
    }

    [Fact]
    public async Task StoppingKeepsThePartialFile()
    {
        _web.Before = (_, ct) => Task.Delay(-1, ct);
        await _downloads.StartAsync(_ => null);
        _downloads.Enqueue(Id, Episode());
        await Feeds.Until(() => _web.Requests.Count == 1);
        _downloads.Stop();
        await Feeds.Until(() => _downloads.StateOf(Id).Kind == EpisodeDownloadKind.None);
        Assert.True(File.Exists(Audio("01.part")));
        _downloads.Enqueue(Id, Episode());
        Assert.Equal(EpisodeDownloadKind.None, _downloads.StateOf(Id).Kind);
    }

    [Theory]
    [InlineData("audio/x-m4a", Url, null, ".m4a")]
    [InlineData("application/octet-stream", "https://a.example/x.OGG?y=.exe", null, ".ogg")]
    [InlineData(null, "https://a.example/x.exe", "audio/mpeg", ".mp3")]
    [InlineData("audio/strange", "https://a.example/x.sh", null, ".audio")]
    public void TheExtensionIsOneOfItsOwn(string? served, string url, string? type, string expected) =>
        Assert.Equal(expected, EpisodeDownloads.ExtensionFor(served, Episode(url) with { MediaType = type }));

    [Fact]
    public async Task AnIdThatNamesAPathIsRefused()
    {
        await _downloads.StartAsync(_ => null);
        _downloads.Enqueue(SpokenIds.Podcast("..", "01"), Episode());
        Assert.Empty(_web.Requests);
        Assert.False(Directory.Exists(Path.Combine(_folder, "podcasts", "01.part")));
    }
}
