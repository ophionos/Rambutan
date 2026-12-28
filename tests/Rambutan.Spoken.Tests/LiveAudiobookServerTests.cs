using System.Net.Http.Headers;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.Spoken.Tests;

/// <summary>
/// The clients against a real server, which CI doesn't have. Run by hand against a test
/// server, never one in use: it moves the places of the account it is given.
/// <c>RAMBUTAN_AUDIOBOOK_SERVER</c>, <c>_USER</c> and <c>_PASSWORD</c> say which, or
/// <c>_KEY</c> (an API key that may write) in place of the last two; the server
/// needs two books or more of at least five minutes.
/// </summary>
public sealed class LiveAudiobookServerTests : IDisposable
{
    private static readonly string? Address = Environment.GetEnvironmentVariable("RAMBUTAN_AUDIOBOOK_SERVER");
    private static readonly string User = Environment.GetEnvironmentVariable("RAMBUTAN_AUDIOBOOK_USER") ?? "";
    private static readonly string Password = Environment.GetEnvironmentVariable("RAMBUTAN_AUDIOBOOK_PASSWORD") ?? "";
    private static readonly string? Key = Environment.GetEnvironmentVariable("RAMBUTAN_AUDIOBOOK_KEY");

    private readonly string _folder = Directory.CreateTempSubdirectory("rambutan-live").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>One installation of the app, with files of its own.</summary>
    private sealed class Device
    {
        public Device(string folder, MemoryStore? signedIn = null)
        {
            Store = signedIn ?? new();
            Directory.CreateDirectory(folder);
            Places = new SpokenPlaces(new SpokenPlaceStore(folder));
            Servers = new AudiobookServers(Store, new AudiobookHttp("1.0"), Places, Path.Combine(folder, "audiobooks"), () => true);
            Source = new AudiobookSource(Servers, Places, () => true, (ex, _) => $"{ex.Problem}: {ex.Message}");
            Sync = new AudiobookSync(Servers, Places, () => true, (_, _) => Task.CompletedTask);
        }

        public MemoryStore Store { get; }
        public SpokenPlaces Places { get; }
        public AudiobookServers Servers { get; }
        public AudiobookSource Source { get; }
        public AudiobookSync Sync { get; }

        public async Task<ConnectedServer> ConnectAsync()
        {
            var found = await Servers.FindAsync(Address, default);
            var server = Key is not null
                ? await Servers.ConnectWithKeyAsync(found, Key, default)
                : await Servers.ConnectWithPasswordAsync(found, User, Password, default);
            await server.RefreshAsync();
            return server;
        }

        public async Task ListenAsync(string id, double at)
        {
            await Source.ResolveAsync(id, false, default);
            Sync.OnTrack(id);
            Sync.OnPlaying(true);
            await Task.Delay(1500);
            Places.Report(id, TimeSpan.FromSeconds(at), null);
            Sync.OnProgress();
            Sync.OnPlaying(false);
            Sync.OnTrack(null);
            await Sync.SendWaitingAsync();
            Assert.False(Places.Find(id)!.NeedsSync, "the server took no place");
        }

        /// <summary>The place as the server gives it for one book.</summary>
        public async Task<SpokenPlace?> LookAsync(string id)
        {
            await Source.ResolveAsync(id, false, default);
            return Places.Find(id);
        }
    }

    [Fact]
    public async Task Every_book_opens_and_every_file_of_it_is_served()
    {
        Assert.SkipUnless(Address is not null, "no test server given");
        var device = new Device(_folder);
        var server = await device.ConnectAsync();
        Assert.True(server.Listing.Books.Count >= 2);
        using var http = new HttpClient();
        foreach (var book in server.Listing.Books)
        {
            var id = server.IdOf(book.Id);
            Assert.NotEmpty(book.Title);
            Assert.NotEmpty(book.Authors);
            var details = await server.DetailsAsync(book.Id, default);
            Assert.NotEmpty(details.Files);
            // BookOrbit's list says no lengths.
            var length = book.Duration ?? details.Files.Aggregate(TimeSpan.Zero, (sum, f) => sum + f.Duration);
            Assert.True(length > TimeSpan.Zero, $"{book.Title} has no length");
            await server.Client.CoverAsync(book.Id, book.CoverTag, default);
            var media = await device.Source.ResolveAsync(id, false, default);
            Assert.NotEmpty(device.Source.ChaptersOf(id));
            Assert.Equal(length.TotalSeconds, media.Segments!.Sum(s => s.Duration.TotalSeconds), 2.0);
            foreach (var segment in media.Segments!)
            {
                using var asked = new HttpRequestMessage(HttpMethod.Get, segment.Url);
                asked.Headers.Range = new RangeHeaderValue(1000, 1999);
                foreach (var (name, value) in media.Headers ?? new Dictionary<string, string>())
                    asked.Headers.TryAddWithoutValidation(name, value);
                using var answer = await http.SendAsync(asked);
                Assert.Equal(System.Net.HttpStatusCode.PartialContent, answer.StatusCode);
                Assert.Equal(1000, (await answer.Content.ReadAsByteArrayAsync()).Length);
            }
        }
        await device.Servers.DisconnectAsync(server);
    }

