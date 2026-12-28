using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.Spoken.Tests;

public sealed class AudiobookTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("rambutan-books").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>The app's side of one fake server.</summary>
    private sealed class App
    {
        public App(string folder, FakeHandler handler, ManualClock clock, params AudiobookServer[] connected)
        {
            Clock = clock;
            Store.Servers = [.. connected];
            Places = new SpokenPlaces(new SpokenPlaceStore(folder), clock: clock);
            Servers = new AudiobookServers(Store, new AudiobookHttp("1.0", handler), Places, Path.Combine(folder, "audiobooks"), () => IsOn, clock);
            Source = new AudiobookSource(Servers, Places, () => IsOn, (ex, _) => ex.Problem.ToString());
            Sync = new AudiobookSync(Servers, Places, () => IsOn, (id, at) => { Moved.Add((id, at)); return Task.CompletedTask; }, clock);
        }

        public ManualClock Clock { get; }
        public MemoryStore Store { get; } = new();
        public SpokenPlaces Places { get; }
        public AudiobookServers Servers { get; }
        public AudiobookSource Source { get; }
        public AudiobookSync Sync { get; }
        public bool IsOn { get; set; } = true;
        public List<(string, TimeSpan)> Moved { get; } = [];

        public async Task<ConnectedServer> LoadedAsync()
        {
            await Servers.LoadAsync();
            return Servers.All[0];
        }

        /// <summary>Plays for so many seconds, as the listeners are told of it.</summary>
        public async Task ListenAsync(string id, double from, int seconds, double speed = 1)
        {
            for (var i = 1; i <= seconds; i++)
            {
                Clock.Advance(1);
                Places.Report(id, TimeSpan.FromSeconds(from + i * speed), TimeSpan.FromHours(2));
                Sync.OnProgress();
                if (i % 15 == 0)
                    await Settled();
            }
        }

        public Task Settled() => Sync.SendWaitingAsync();
    }

    private App With(FakeAudiobookshelf server) => new(_folder, server.Http, server.Clock, server.Connected);
    private App With(FakeBookOrbit server) => new(_folder, server.Http, server.Clock, server.Connected);

    private static async Task<AudiobookException> Fails(AudiobookProblem problem, Func<Task> work)
    {
        var ex = await Assert.ThrowsAsync<AudiobookException>(work);
        Assert.Equal(problem, ex.Problem);
        return ex;
    }

    // Finding a server

    [Theory]
    [InlineData("books.example/abs")]
    [InlineData("https://books.example/abs/")]
    [InlineData("https://books.example/abs/library/lib?x=1")]
    public async Task Finds_audiobookshelf_below_its_path(string typed)
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var found = await app.Servers.FindAsync(typed, default);
        Assert.Equal((AudiobookServerKind.Audiobookshelf, new Uri(FakeAudiobookshelf.Base), true), (found.Kind, found.Address, found.TakesPassword));
    }

    [Fact]
    public async Task Tries_audiobookshelfs_own_path_and_http()
    {
        var handler = new FakeHandler(a => a.Address.Scheme == "https"
            ? throw new HttpRequestException("no TLS")
            : a.Path == "/audiobookshelf/status"
                ? FakeHandler.Json("""{"app":"audiobookshelf","serverVersion":"2.26.0","authMethods":["openid"]}""")
                : FakeHandler.Status(HttpStatusCode.NotFound));
        var app = new App(_folder, handler, new ManualClock(FakeAudiobookshelf.Start));
        var found = await app.Servers.FindAsync("nas:13378", default);
        Assert.Equal("http://nas:13378/audiobookshelf", found.Address.AbsoluteUri);
        Assert.False(found.TakesPassword);
        Assert.False(found.IsEncrypted);
        Assert.Single(handler.Requests, r => r.Address.Scheme == "https");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finds_bookorbit_with_and_without_its_identity(bool isOld)
    {
        var server = new FakeBookOrbit { IsOld = isOld };
        var found = await With(server).Servers.FindAsync(FakeBookOrbit.Base, default);
        Assert.Equal(AudiobookServerKind.BookOrbit, found.Kind);
    }

    [Fact]
    public async Task Says_why_there_is_no_server()
    {
        var server = new FakeAudiobookshelf { Version = "2.25.1" };
        var app = With(server);
        Assert.Equal("2.26.0", (await Fails(AudiobookProblem.TooOld, () => app.Servers.FindAsync("books.example/abs", default))).Detail);
        await Fails(AudiobookProblem.NotAnAddress, () => app.Servers.FindAsync("my server", default));
        await Fails(AudiobookProblem.NotAnAddress, () => app.Servers.FindAsync("ftp://x", default));
        server.Http.Answer = _ => FakeHandler.Json("""{"hello":1}""");
        await Fails(AudiobookProblem.NotAServer, () => app.Servers.FindAsync("x.example", default));
        server.Http.Answer = _ => FakeHandler.Status(HttpStatusCode.OK, "{oops");
        await Fails(AudiobookProblem.NotAServer, () => app.Servers.FindAsync("x.example", default));
        server.Http.Answer = _ => throw new HttpRequestException("gone");
        await Fails(AudiobookProblem.Unreachable, () => app.Servers.FindAsync("x.example", default));
        server.Http.Answer = _ => FakeHandler.Redirect("https://login.other.example/start?rd=1");
        Assert.Equal("https://login.other.example/start",
            (await Fails(AudiobookProblem.Redirected, () => app.Servers.FindAsync("x.example", default))).Detail);
    }

    [Fact]
    public async Task Follows_a_redirect_to_https_on_the_same_host()
    {
        var server = new FakeAudiobookshelf();
        var fake = server.Http.Answer;
        server.Http.Answer = a => a.Address.Scheme == "http" ? FakeHandler.Redirect(a.Address.AbsoluteUri.Replace("http:", "https:")) : fake(a);
        Assert.Equal(FakeAudiobookshelf.Base, (await With(server).Servers.FindAsync("http://books.example/abs", default)).Address.AbsoluteUri);
    }

    [Fact]
    public async Task A_certificate_that_isnt_trusted_stops_the_search()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var tls = new SslStream(client.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(certificate);
            }
            catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
            {
            }
        });
        var handler = AudiobookHttp.NewHandler();
        handler.UseProxy = false;
        var servers = new AudiobookServers(new MemoryStore(), new AudiobookHttp("1.0", handler),
            new SpokenPlaces(new SpokenPlaceStore(_folder)), _folder, () => true);

        await Fails(AudiobookProblem.Certificate, () => servers.FindAsync($"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", default));
        await serving;
    }

    // Signing in

    [Fact]
    public async Task Signs_in_with_a_password_once_and_never_keeps_it()
    {
        var server = new FakeAudiobookshelf();
        var app = new App(_folder, server.Http, server.Clock);
        var found = await app.Servers.FindAsync(FakeAudiobookshelf.Base, default);

        await Fails(AudiobookProblem.WrongPassword, () => app.Servers.ConnectWithPasswordAsync(found, "sam", "wrong", default));
        Assert.Single(server.Http.To("/login"));
        Assert.Empty(app.Servers.All);

        var connected = await app.Servers.ConnectWithPasswordAsync(found, "Sam", "right", default);
        var kept = Assert.Single(app.Store.Servers);
        Assert.Equal(("sam", server.Access, "r0"), (kept.Username, kept.AccessToken, kept.RefreshToken));
        Assert.Equal(kept.Key, connected.Key);
    }

    [Theory]
    [InlineData("account_locked", AudiobookProblem.AccountLocked)]
    [InlineData("password_auth_disabled", AudiobookProblem.PasswordSignInOff)]
    [InlineData("", AudiobookProblem.WrongPassword)]
    public async Task Bookorbit_says_why_it_refuses(string code, AudiobookProblem problem)
    {
        var server = new FakeBookOrbit { LoginError = code };
        var app = new App(_folder, server.Http, server.Clock);
        var found = await app.Servers.FindAsync(FakeBookOrbit.Base, default);
        await Fails(problem, () => app.Servers.ConnectWithPasswordAsync(found, "sam", "wrong", default));
        Assert.Single(server.Http.To("/auth/login"));
    }

    [Fact]
    public async Task Signs_in_with_a_key()
    {
        var server = new FakeBookOrbit { KeyOnlyReads = "bok_1" };
        var app = new App(_folder, server.Http, server.Clock);
        var found = await app.Servers.FindAsync(FakeBookOrbit.Base, default);
        await Fails(AudiobookProblem.KeyRefused, () => app.Servers.ConnectWithKeyAsync(found, "bok_2", default));
        await Fails(AudiobookProblem.KeyRefused, () => app.Servers.ConnectWithKeyAsync(found, "bok\n1", default));
        await app.Servers.ConnectWithKeyAsync(found, " bok_1 ", default);
        Assert.Equal(("bok_1", "sam"), (app.Store.Servers[0].ApiKey, app.Store.Servers[0].Username));
    }

    // Tokens

    [Fact]
    public async Task Requests_at_once_share_one_refresh_and_the_new_token_is_kept_first()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        server.Clock.Advance(2 * 3600);
        server.Http.Delay = TimeSpan.FromMilliseconds(20);
        var usedBeforeKept = false;
        app.Store.Saving = kept => usedBeforeKept |= server.Http.Requests.Any(r => r.Token == kept[0].AccessToken);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => connected.Client.LibrariesAsync(default)));

        Assert.Equal("r0", Assert.Single(server.Http.To("/auth/refresh")).Refresh);
        Assert.False(usedBeforeKept);
        Assert.Equal("r1", app.Store.Servers[0].RefreshToken);
        Assert.DoesNotContain(server.Http.To("/api/libraries"), r => r.Token != server.Access);
    }

    [Fact]
    public async Task A_401_refreshes_once_and_a_refused_refresh_ends_the_sign_in()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        server.Access = "other";
        await connected.Client.LibrariesAsync(default);
        Assert.Single(server.Http.To("/auth/refresh"));

        (server.Access, server.Refresh) = ("another", "gone");
        await Fails(AudiobookProblem.SignInAgain, () => connected.Client.LibrariesAsync(default));
        Assert.True(connected.NeedsSignIn);
        Assert.Null(app.Store.Servers[0].RefreshToken);
        var before = server.Http.Requests.Count;
        await Fails(AudiobookProblem.SignInAgain, () => connected.Client.LibrariesAsync(default));
        Assert.Equal(before, server.Http.Requests.Count);
    }

    [Fact]
    public async Task A_refresh_that_gets_no_answer_keeps_the_sign_in()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        server.Clock.Advance(2 * 3600);
        server.IsDown = true;
        await Fails(AudiobookProblem.Unreachable, () => connected.Client.LibrariesAsync(default));
        Assert.False(connected.NeedsSignIn);
        server.IsDown = false;
        Assert.Single(await connected.Client.LibrariesAsync(default));
    }

    [Fact]
    public async Task A_redirect_is_an_error_and_takes_no_credential_along()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        server.Http.Answer = _ => FakeHandler.Redirect("https://evil.example/api/libraries");
        await Fails(AudiobookProblem.Redirected, () => connected.Client.LibrariesAsync(default));
        Assert.All(server.Http.Requests, r => Assert.Equal("books.example", r.Address.Host));
    }

    [Fact]
    public async Task Off_sends_nothing_and_reads_no_key()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        app.IsOn = false;
        await Fails(AudiobookProblem.Off, () => connected.RefreshAsync());
        await Assert.ThrowsAsync<SpokenUnavailableException>(() => app.Source.ResolveAsync(connected.IdOf("b1"), false, default));
        Assert.Throws<AudiobookException>(() => { _ = app.Servers.FindAsync("x", default); });
        app.Places.Report(connected.IdOf("b1"), TimeSpan.FromMinutes(1), null);
        await app.Settled();
        Assert.Empty(server.Http.Requests);
    }

    // The list

    [Fact]
    public async Task Lists_every_page_without_ebooks_and_keeps_the_list()
    {
        var server = new FakeAudiobookshelf { Books = 450 };
        server.SetProgress("b7", 600, FakeAudiobookshelf.Start.AddDays(-1));
        var app = With(server);
        var connected = await app.LoadedAsync();
        Assert.False(connected.HasListing);
        await connected.RefreshAsync();

        Assert.Equal(449, connected.Listing.Books.Count);
        Assert.Equal(3, server.Http.To("/items").Count);
        var book = connected.Find("b1")!;
        Assert.Equal(("A. Writer, B. Other", "Row", "2"), (book.AuthorLine, book.Series, book.Sequence));
        Assert.Equal(TimeSpan.FromMinutes(10), app.Places.Find(connected.IdOf("b7"))!.Position);

        server.IsDown = true;
        var next = With(server);
        var again = await next.LoadedAsync();
        Assert.Equal(449, again.Listing.Books.Count);
        Assert.Equivalent(book, again.Find("b1"));
        await Fails(AudiobookProblem.Unreachable, () => again.RefreshAsync());
        Assert.Equal(449, again.Listing.Books.Count);
        var file = File.ReadAllText(Path.Combine(_folder, "audiobooks", again.Key + ".json"));
        Assert.DoesNotContain("books.example", file);
        Assert.DoesNotContain("r0", file);
    }

    [Fact]
    public async Task Lists_bookorbits_audiobooks_and_their_places()
    {
        var server = new FakeBookOrbit();
        server.SetState("aud_2", 60_000, FakeBookOrbit.Start.AddDays(-1));
        var app = With(server);
        var connected = await app.LoadedAsync();
        await connected.RefreshAsync();
        var book = Assert.Single(connected.Listing.Books);
        Assert.Equal(("The Long Way", "1", 0.124), (book.Title, book.Sequence, book.HeardFraction));
        Assert.Equal(TimeSpan.FromMinutes(61), app.Places.Find(connected.IdOf("482"))!.Position);
    }

    [Theory]
    [InlineData("""{"libraries":"none"}""")]
    [InlineData("""{"libraries":[{"id":4},null,7,{"mediaType":"book"}]}""")]
    public async Task Strange_fields_read_as_nothing(string answer)
    {
        var server = new FakeAudiobookshelf();
        var connected = await With(server).LoadedAsync();
        server.Http.Answer = _ => FakeHandler.Json(answer);
        Assert.Empty(await connected.Client.LibrariesAsync(default));
        server.Http.Answer = _ => FakeHandler.Json("{\"libraries\":[");
        await Fails(AudiobookProblem.BadAnswer, () => connected.Client.LibrariesAsync(default));
    }

    [Fact]
    public async Task An_answer_without_end_is_cut_off()
    {
        var server = new FakeAudiobookshelf();
        var connected = await With(server).LoadedAsync();
        server.Http.Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) };
        await Fails(AudiobookProblem.BadAnswer, () => connected.Client.LibrariesAsync(default));
    }

    private sealed class Endless : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => count;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_books_page_has_its_text_and_its_files_as_chapters()
    {
        var server = new FakeAudiobookshelf();
        var connected = await With(server).LoadedAsync();
        var details = await connected.DetailsAsync("b1", default);
        Assert.Equal("One.\n\nTwo & three.", details.Description);
        Assert.Equal(["Part one", "Part two"], connected.ChaptersOf("b1").Select(c => c.Title));
    }

    [Fact]
    public async Task Covers_are_files_found_by_id()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        await connected.RefreshAsync();
        var covers = new AudiobookCovers(app.Servers, () => true);
        var came = new TaskCompletionSource<string>();
        covers.Changed += id => came.TrySetResult(id);
        var id = connected.IdOf("b1");
        Assert.Null(covers.PathFor(id));
        covers.Request(id);
        covers.Request(id);
        Assert.Equal(id, await came.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(File.Exists(covers.PathFor(id)));
        Assert.Null(Assert.Single(server.Http.To("/cover")).Token);

        var next = new AudiobookCovers(app.Servers, () => true);
        next.Load();
        Assert.Equal(covers.PathFor(id), next.PathFor(id));
        next.Forget(connected.Key);
        Assert.Null(next.PathFor(id));
        Assert.Null(AudiobookCovers.Extension("<html>"u8));
    }

    // Playing

    [Fact]
    public async Task Audiobookshelf_plays_a_sessions_files_from_the_later_place()
    {
        var server = new FakeAudiobookshelf();
        server.SetProgress("b1", 4000, FakeAudiobookshelf.Start.AddHours(-1));
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        app.Places.Merge(new SpokenPlace(id, TimeSpan.FromSeconds(100), null, false, FakeAudiobookshelf.Start.AddHours(-2)));

        var media = await app.Source.ResolveAsync(id, false, default);

        Assert.Equal($"{FakeAudiobookshelf.Base}/public/session/s1/track/2", media.Segments![1].Url);
        Assert.Equal(TimeSpan.FromHours(1), media.Segments[1].Start);
        Assert.Null(media.Headers);
        Assert.Equal(TimeSpan.FromSeconds(4000), app.Places.Find(id)!.ResumeAt);
        Assert.Equal(2, app.Source.ChaptersOf(id).Count);

        app.Clock.Advance(60);
        app.Places.Report(id, TimeSpan.FromSeconds(5000), null);
        await app.Source.ResolveAsync(id, false, default);
        Assert.Equal(TimeSpan.FromSeconds(5000), app.Places.Find(id)!.ResumeAt);
    }

    [Fact]
    public async Task Bookorbit_gets_a_fresh_token_when_the_old_one_stops_working()
    {
        var server = new FakeBookOrbit();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("482");
        var media = await app.Source.ResolveAsync(id, false, default);
        Assert.Equal($"{FakeBookOrbit.Base}/api/v1/audiobooks/482/assets/aud_1/content", media.Url);
        Assert.Equal($"Bearer {server.Access}", media.Headers!["Authorization"]);

        var old = server.Access;
        media = await app.Source.ResolveAsync(id, true, default);
        Assert.NotEqual(old, server.Access);
        Assert.Equal($"Bearer {server.Access}", media.Headers!["Authorization"]);

        app.Clock.Advance(6 * 60);
        old = server.Access;
        await app.Source.ResolveAsync(id, false, default);
        Assert.NotEqual(old, server.Access);
    }

    [Fact]
    public async Task Audio_sent_from_another_host_is_refused()
    {
        var server = new FakeBookOrbit { RedirectAudioTo = "https://cdn.example/a" };
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("482");
        var ex = await Assert.ThrowsAsync<SpokenUnavailableException>(() => app.Source.ResolveAsync(id, false, default));
        Assert.Equal("Redirected", ex.Message);
    }

    [Fact]
    public async Task A_server_lost_mid_book_is_waited_for_and_one_never_reached_is_not()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        await app.Source.ResolveAsync(id, false, default);
        server.IsDown = true;
        await Assert.ThrowsAsync<OfflineException>(() => app.Source.ResolveAsync(id, true, default));
        await Assert.ThrowsAsync<SpokenUnavailableException>(() => app.Source.ResolveAsync(id, false, default));
        await Assert.ThrowsAsync<SpokenUnavailableException>(() => app.Source.ResolveAsync(id, true, default));
        await Assert.ThrowsAsync<SpokenUnavailableException>(() => app.Source.ResolveAsync(SpokenIds.Audiobook("ff", "1"), false, default));
    }

    // Keeping the server up to date

    [Fact]
    public async Task Sends_real_listening_time_whatever_the_speed_and_closes_the_session()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        await app.Source.ResolveAsync(id, false, default);
        app.Sync.OnPlaying(true);
        app.Sync.OnTrack(id);
        await app.ListenAsync(id, 1000, 40, speed: 2);
        app.Sync.OnPlaying(false);
        await app.Settled();

        Assert.Equal(40, server.Listened, 0.01);
        Assert.Equal(1080, server.Progress["b1"]["currentTime"]!.GetValue<double>());
        Assert.False(app.Places.Find(id)!.NeedsSync);

        app.Clock.Advance(3000);
        app.Sync.OnTrack(null);
        await app.Settled();
        Assert.Null(server.Session);
        Assert.Equal(40, server.Listened, 0.01);
    }

    [Fact]
    public async Task Places_kept_offline_are_sent_later_unless_the_server_has_a_later_one()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        var (behind, ahead) = (connected.IdOf("b5"), connected.IdOf("b6"));
        server.SetProgress("b5", 50, FakeAudiobookshelf.Start.AddDays(-1));
        app.Places.Report(behind, TimeSpan.FromSeconds(700), TimeSpan.FromHours(2));
        app.Places.Report(ahead, TimeSpan.FromSeconds(700), TimeSpan.FromHours(2));
        server.SetProgress("b6", 900, FakeAudiobookshelf.Start.AddMinutes(5));
        server.IsDown = true;
        await app.Settled();
        Assert.Equal(2, app.Places.Unsynced(_ => true).Count);

        server.IsDown = false;
        await app.Settled();
        Assert.Empty(app.Places.Unsynced(_ => true));
        Assert.Equal(700, server.Progress["b5"]["currentTime"]!.GetValue<double>());
        Assert.Equal(900, server.Progress["b6"]["currentTime"]!.GetValue<double>());
        Assert.Equal(TimeSpan.FromSeconds(900), app.Places.Find(ahead)!.Position);
    }

    [Fact]
    public async Task Time_heard_while_the_server_was_gone_is_sent_when_it_is_back()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        await app.Source.ResolveAsync(id, false, default);
        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        server.IsDown = true;
        await app.ListenAsync(id, 100, 30);
        server.IsDown = false;
        server.Session = null; // It was restarted.
        await app.ListenAsync(id, 130, 30);
        app.Sync.OnPlaying(false);
        await app.Settled();
        Assert.Equal(60, server.Listened, 0.01);
        Assert.Equal(160, server.Progress["b1"]["currentTime"]!.GetValue<double>());
    }

    [Fact]
    public async Task Time_not_sent_before_the_app_closed_is_sent_by_the_next_run_once()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        await app.Source.ResolveAsync(id, false, default);
        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        server.IsDown = true;
        await app.ListenAsync(id, 100, 30);
        await app.Sync.FinishAsync(TimeSpan.FromSeconds(10));
        app.Places.Dispose();
        Assert.Equal(0, server.Listened);

        server.IsDown = false;
        server.Session = null;
        for (var run = 0; run < 2; run++)
        {
            var next = With(server);
            await next.LoadedAsync();
            await next.Settled();
            next.Places.Dispose();
            Assert.Equal(30, server.Listened, 0.01);
            Assert.Equal(130, server.Progress["b1"]["currentTime"]!.GetValue<double>());
        }
    }

    [Fact]
    public async Task Finished_and_started_over_reach_audiobookshelf()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        app.Places.MarkFinished(id, TimeSpan.FromHours(2));
        await app.Settled();
        Assert.True(server.Progress["b1"]["isFinished"]!.GetValue<bool>());
        app.Clock.Advance(5);
        app.Places.MarkUnplayed(id);
        await app.Settled();
        Assert.False(server.Progress["b1"]["isFinished"]!.GetValue<bool>());
        Assert.Equal(0, server.Progress["b1"]["currentTime"]!.GetValue<double>());
    }

    [Fact]
    public async Task Bookorbit_gets_places_within_a_file_and_the_time_heard()
    {
        var server = new FakeBookOrbit();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("482");
        await app.Source.ResolveAsync(id, false, default);
        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        await app.ListenAsync(id, 3600, 30);
        app.Sync.OnPlaying(false);
        await app.Settled();

        Assert.Equal(("aud_2", 30_000L), (server.State!["assetId"]!.GetValue<string>(), server.State["positionMs"]!.GetValue<long>()));
        var heard = server.Http.To("/books/files/902/sessions");
        Assert.Equal(30, heard[^1].Body!["durationSeconds"]!.GetValue<int>());
        Assert.Single(heard.Select(h => h.Body!["sessionId"]!.GetValue<string>()).Distinct());
        Assert.DoesNotContain(heard, h => h.Body!.ContainsKey("source"));
    }

    [Fact]
    public async Task Bookorbit_conflicts_keep_the_later_place()
    {
        var server = new FakeBookOrbit();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("482");
        await app.Source.ResolveAsync(id, false, default);
        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        await app.ListenAsync(id, 100, 15);

        // Another device wrote before this one's next place: this one is later.
        server.SetState("aud_1", 5_000, app.Clock.GetUtcNow());
        await app.ListenAsync(id, 115, 15);
        Assert.Equal(130_000, server.State!["positionMs"]!.GetValue<long>());

        // And one that wrote later than this one stopped.
        app.Sync.OnPlaying(false);
        await app.Settled();
        app.Places.Report(id, TimeSpan.FromSeconds(140), null);
        server.SetState("aud_2", 7_000, app.Clock.GetUtcNow().AddSeconds(30));
        app.Sync.OnTrack(null);
        await app.Settled();
        Assert.Equal(7_000, server.State!["positionMs"]!.GetValue<long>());
        Assert.Equal(TimeSpan.FromSeconds(3607), app.Places.Find(id)!.Position);
        Assert.False(app.Places.Find(id)!.NeedsSync);
    }

    [Fact]
    public async Task Bookorbit_files_that_changed_are_found_again()
    {
        var server = new FakeBookOrbit();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("482");
        await app.Source.ResolveAsync(id, false, default);
        (server.Manifest, server.LastAsset) = ("m2", "aud_3");
        app.Places.Report(id, TimeSpan.FromSeconds(3700), TimeSpan.FromHours(2));
        await app.Settled();
        Assert.Equal(("aud_3", 100_000L), (server.State!["assetId"]!.GetValue<string>(), server.State["positionMs"]!.GetValue<long>()));
    }

    [Fact]
    public async Task A_key_that_only_reads_keeps_places_here()
    {
        var server = new FakeBookOrbit { KeyOnlyReads = "bok_1" };
        var app = new App(_folder, server.Http, server.Clock,
            new AudiobookServer(AudiobookServerKind.BookOrbit, new Uri(FakeBookOrbit.Base), "sam") { ApiKey = "bok_1" });
        var connected = await app.LoadedAsync();
        app.Places.Report(connected.IdOf("482"), TimeSpan.FromSeconds(700), null);
        await app.Settled();
        Assert.True(connected.IsReadOnly);
        var before = server.Http.Requests.Count;
        await app.Settled();
        Assert.Equal(before, server.Http.Requests.Count);
        Assert.Single(app.Places.Unsynced(_ => true));
    }

    [Fact]
    public async Task Goes_on_where_another_device_stopped()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        await app.Source.ResolveAsync(id, false, default);
        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        await app.ListenAsync(id, 100, 15);
        app.Sync.OnPlaying(false);
        await app.Settled();
        app.Clock.Advance(3600);
        server.SetProgress("b1", 2000, app.Clock.GetUtcNow());
        app.Clock.Advance(10);
        app.Sync.OnPlaying(true);
        await app.Settled();
        Assert.Equal((id, TimeSpan.FromSeconds(2000)), Assert.Single(app.Moved));
    }

    [Theory]
    [InlineData(15, false)]
    [InlineData(15, true)]
    [InlineData(90, false)]
    public async Task A_place_that_came_too_late_isnt_undone_by_a_moment_of_listening(int seconds, bool isClosed)
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        app.Places.Report(id, TimeSpan.FromSeconds(100), null);
        app.Clock.Advance(3600);
        server.SetProgress("b1", 2000, app.Clock.GetUtcNow());
        app.Clock.Advance(60);

        var answer = server.Http.Answer;
        server.Http.Answer = a => a.Path.Contains("me/progress") ? FakeHandler.Status(HttpStatusCode.ServiceUnavailable) : answer(a);
        await app.Source.ResolveAsync(id, false, default);
        Assert.Equal(100, app.Places.Find(id)!.Position.TotalSeconds);

        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        if (seconds > 15)
            await app.ListenAsync(id, 100, seconds - 15);
        server.Http.Answer = answer;
        if (isClosed)
        {
            await app.ListenAsync(id, 100, 10);
            app.Sync.OnTrack(null);
        }
        else
        {
            await app.ListenAsync(id, 100 + seconds - 15, 15);
        }
        await app.Settled();

        if (seconds > 60)
        {
            Assert.Empty(app.Moved); // Heard for long enough: the later place wins, as ever.
            Assert.False(app.Places.Find(id)!.NeedsSync);
        }
        else if (isClosed)
        {
            Assert.Equal(2000, app.Places.Find(id)!.Position.TotalSeconds);
        }
        else
        {
            Assert.Equal((id, TimeSpan.FromSeconds(2000)), Assert.Single(app.Moved));
        }
        if (seconds <= 60)
            Assert.Equal(2000, server.Progress["b1"]["currentTime"]!.GetValue<double>());
    }

    [Fact]
    public async Task Closing_a_book_paused_long_ago_leaves_the_place_heard_elsewhere()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        await app.Source.ResolveAsync(id, false, default);
        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        await app.ListenAsync(id, 100, 20);
        app.Sync.OnPlaying(false);
        await app.Settled();

        app.Clock.Advance(3600);
        server.SetProgress("b1", 2000, app.Clock.GetUtcNow());
        app.Clock.Advance(60);
        app.Sync.OnTrack(null);
        await app.Settled();
        Assert.Equal(2000, server.Progress["b1"]["currentTime"]!.GetValue<double>());
    }

    [Fact]
    public async Task The_last_place_waits_for_no_slow_server()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var id = (await app.LoadedAsync()).IdOf("b1");
        app.Sync.OnTrack(id);
        app.Sync.OnPlaying(true);
        app.Places.Report(id, TimeSpan.FromSeconds(500), null);
        server.Http.Delay = TimeSpan.FromSeconds(20);
        var began = Environment.TickCount64;
        await app.Sync.FinishAsync(TimeSpan.FromMilliseconds(200));
        await app.Sync.DisposeAsync();
        Assert.True(Environment.TickCount64 - began < 5000);
        Assert.True(app.Places.Find(id)!.NeedsSync);
    }

    [Fact]
    public async Task Servers_clock_that_is_wrong_doesnt_win()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        var id = connected.IdOf("b1");
        var fake = server.Http.Answer;
        server.Http.Answer = a =>
        {
            var answer = fake(a);
            answer.Headers.Date = app.Clock.GetUtcNow().AddHours(3);
            return answer;
        };
        // On its clock an hour ago is two hours from now.
        server.SetProgress("b1", 50, FakeAudiobookshelf.Start.AddHours(2));
        app.Places.Report(id, TimeSpan.FromSeconds(700), null);
        await connected.RefreshAsync();
        Assert.Equal(TimeSpan.FromSeconds(700), app.Places.Find(id)!.Position);
        await app.Settled();
        Assert.Equal(700, server.Progress["b1"]["currentTime"]!.GetValue<double>());
    }

    [Fact]
    public async Task Disconnect_ends_the_session_and_forgets_the_list()
    {
        var server = new FakeAudiobookshelf();
        var app = With(server);
        var connected = await app.LoadedAsync();
        await connected.RefreshAsync();
        app.Places.Report(connected.IdOf("b1"), TimeSpan.FromSeconds(700), null);
        await app.Servers.DisconnectAsync(connected);
        Assert.Equal("r0", Assert.Single(server.Http.To("/logout")).Refresh);
        Assert.Empty(app.Store.Servers);
        Assert.False(File.Exists(Path.Combine(_folder, "audiobooks", connected.Key + ".json")));
        Assert.NotNull(app.Places.Find(connected.IdOf("b1")));
    }
}
