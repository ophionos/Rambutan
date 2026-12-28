using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.Spoken.Tests;

internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _now.UtcTicks;

    public void Advance(double seconds) => _now += TimeSpan.FromSeconds(seconds);
}

internal sealed record Asked(string Method, Uri Address, string? Token, string? Refresh, JsonObject? Body)
{
    public string Path => Address.AbsolutePath;
}

/// <summary>Answers requests from a function and remembers them.</summary>
internal sealed class FakeHandler(Func<Asked, HttpResponseMessage> answer) : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly List<Asked> _asked = [];

    public Func<Asked, HttpResponseMessage> Answer { get; set; } = answer;
    public TimeSpan Delay { get; set; }

    public IReadOnlyList<Asked> Requests
    {
        get { lock (_gate) return [.. _asked]; }
    }

    public IReadOnlyList<Asked> To(string pathEnd) => [.. Requests.Where(r => r.Path.EndsWith(pathEnd, StringComparison.Ordinal))];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Assert.StartsWith("Rambutan/", request.Headers.UserAgent.ToString());
        Assert.DoesNotContain("token", request.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct)) as JsonObject;
        var asked = new Asked(
            request.Method.Method, request.RequestUri, request.Headers.Authorization?.Parameter,
            request.Headers.TryGetValues("x-refresh-token", out var refresh) ? refresh.Single() : null, body);
        lock (_gate)
            _asked.Add(asked);
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, ct);
        return Answer(asked);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode status, string? body = null) =>
        new(status) { Content = new StringContent(body ?? "") };

    public static HttpResponseMessage Redirect(string to) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };
}

internal sealed class MemoryStore : IAudiobookServerStore
{
    public List<AudiobookServer> Servers { get; set; } = [];
    public Action<IReadOnlyList<AudiobookServer>>? Saving { get; set; }

    public IReadOnlyList<AudiobookServer> Load() => Servers;

    public bool Save(IReadOnlyList<AudiobookServer> servers)
    {
        Saving?.Invoke(servers);
        Servers = [.. servers];
        return true;
    }
}

internal static class Tokens
{
    /// <summary>A token that says when it ends, as the servers' do.</summary>
    public static string Until(DateTimeOffset end, string name = "t") =>
        $"h.{Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"exp":{{end.ToUnixTimeSeconds()}},"n":"{{name}}"}""")).TrimEnd('=')}.s";
}

/// <summary>An Audiobookshelf with one library: sessions, places and rotating tokens, as its source has them.</summary>
internal sealed class FakeAudiobookshelf
{
    public const string Base = "https://books.example/abs";
    public static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private int _made;

    public FakeAudiobookshelf()
    {
        Clock = new ManualClock(Start);
        Access = Tokens.Until(Start.AddHours(1), "a0");
        Http = new FakeHandler(Answer);
    }

    public ManualClock Clock { get; }
    public FakeHandler Http { get; }
    public string Access { get; set; }
    public string Refresh { get; set; } = "r0";
    public string Version { get; set; } = "2.30.0";
    public bool IsDown { get; set; }
    public int Books { get; set; } = 3;
    public string? Session { get; set; }
    public double Listened { get; set; }
    public Dictionary<string, JsonObject> Progress { get; } = [];

    public AudiobookServer Connected => new(AudiobookServerKind.Audiobookshelf, new Uri(Base), "sam") { AccessToken = Access, RefreshToken = Refresh };

    public void SetProgress(string book, double seconds, DateTimeOffset at, bool finished = false) => Progress[book] = new JsonObject
    {
        ["libraryItemId"] = book, ["currentTime"] = seconds, ["duration"] = 7200, ["isFinished"] = finished,
        ["lastUpdate"] = at.ToUnixTimeMilliseconds(),
    };