    [Fact]
    public async Task Two_devices_keep_one_place()
    {
        Assert.SkipUnless(Address is not null, "no test server given");
        var here = new Device(Path.Combine(_folder, "here"));
        var there = new Device(Path.Combine(_folder, "there"));
        var server = await here.ConnectAsync();
        await there.ConnectAsync();

        Assert.NotEmpty(server.Listing.Books);
        foreach (var book in server.Listing.Books.Take(3))
        {
            var id = server.IdOf(book.Id);
            var length = (await here.Source.ResolveAsync(id, false, default)).Segments!.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Duration);
            await here.ListenAsync(id, 130);
            Assert.Equal(130, (await there.LookAsync(id))!.Position.TotalSeconds, 2.0);

            await Task.Delay(1100);
            await there.ListenAsync(id, 210);
            Assert.Equal(210, (await here.LookAsync(id))!.Position.TotalSeconds, 2.0);

            // Heard offline here, and later than that over there: the later place stays.
            here.Places.Report(id, TimeSpan.FromSeconds(40), null);
            await Task.Delay(1500);
            await there.ListenAsync(id, 260);
            await here.Sync.SendWaitingAsync();
            Assert.Equal(260, here.Places.Find(id)!.Position.TotalSeconds, 2.0);
            Assert.Equal(260, (await there.LookAsync(id))!.Position.TotalSeconds, 2.0);

            // Heard offline here after it: this one is the later.
            await Task.Delay(1100);
            here.Places.Report(id, TimeSpan.FromSeconds(75), null);
            await here.Sync.SendWaitingAsync();
            Assert.False(here.Places.Find(id)!.NeedsSync);
            Assert.Equal(75, (await there.LookAsync(id))!.Position.TotalSeconds, 2.0);

            await Task.Delay(1100);
            here.Places.MarkFinished(id, length);
            await here.Sync.SendWaitingAsync();
            Assert.True((await there.LookAsync(id))!.IsFinished);

            await Task.Delay(1100);
            there.Places.MarkUnplayed(id);
            await there.Sync.SendWaitingAsync();
            var after = await here.LookAsync(id);
            Assert.False(after!.IsFinished);
            Assert.False(after.IsStarted);
        }

        // Closed before the time was sent. In this test, since BookOrbit takes few sign-ins a minute.
        var last = server.IdOf(server.Listing.Books[0].Id);
        here.Places.Report(last, TimeSpan.FromSeconds(95), null);
        here.Places.SetUnsent(last, TimeSpan.FromSeconds(50));
        here.Places.Dispose();
        var restarted = new Device(Path.Combine(_folder, "here"), here.Store);
        await restarted.Servers.LoadAsync();
        Assert.Equal(TimeSpan.FromSeconds(50), restarted.Places.Find(last)!.Unsent);
        await restarted.Sync.SendWaitingAsync();
        Assert.Equal((false, TimeSpan.Zero), (restarted.Places.Find(last)!.NeedsSync, restarted.Places.Find(last)!.Unsent));
        Assert.Equal(95, (await there.LookAsync(last))!.Position.TotalSeconds, 2.0);
    }

    [Fact]
    public async Task A_worn_out_token_is_renewed()
    {
        Assert.SkipUnless(Address is not null, "no test server given");
        Assert.SkipUnless(Key is null, "an API key has no sign-in");
        var first = new Device(Path.Combine(_folder, "first"));
        var connected = await first.ConnectAsync();
        var kept = Assert.Single(first.Store.Servers);
        var id = connected.IdOf(connected.Listing.Books[0].Id);

        var next = new Device(Path.Combine(_folder, "next"));
        next.Store.Servers = [kept with { AccessToken = kept.AccessToken![..^4] + "AAAA" }];
        await next.Servers.LoadAsync();
        await next.Servers.All[0].RefreshAsync();
        Assert.NotEmpty(next.Servers.All[0].Listing.Books);
        Assert.NotEqual(kept.RefreshToken, next.Store.Servers[0].RefreshToken);
        Assert.NotEmpty((await next.Source.ResolveAsync(id, false, default)).Segments!);
    }

    [Fact]
    public async Task A_wrong_password_is_refused()
    {
        Assert.SkipUnless(Address is not null, "no test server given");
        Assert.SkipUnless(Key is null, "an API key has no sign-in");
        var device = new Device(_folder);
        var found = await device.Servers.FindAsync(Address, default);
        var refused = await Assert.ThrowsAsync<AudiobookException>(
            () => device.Servers.ConnectWithPasswordAsync(found, User, Password + "x", default));
        Assert.Equal(AudiobookProblem.WrongPassword, refused.Problem);
    }
}
