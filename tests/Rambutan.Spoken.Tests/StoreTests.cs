using Rambutan.Core.Playback;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.Spoken.Tests;

public sealed class StoreTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("rambutan-spoken").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Places_come_back_as_they_were()
    {
        var place = new SpokenPlace("podcast:a:b", TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(9), false, At) { SyncedAt = At, Unsent = TimeSpan.FromSeconds(40) };
        new SpokenPlaceStore(_folder).Save([place]);

        Assert.Equal(place, Assert.Single(new SpokenPlaceStore(_folder).Load()));
    }

    [Fact]
    public void A_newer_file_is_left_alone()
    {
        var path = Path.Combine(_folder, "spoken-places.json");
        File.WriteAllText(path, """{"version":99,"places":[]}""");
        var store = new SpokenPlaceStore(_folder);

        Assert.Empty(store.Load());
        store.Save([]);
        Assert.Contains("99", File.ReadAllText(path));
    }

    [Fact]
    public void An_unreadable_file_is_set_aside()
    {
        var path = Path.Combine(_folder, "podcasts.json");
        File.WriteAllText(path, "{oops");
        var store = new PodcastStore(_folder);

        Assert.Empty(store.Load());
        Assert.True(store.CanSave);
        Assert.Equal("{oops", File.ReadAllText(path + ".unreadable"));
    }

    [Fact]
    public void Shows_and_episodes_come_back_as_they_were()
    {
        var show = new Podcast("0a1b", "https://example.com/feed", "Show", "Host", "https://example.com/a.jpg");
        var subscription = new Subscription(show, At, At, "\"tag\"");
        var episode = new Episode("ff00", "One", "https://example.com/1.mp3", At, TimeSpan.FromMinutes(30), "About", Number: 4, Homepage: "https://example.com/one");
        var store = new PodcastStore(_folder);
        store.Save([subscription]);
        store.SaveEpisodes(show, [episode]);

        Assert.Equal(subscription, Assert.Single(new PodcastStore(_folder).Load()));
        Assert.Equal(episode, Assert.Single(new PodcastStore(_folder).LoadEpisodes(show.Key)));
        store.DeleteEpisodes(show.Key);
        Assert.Empty(store.LoadEpisodes(show.Key));
    }

    [Fact]
    public void An_episode_whose_audio_is_no_web_address_is_dropped()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "podcasts"));
        File.WriteAllText(Path.Combine(_folder, "podcasts", "0a.json"),
            """{"version":1,"episodes":[{"key":"1","audioUrl":"file:///etc/passwd"},{"key":"2","audioUrl":"concat:a|b"},null]}""");

        Assert.Empty(new PodcastStore(_folder).LoadEpisodes("0a"));
    }

    [Theory]
    [InlineData("../spoken-places")]
    [InlineData("")]
    [InlineData("A/B")]
    public void A_key_never_names_another_file(string key) =>
        Assert.Throws<ArgumentException>(() => new PodcastStore(_folder).LoadEpisodes(key));

    [Fact]
    public void A_feeds_key_outlives_its_move_to_https()
    {
        var key = PodcastKeys.ForFeed(new Uri("http://Example.com/feed/"));

        Assert.Equal(key, PodcastKeys.ForFeed(new Uri("https://example.com/feed")));
        Assert.NotEqual(key, PodcastKeys.ForFeed(new Uri("https://example.com/Feed")));
        Assert.Equal(16, key.Length);
    }

    [Fact]
    public void Servers_never_print_their_credentials()
    {
        var server = new AudiobookServer(AudiobookServerKind.Audiobookshelf, new Uri("https://books.example.com/"), "me")
        {
            AccessToken = "secret-a", RefreshToken = "secret-r", ApiKey = "secret-k",
        };

        Assert.DoesNotContain("secret", server.ToString());
        Assert.NotEqual(server.Key, (server with { Username = "you" }).Key);
        Assert.Equal(server.Key, (server with { AccessToken = "other" }).Key);
    }

    [Fact]
    public async Task A_spoken_id_never_reaches_the_streams()
    {
        var inner = new Streams();
        using var places = new SpokenPlaces(new SpokenPlaceStore(_folder));
        var source = new SpokenFirstSource(inner, new SpokenSources([], places), _ => Task.CompletedTask);

        await Assert.ThrowsAsync<SpokenUnavailableException>(() => source.ResolveAsync("podcast:a:b", bypassCache: true));
        await Assert.ThrowsAsync<SpokenUnavailableException>(() => source.ResolveNextAsync("audiobook:a:b"));
        Assert.False(source.IsAvailableOffline("podcast:a:b"));
        Assert.Empty(inner.Asked);
        await source.ResolveAsync("dQw4w9WgXcQ");
        Assert.Equal(["dQw4w9WgXcQ"], inner.Asked);
    }

    private sealed class Streams : IStreamSource
    {
        public List<string> Asked { get; } = [];

        public Task<ResolvedMedia> ResolveAsync(string videoId, bool bypassCache = false, CancellationToken ct = default)
        {
            Asked.Add(videoId);
            return Task.FromResult(new ResolvedMedia("x", "opus", null));
        }
    }
}