    private HttpResponseMessage Answer(Asked asked)
    {
        if (IsDown)
            throw new HttpRequestException("down");
        if (!asked.Path.StartsWith("/abs/", StringComparison.Ordinal))
            return FakeHandler.Status(HttpStatusCode.NotFound, "<html>");
        var path = asked.Path["/abs/".Length..];
        switch (path)
        {
            case "status":
                return FakeHandler.Json($$"""{"app":"audiobookshelf","serverVersion":"{{Version}}","isInit":true,"authMethods":["local"]}""");
            case "login":
                return asked.Body!["password"]!.GetValue<string>() == "right"
                    ? FakeHandler.Json(User())
                    : FakeHandler.Status(HttpStatusCode.Unauthorized, "Unauthorized");
            case "auth/refresh":
                if (asked.Refresh != Refresh)
                    return FakeHandler.Status(HttpStatusCode.Unauthorized);
                _made++;
                Access = Tokens.Until(Clock.GetUtcNow().AddHours(1), "a" + _made);
                Refresh = "r" + _made;
                return FakeHandler.Json(User());
        }
        if (path.StartsWith("public/session/", StringComparison.Ordinal))
            return FakeHandler.Status(path.StartsWith($"public/session/{Session}/", StringComparison.Ordinal) ? HttpStatusCode.PartialContent : HttpStatusCode.NotFound);
        if (path.EndsWith("/cover", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]) };
        if (asked.Token != Access)
            return FakeHandler.Status(HttpStatusCode.Unauthorized, "Unauthorized");
        if (path == "api/libraries")
            return FakeHandler.Json("""{"libraries":[{"id":"lib","name":"Books","mediaType":"book"},{"id":"pod","name":"Casts","mediaType":"podcast"}]}""");
        if (path == "api/libraries/lib/items")
        {
            var page = int.Parse(System.Web.HttpUtility.ParseQueryString(asked.Address.Query)["page"]!);
            var items = Enumerable.Range(page * 200, 200).Where(i => i < Books).Select(i => Item(i, expanded: false));
            return FakeHandler.Json($$"""{"results":[{{string.Join(',', items)}}],"total":{{Books}}}""");
        }
        if (path == "api/me")
        {
            return FakeHandler.Json(new JsonObject
            {
                ["username"] = "sam",
                ["mediaProgress"] = new JsonArray([.. Progress.Values.Select(p => p.DeepClone())]),
            }.ToJsonString());
        }
        if (path.StartsWith("api/me/progress/", StringComparison.Ordinal))
        {
            var id = path["api/me/progress/".Length..];
            if (asked.Method == "PATCH")
            {
                var at = DateTimeOffset.FromUnixTimeMilliseconds(asked.Body!["lastUpdate"]!.GetValue<long>());
                SetProgress(id, asked.Body["currentTime"]?.GetValue<double>() ?? 0, at, asked.Body["isFinished"]?.GetValue<bool>() ?? false);
                return FakeHandler.Status(HttpStatusCode.OK, "OK");
            }
            return Progress.TryGetValue(id, out var has) ? FakeHandler.Json(has.ToJsonString()) : FakeHandler.Status(HttpStatusCode.NotFound);
        }
        if (path == "api/session/local")
        {
            var body = asked.Body!;
            var id = body["libraryItemId"]!.GetValue<string>();
            var at = body["updatedAt"]!.GetValue<long>();
            Listened += body["timeListening"]!.GetValue<double>();
            if (!Progress.TryGetValue(id, out var has) || has["lastUpdate"]!.GetValue<long>() <= at)
                SetProgress(id, body["currentTime"]!.GetValue<double>(), DateTimeOffset.FromUnixTimeMilliseconds(at));
            return FakeHandler.Status(HttpStatusCode.OK, "OK");
        }
        if (path.StartsWith("api/session/", StringComparison.Ordinal))
        {
            var parts = path.Split('/');
            if (parts[2] != Session)
                return FakeHandler.Status(HttpStatusCode.NotFound);
            // A session can close without a place.
            if (asked.Body is { } body)
            {
                Listened += body["timeListened"]!.GetValue<double>();
                SetProgress("b1", body["currentTime"]!.GetValue<double>(), Clock.GetUtcNow());
            }
            if (parts[3] == "close")
                Session = null;
            return FakeHandler.Status(HttpStatusCode.OK, "OK");
        }
        if (path == "api/items/b1/play")
        {
            Assert.True(asked.Body!["forceDirectPlay"]!.GetValue<bool>());
            Session = "s" + ++_made;
            var at = Progress.GetValueOrDefault("b1")?["currentTime"]?.GetValue<double>() ?? 0;
            return FakeHandler.Json($$"""{"id":"{{Session}}","startTime":{{at}},"duration":7200,"chapters":[],"audioTracks":[{{Tracks}}]}""");
        }
        return path == "api/items/b1" ? FakeHandler.Json(Item(1, expanded: true)) : FakeHandler.Status(HttpStatusCode.NotFound);
    }

    private const string Tracks =
        """{"index":1,"title":"Part one.mp3","startOffset":0,"duration":3600},{"index":2,"title":"Part two.mp3","startOffset":3600,"duration":3600}""";

    private string User() => $$$"""{"user":{"username":"sam","accessToken":"{{{Access}}}","refreshToken":"{{{Refresh}}}"},"serverSettings":{"version":"{{{Version}}}"}}""";

    private static string Item(int i, bool expanded) => expanded
        ? $$$"""
          {"id":"b{{{i}}}","libraryId":"lib","mediaType":"book","addedAt":1735000000000,"updatedAt":5,"media":{"duration":7200,"coverPath":"/x",
          "metadata":{"title":"Book {{{i}}}","authors":[{"name":"A. Writer"}],"narrators":["N. Reader"],"series":[{"name":"Row","sequence":"2"}],"description":"<p>One.</p><p>Two &amp; three.</p>"},
          "chapters":[],"tracks":[{{{Tracks}}}]}}
          """
        : $$$"""
          {"id":"b{{{i}}}","libraryId":"lib","mediaType":"book","addedAt":{{{1735000000000 + i}}},"updatedAt":5,"media":{"duration":7200,"numTracks":{{{(i == 2 ? 0 : 2)}}},"coverPath":"/x",
          "metadata":{"title":"Book {{{i}}}","authorName":"A. Writer, B. Other","narratorName":"N. Reader","seriesName":"Row #2, Other #1"} } }
          """;
}

/// <summary>A BookOrbit with one book of two files.</summary>
internal sealed class FakeBookOrbit
{
    public const string Base = "http://orbit.example:3000";
    public static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private int _made;

    public FakeBookOrbit()
    {
        Clock = new ManualClock(Start);
        Access = Tokens.Until(Start.AddMinutes(15), "a0");
        Http = new FakeHandler(Answer);
    }

    public ManualClock Clock { get; }
    public FakeHandler Http { get; }
    public string Access { get; set; }
    public string Refresh { get; set; } = "r0";
    public string? KeyOnlyReads { get; set; }
    public bool IsOld { get; set; }
    public string LoginError { get; set; } = "";
    public JsonObject? State { get; set; }
    public string Manifest { get; set; } = "m1";
    public string LastAsset { get; set; } = "aud_2";
    public List<string> Statuses { get; } = [];
    public string? RedirectAudioTo { get; set; }

    public AudiobookServer Connected => new(AudiobookServerKind.BookOrbit, new Uri(Base), "sam") { AccessToken = Access, RefreshToken = Refresh };

    public void SetState(string asset, long ms, DateTimeOffset at, bool completed = false) => State = new JsonObject
    {
        ["assetId"] = asset, ["positionMs"] = ms, ["percentage"] = 10, ["completed"] = completed,
        ["capturedAt"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
        ["revision"] = (State?["revision"]?.GetValue<int>() ?? 0) + 1, ["manifestRevision"] = Manifest,
    };

    private HttpResponseMessage Answer(Asked asked)
    {
        if (!asked.Path.StartsWith("/api/v1/", StringComparison.Ordinal))
            return FakeHandler.Json("<!doctype html>");
        var path = asked.Path["/api/v1/".Length..];
        switch (path)
        {
            case "server-identity":
                return IsOld ? FakeHandler.Status(HttpStatusCode.NotFound) : FakeHandler.Json("""{"product":"bookorbit","protocolVersion":1}""");
            case "auth/login-options":
                return FakeHandler.Json("""{"passwordLoginEnabled":true,"oidcProviders":[]}""");
            case "auth/login":
                Assert.Equal("native", asked.Body!["clientKind"]!.GetValue<string>());
                return asked.Body["password"]!.GetValue<string>() == "right"
                    ? FakeHandler.Json(Pair())
                    : FakeHandler.Json($$"""{"statusCode":401,"errorCode":"{{LoginError}}"}""", HttpStatusCode.Unauthorized);
            case "auth/refresh":
                if (asked.Body!["refreshToken"]!.GetValue<string>() != Refresh)
                    return FakeHandler.Status(HttpStatusCode.Unauthorized);
                _made++;
                Access = Tokens.Until(Clock.GetUtcNow().AddMinutes(15), "a" + _made);
                Refresh = "r" + _made;
                return FakeHandler.Json(Pair());
        }
        if (asked.Token != Access && asked.Token != KeyOnlyReads)
            return FakeHandler.Status(HttpStatusCode.Unauthorized);
        if (asked.Token == KeyOnlyReads && asked.Method is "PUT" or "PATCH")
            return FakeHandler.Json("""{"statusCode":403,"errorCode":"API_KEY_READ_ONLY"}""", HttpStatusCode.Forbidden);
        switch (path)
        {
            case "app-info":
                return FakeHandler.Json("""{"version":"3.9.0"}""");
            case "auth/me":
                return FakeHandler.Json("""{"id":3,"username":"sam"}""");
            case "libraries":
                return FakeHandler.Json("""[{"id":2,"name":"All"}]""");
            case "libraries/2/books":
                return FakeHandler.Json("""
                    {"items":[{"id":482,"libraryId":2,"title":"The Long Way","authors":["A. Writer"],"narrators":[],"seriesName":"Row","seriesIndex":1,
                    "files":[{"id":901,"format":"m4b"}],"readingProgress":12.4,"hasCover":true,"coverVersion":"v1","addedAt":"2026-10-01T08:00:00.000Z"},
                    {"id":483,"libraryId":2,"title":"Only text","files":[{"id":902,"format":"epub"}]}],"total":2}
                    """);
            case "dashboard/scrollers/continue-listening":
                return FakeHandler.Json("""{"books":[{"id":482,"title":"The Long Way","files":[{"id":901,"format":"m4b"}]}],"total":1}""");
            case "books/482":
                return FakeHandler.Json("""{"id":482,"libraryId":2,"title":"The Long Way","authors":[{"id":1,"name":"A. Writer"}],"description":"About","audioMetadata":{"narrators":[{"id":2,"name":"N. Reader"}]}}""");
            case "books/482/status":
                Statuses.Add(asked.Body!["status"]!.GetValue<string>());
                return FakeHandler.Json("{}");
            case "audiobooks/482/manifest":
                return FakeHandler.Json($$"""
                    {"revision":"{{Manifest}}","assets":[{"assetId":"{{LastAsset}}","fileId":902,"sequence":1,"durationMs":3600000},{"assetId":"aud_1","fileId":901,"sequence":0,"durationMs":3600000}],
                    "chapters":[],"totalDurationMs":7200000}
                    """);
            case "audiobooks/482/playback-state":
                return asked.Method == "PUT" ? Put(asked.Body!) : FakeHandler.Json(State?.ToJsonString() ?? "null");
        }
        if (path.EndsWith("/content", StringComparison.Ordinal))
            return RedirectAudioTo is { } to ? FakeHandler.Redirect(to) : FakeHandler.Status(HttpStatusCode.PartialContent);
        if (path.EndsWith("/sessions", StringComparison.Ordinal))
            return FakeHandler.Status(HttpStatusCode.NoContent);
        return FakeHandler.Status(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage Put(JsonObject body)
    {
        if (body["manifestRevision"]!.GetValue<string>() != Manifest)
            return FakeHandler.Status(HttpStatusCode.PreconditionFailed);
        if (body["baseRevision"]!.GetValue<int>() != (State?["revision"]?.GetValue<int>() ?? 0))
            return FakeHandler.Status(HttpStatusCode.Conflict);
        var asset = body["assetId"]!.GetValue<string>();
        if (asset != "aud_1" && asset != LastAsset)
            return FakeHandler.Status(HttpStatusCode.BadRequest);
        var ms = body["positionMs"]!.GetValue<long>();
        SetState(asset, ms, DateTimeOffset.Parse(body["capturedAt"]!.GetValue<string>()), asset == LastAsset && ms >= 3600000);
        return FakeHandler.Json(State!.ToJsonString());
    }

    private string Pair() => $$$"""{"accessToken":"{{{Access}}}","refreshToken":"{{{Refresh}}}","user":{"username":"sam","isDefaultPassword":false}}""";
}
