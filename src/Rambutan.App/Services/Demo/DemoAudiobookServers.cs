using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;

namespace Rambutan.App.Services.Demo;

/// <summary>
/// Two audiobook servers for demo mode, each with a dozen invented books, answered
/// through the real clients:
/// <list type="bullet">
/// <item><c>shelf.demo</c>: an Audiobookshelf under <c>/audiobookshelf</c>, with two libraries.</item>
/// <item><c>http://orbit.demo</c>: a BookOrbit without encryption.</item>
/// </list>
/// Both take the name and the password <c>demo</c>, or the API key <c>demo-key</c>.
/// <c>old.demo</c> is an Audiobookshelf too old to use, <c>website.demo</c> neither
/// server, and nothing answers at any other address. Places last for the run, which
/// starts with "Small Hours" and "The Meridian Thief" just heard on another device.
/// <c>RAMBUTAN_DEMO_FAIL=audiobooks</c> fails every request as if offline;
/// <c>audiobooks-expired</c> (named only) refuses sign-ins made in an earlier run.
/// </summary>
public sealed class DemoAudiobookServers : HttpMessageHandler
{
    public const string Area = "audiobooks";
    public const string ExpiredArea = "audiobooks-expired";
    private const string Password = "demo";
    private const string Key = "demo-key";

    /// <summary>The book whose file is missing on its server.</summary>
    private const string MissingAudio = "The Clockmaker's Apprentice";

    private readonly Lock _gate = new();
    private readonly HashSet<string> _issued = [];
    private readonly Dictionary<string, JsonObject> _progress = [];
    private readonly Dictionary<string, JsonObject> _states = [];
    private readonly DemoOptions _options;
    private int _made;

    public DemoAudiobookServers(DemoOptions options)
    {
        _options = options;
        Progress("li-09", 1_260, isFinished: false);
        _states["102"] = new JsonObject
        {
            ["assetId"] = "aud_1", ["positionMs"] = 5_400_000, ["revision"] = 4, ["completed"] = false,
            ["capturedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        };
    }

    internal sealed record Book(
        string Id, string Title, string Author, string Narrator, int[] FileMinutes, int Chapters = 0, string? Series = null,
        string? Sequence = null, string? Subtitle = null, bool HasCover = true, int AddedDaysAgo = 1, bool IsSecondLibrary = false,
        string? About = null)
    {
        public int Seconds => FileMinutes.Sum() * 60;
    }

    internal static IReadOnlyList<Book> ShelfBooks { get; } =
    [
        new("li-01", "The Lighthouse at Merrow Point", "Edith Varnham", "Thomas Ashgrove", [95], 9, "Merrow Point", "1", AddedDaysAgo: 2,
            About: "<p>When the lamp at Merrow Point goes dark for one night in forty years, the keeper's daughter rows out alone to find out why.</p><p>What she finds in the lamp room is a letter addressed to her, dated a week from now.</p><p>The first of the Merrow Point stories, read by Thomas Ashgrove, follows the Penhallow family through one winter of storms, smugglers and a debt that nobody in the village will speak of.</p>"),
        new("li-02", "The Drowned Orchard", "Edith Varnham", "Thomas Ashgrove", [60, 55, 48], 12, "Merrow Point", "2", AddedDaysAgo: 3,
            About: "<p>The tide leaves something in the orchard. By morning there are footprints leading <b>away</b> from it.</p>"),
        new("li-03", "A Winter Among the Glassblowers", "Oren Calloway", "Marguerite Hale", [180], 14, AddedDaysAgo: 30),
        new("li-04", "On the Extraordinary Habits of Provincial Clocks, and Other Essays Collected During a Long and Largely Uneventful Residence in the Country", "Augustin Pell-Harrington", "Jonas Whitlock", [70, 64], 0, AddedDaysAgo: 8,
            Subtitle: "With an afterword by the author's neighbour", IsSecondLibrary: true),
        new("li-05", "Saltwind", "Ines Aldarra", "Ines Aldarra", [42], 0, HasCover: false, AddedDaysAgo: 1, About: "<p>A novella of the southern crossing.</p>"),
        new("li-06", MissingAudio, "Rufus Thornbury", "Clara Winslow", [130], 10, AddedDaysAgo: 12,
            About: "<p>In this demo the server has lost this book's file, so it doesn't play.</p>"),
        new("li-07", "The Moth Collector", "Beatrix Lorne", "Samuel Greaves", [210], 21, "Lorne Mysteries", "4", AddedDaysAgo: 60),
        new("li-08", "Letters to an Absent Cartographer", "Henrik Dahlsgaard", "Marguerite Hale, Jonas Whitlock", [33, 28, 41, 37, 30, 25], 6, AddedDaysAgo: 90),
        new("li-09", "Small Hours", "Priya Venkataraman", "Leela Raman", [55], 5, AddedDaysAgo: 5),
        new("li-10", "A Field Guide to Quiet Places", "Wren Ashdown", "Wren Ashdown", [88], 8, AddedDaysAgo: 20, IsSecondLibrary: true),
        new("li-11", "The Bread Question", "Matteo Fiorini", "Clara Winslow", [150], 11, AddedDaysAgo: 45, IsSecondLibrary: true, Subtitle: "A history of ovens"),
        new("li-12", "Ægir's Daughters", "Sólveig Hrafnsdóttir", "Björn Eldon", [240], 24, AddedDaysAgo: 120),
    ];

    internal static IReadOnlyList<Book> OrbitBooks { get; } =
    [
        new("101", "The Cartographer of Night", "Lucian Fairweather", "Adaeze Bright", [75, 80, 66], 0, "Night Atlas", "1", AddedDaysAgo: 1,
            About: "A mapmaker is hired to chart a city that only exists between midnight and four."),
        new("102", "The Meridian Thief", "Lucian Fairweather", "Adaeze Bright", [190], 16, "Night Atlas", "2", AddedDaysAgo: 2),
        new("103", "Tea with the Machinist", "Oluwaseun Carter", "Oluwaseun Carter", [64], 6, AddedDaysAgo: 9),
        new("104", "Under the Copper Beech", "Harriet Quill", "Desmond Farrow", [120], 12, AddedDaysAgo: 14, HasCover: false),
        new("105", "What the Ferryman Carried", "Tomasz Wierzba", "Ilse Brandt", [45, 47], 0, AddedDaysAgo: 21),
        new("106", "Nine Rules for Winter Gardens", "Harriet Quill", "Desmond Farrow", [58], 9, AddedDaysAgo: 28),
        new("107", "The Paper Observatory", "Yuki Harrowgate", "Yuki Harrowgate", [170], 13, AddedDaysAgo: 33),
        new("108", "An Ordinary Expedition", "Percival Stroud", "Ilse Brandt", [200], 18, AddedDaysAgo: 41),
        new("109", "Hollow Hill", "Gwen Tamsin", "Rhys Morgan-Lee", [99], 7, AddedDaysAgo: 55),
        new("110", "The Second Harvest", "Tomasz Wierzba", "Ilse Brandt", [140], 10, AddedDaysAgo: 70),
        new("111", "Signal and Fog", "Naomi Castellane", "Adaeze Bright", [82], 8, AddedDaysAgo: 88),
        new("112", "The Last Inkmaker", "Yuki Harrowgate", "Desmond Farrow", [230], 22, AddedDaysAgo: 130),
    ];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var address = request.RequestUri!;
        AppLog.Write("demo", $"audiobooks {request.Method} {address.Host}{address.AbsolutePath}");
        await Task.Delay(_options.Latency, ct);
        if (_options.Fails(Area))
            throw new HttpRequestException($"Demo: '{Area}' is set to fail (RAMBUTAN_DEMO_FAIL).");
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct)) as JsonObject;
        lock (_gate)
        {
            return (address.Host, address.Scheme) switch
            {
                ("shelf.demo", "https") when address.AbsolutePath.StartsWith("/audiobookshelf/", StringComparison.Ordinal) =>
                    Shelf(request, address.AbsolutePath["/audiobookshelf/".Length..], address, body ?? []),
                ("orbit.demo", "http") when address.AbsolutePath.StartsWith("/api/v1/", StringComparison.Ordinal) =>
                    Orbit(request, address.AbsolutePath["/api/v1/".Length..], body ?? []),
                ("old.demo", _) when address.AbsolutePath == "/status" =>
                    Json(new JsonObject { ["app"] = "audiobookshelf", ["serverVersion"] = "2.19.4", ["isInit"] = true, ["authMethods"] = new JsonArray("local") }),
                ("shelf.demo", "https") or ("orbit.demo", "http") or ("old.demo", _) or ("website.demo", _) =>
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<!doctype html><title>Hello</title>", Encoding.UTF8, "text/html") },
                _ => throw new HttpRequestException($"Demo: nothing answers at {address.Host}."),
            };
        }
    }

    private HttpResponseMessage Shelf(HttpRequestMessage request, string path, Uri address, JsonObject body)
    {
        var parts = path.Split('/');
        switch (path)
        {
            case "status":
                return Json(new JsonObject { ["app"] = "audiobookshelf", ["serverVersion"] = "2.30.0", ["isInit"] = true, ["authMethods"] = new JsonArray("local") });
            case "login":
                return IsRight(body) ? Json(ShelfUser()) : Status(HttpStatusCode.Unauthorized);
            case "auth/refresh":
                return request.Headers.TryGetValues("x-refresh-token", out var given) && Knows(given.FirstOrDefault())
                    ? Json(ShelfUser()) : Status(HttpStatusCode.Unauthorized);
            case "logout":
                return Json(new JsonObject());
        }
        if (parts is ["public", "session", var session, "track", _])
            return Status(session == "session-li-06" ? HttpStatusCode.NotFound : HttpStatusCode.PartialContent);
        if (parts is ["api", "items", var coverOf, "cover"])
            return Cover(ShelfBooks, coverOf);
        if (!Knows(request.Headers.Authorization?.Parameter))
            return Status(HttpStatusCode.Unauthorized);
        switch (parts)
        {
            case ["api", "me"]:
                return Json(new JsonObject
                {
                    ["username"] = "demo",
                    ["mediaProgress"] = new JsonArray([.. _progress.Values.Select(p => p.DeepClone())]),
                });
            case ["api", "me", "progress", var id] when request.Method == HttpMethod.Get:
                return _progress.TryGetValue(id, out var progress) ? Json((JsonObject)progress.DeepClone()) : Status(HttpStatusCode.NotFound);
            case ["api", "me", "progress", var id]:
                Progress(id, Number(body["currentTime"]), body["isFinished"]?.GetValue<bool>() ?? false);
                return Json(new JsonObject());
            case ["api", "libraries"]:
                return Json(new JsonObject
                {
                    ["libraries"] = new JsonArray(
                        new JsonObject { ["id"] = "fiction", ["name"] = "Fiction", ["mediaType"] = "book" },
                        new JsonObject { ["id"] = "essays", ["name"] = "Essays and history", ["mediaType"] = "book" }),
                });
            case ["api", "libraries", var library, "items"]:
                var found = ShelfBooks.Where(b => b.IsSecondLibrary == (library == "essays")).ToList();
                return Json(new JsonObject { ["results"] = new JsonArray([.. found.Select(b => ShelfItem(b, isWhole: false))]), ["total"] = found.Count });
            case ["api", "items", var id, "play"] when Find(ShelfBooks, id) is { } book:
                return Json(new JsonObject
                {
                    ["id"] = "session-" + id,
                    ["startTime"] = Number(_progress.GetValueOrDefault(id)?["currentTime"]),
                    ["duration"] = book.Seconds,
                    ["chapters"] = Chapters(book, inMilliseconds: false),
                    ["audioTracks"] = Tracks(book),
                });
            case ["api", "items", var id] when Find(ShelfBooks, id) is { } book:
                return Json(ShelfItem(book, isWhole: true));
            case ["api", "session", "local"]:
                Progress(body["libraryItemId"]!.GetValue<string>(), Number(body["currentTime"]), isFinished: false);
                return Json(new JsonObject());
            case ["api", "session", var open, "sync" or "close"]:
                Progress(open["session-".Length..], Number(body["currentTime"]), isFinished: false);
                return Json(new JsonObject());
        }
        return Status(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage Orbit(HttpRequestMessage request, string path, JsonObject body)
    {
        switch (path)
        {
            case "server-identity":
                return Json(new JsonObject { ["product"] = "bookorbit", ["protocolVersion"] = 1 });
            case "auth/login-options":
                return Json(new JsonObject { ["passwordLoginEnabled"] = true });
            case "auth/login":
                return IsRight(body) ? Json(OrbitUser()) : Status(HttpStatusCode.Unauthorized);
            case "auth/refresh":
                return Knows(body["refreshToken"]?.GetValue<string>()) ? Json(OrbitUser()) : Status(HttpStatusCode.Unauthorized);
        }
        if (!Knows(request.Headers.Authorization?.Parameter))
            return Status(HttpStatusCode.Unauthorized);
        switch (path.Split('/'))
        {
            case ["app-info"]:
                return Json(new JsonObject { ["version"] = "3.9.0" });
            case ["auth", "me"]:
                return Json(new JsonObject { ["id"] = 1, ["username"] = "demo" });
            case ["libraries"]:
                return Json(new JsonArray(new JsonObject { ["id"] = 1, ["name"] = "All books" }));
            case ["libraries", _, "books"]:
                return Json(new JsonObject { ["items"] = new JsonArray([.. OrbitBooks.Select(OrbitCard)]), ["total"] = OrbitBooks.Count });
            case ["dashboard", "scrollers", _]:
                return Json(new JsonObject { ["books"] = new JsonArray([.. OrbitBooks.Where(b => _states.ContainsKey(b.Id)).Select(OrbitCard)]) });
            case ["books", var id, "cover"]:
                return Cover(OrbitBooks, id);
            case ["books", var id] when Find(OrbitBooks, id) is { } book:
                var details = OrbitCard(book);
                details["description"] = book.About ?? "";
                return Json(details);
            case ["audiobooks", var id, "manifest"] when Find(OrbitBooks, id) is { } book:
                return Json(new JsonObject
                {
                    ["revision"] = "1",
                    ["assets"] = new JsonArray([.. book.FileMinutes.Select((m, i) => new JsonObject
                    {
                        ["assetId"] = $"aud_{i + 1}", ["fileId"] = int.Parse(id, CultureInfo.InvariantCulture) * 10 + i, ["sequence"] = i, ["durationMs"] = m * 60_000L,
                    })]),
                    ["chapters"] = Chapters(book, inMilliseconds: true),
                    ["totalDurationMs"] = book.Seconds * 1000L,
                });
            case ["audiobooks", _, "assets", _, "content"]:
                return Status(HttpStatusCode.PartialContent);
            case ["audiobooks", var id, "playback-state"] when request.Method == HttpMethod.Get:
                return Json(_states.TryGetValue(id, out var state) ? state.DeepClone() : null);
            case ["audiobooks", var id, "playback-state"]:
                var revision = (_states.GetValueOrDefault(id)?["revision"]?.GetValue<int>() ?? 0) + 1;
                _states[id] = new JsonObject
                {
                    ["assetId"] = body["assetId"]?.DeepClone(), ["positionMs"] = body["positionMs"]?.DeepClone(),
                    ["capturedAt"] = body["capturedAt"]?.DeepClone(), ["revision"] = revision, ["completed"] = false,
                };
                return Json(_states[id].DeepClone());
            case ["books", ..]:
                return Json(new JsonObject());
        }
        return Status(HttpStatusCode.NotFound);
    }

    private static bool IsRight(JsonObject body) =>
        body["username"]?.GetValue<string>() == "demo" && body["password"]?.GetValue<string>() == Password;

    private bool Knows(string? token) =>
        token is not null && (token == Key || _issued.Contains(token) ||
            (token.StartsWith("demo-token-", StringComparison.Ordinal) && !_options.FailingAreas.Contains(ExpiredArea)));

    private string Issue()
    {
        var token = $"demo-token-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{++_made}";
        _issued.Add(token);
        return token;
    }

    private JsonObject ShelfUser() => new()
    {
        ["user"] = new JsonObject { ["username"] = "demo", ["accessToken"] = Issue(), ["refreshToken"] = Issue() },
        ["serverSettings"] = new JsonObject { ["version"] = "2.30.0" },
    };

    private JsonObject OrbitUser() => new()
    {
        ["accessToken"] = Issue(), ["refreshToken"] = Issue(),
        ["user"] = new JsonObject { ["username"] = "demo", ["isDefaultPassword"] = false },
    };

    private void Progress(string id, double seconds, bool isFinished) => _progress[id] = new JsonObject
    {
        ["libraryItemId"] = id, ["currentTime"] = seconds, ["duration"] = Find(ShelfBooks, id)?.Seconds ?? 0,
        ["isFinished"] = isFinished, ["lastUpdate"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    };

    private static JsonObject ShelfItem(Book book, bool isWhole)
    {
        var metadata = new JsonObject { ["title"] = book.Title, ["subtitle"] = book.Subtitle };
        if (isWhole)
        {
            metadata["description"] = book.About;
            metadata["authors"] = new JsonArray(new JsonObject { ["name"] = book.Author });
            metadata["narrators"] = new JsonArray([.. book.Narrator.Split(", ").Select(n => JsonValue.Create(n))]);
            if (book.Series is not null)
                metadata["series"] = new JsonArray(new JsonObject { ["name"] = book.Series, ["sequence"] = book.Sequence });
        }
        else
        {
            metadata["authorName"] = book.Author;
            metadata["narratorName"] = book.Narrator;
            metadata["seriesName"] = book.Series is null ? "" : $"{book.Series} #{book.Sequence}";
        }
        var media = new JsonObject
        {
            ["duration"] = book.Seconds, ["numTracks"] = book.FileMinutes.Length, ["metadata"] = metadata,
            ["coverPath"] = book.HasCover ? "/cover.jpg" : null,
        };
        if (isWhole)
        {
            media["chapters"] = Chapters(book, inMilliseconds: false);
            media["tracks"] = Tracks(book);
        }
        return new JsonObject
        {
            ["id"] = book.Id, ["libraryId"] = book.IsSecondLibrary ? "essays" : "fiction", ["mediaType"] = "book", ["updatedAt"] = 1,
            ["addedAt"] = DateTimeOffset.UtcNow.AddDays(-book.AddedDaysAgo).ToUnixTimeMilliseconds(), ["media"] = media,
        };
    }

    private static JsonObject OrbitCard(Book book) => new()
    {
        ["id"] = int.Parse(book.Id, CultureInfo.InvariantCulture), ["libraryId"] = 1, ["title"] = book.Title,
        ["authors"] = new JsonArray(JsonValue.Create(book.Author)), ["narrators"] = new JsonArray(JsonValue.Create(book.Narrator)),
        ["seriesName"] = book.Series, ["seriesIndex"] = book.Sequence, ["hasCover"] = book.HasCover, ["coverVersion"] = "1",
        ["files"] = new JsonArray(new JsonObject { ["id"] = 1, ["format"] = "m4b" }),
        ["addedAt"] = DateTimeOffset.UtcNow.AddDays(-book.AddedDaysAgo).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
    };

    private static JsonArray Tracks(Book book)
    {
        var tracks = new JsonArray();
        var start = 0;
        foreach (var minutes in book.FileMinutes)
        {
            tracks.Add((JsonNode)new JsonObject
            {
                ["index"] = tracks.Count + 1, ["title"] = $"{book.Title} - {tracks.Count + 1:00}.mp3", ["startOffset"] = start, ["duration"] = minutes * 60,
            });
            start += minutes * 60;
        }
        return tracks;
    }

    private static JsonArray Chapters(Book book, bool inMilliseconds)
    {
        string[] names = ["The Long Shore", "What Was Left Behind", "A Knock at the Door", "The Second Letter", "Low Water", "Nobody's Garden", "By Lamplight"];
        var chapters = new JsonArray();
        for (var i = 0; i < book.Chapters; i++)
        {
            var start = (long)book.Seconds * i / book.Chapters;
            chapters.Add((JsonNode)new JsonObject
            {
                [inMilliseconds ? "startMs" : "start"] = inMilliseconds ? start * 1000 : start,
                ["title"] = i == 0 ? "Prologue" : $"Chapter {i}: {names[i % names.Length]}",
            });
        }
        return chapters;
    }

    private static Book? Find(IReadOnlyList<Book> books, string id) => books.FirstOrDefault(b => b.Id == id);

    private static double Number(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<double>(out var number) ? number : value.TryGetValue<int>(out var whole) ? whole : 0
        : 0;

    private static HttpResponseMessage Cover(IReadOnlyList<Book> books, string id) =>
        Find(books, id) is { HasCover: true } book
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(DemoArtworkHandler.Cover(book.Title)) }
            : Status(HttpStatusCode.NotFound);

    private static HttpResponseMessage Json(JsonNode? json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json?.ToJsonString() ?? "null", Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Status(HttpStatusCode status) => new(status) { Content = new StringContent("") };
}

/// <summary>The books' audio in demo mode: a quiet hum, as long as each file claims,
/// whose pitch changes every minute so that a seek can be heard.</summary>
public sealed class DemoAudiobookSource(ISpokenSource inner, string directory) : ISpokenSource
{
    /// <summary>Enough for a hum: an hour is 14 MB.</summary>
    private const int SampleRate = 4000;

    public bool Owns(string id) => inner.Owns(id);
    public IReadOnlyList<Chapter> ChaptersOf(string id) => inner.ChaptersOf(id);
    public bool IsAvailableOffline(string id) => inner.IsAvailableOffline(id);

    public async Task<ResolvedMedia> ResolveAsync(string id, bool fresh, CancellationToken ct)
    {
        var media = await inner.ResolveAsync(id, fresh, ct).ConfigureAwait(false);
        var segments = await Task.Run(() => media.Segments!.Select(s => s with { Url = FileOf(s.Duration, ct) }).ToList(), ct).ConfigureAwait(false);
        return new ResolvedMedia(segments[0].Url, "pcm_u8", null, segments);
    }

    private string FileOf(TimeSpan duration, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{(int)duration.TotalSeconds}.wav");
        if (File.Exists(path))
            return path;
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        var samples = (int)(duration.TotalSeconds * SampleRate);
        using (var file = new BinaryWriter(File.Create(temp)))
        {
            file.Write("RIFF"u8);
            file.Write(36 + samples);
            file.Write("WAVEfmt "u8);
            file.Write(16);
            file.Write((short)1);
            file.Write((short)1);
            file.Write(SampleRate);
            file.Write(SampleRate);
            file.Write((short)1);
            file.Write((short)8);
            file.Write("data"u8);
            file.Write(samples);
            var minute = new byte[60 * SampleRate];
            for (var start = 0; start < samples; start += minute.Length)
            {
                ct.ThrowIfCancellationRequested();
                var pitch = 110 * Math.Pow(2, start / minute.Length * 5 % 12 / 12.0);
                for (var i = 0; i < minute.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    // Swells every two seconds, as a voice pauses for breath.
                    minute[i] = (byte)(128 + 28 * Math.Sin(2 * Math.PI * pitch * t) * Math.Pow(Math.Sin(Math.PI * t / 2), 2));
                }
                file.Write(minute, 0, Math.Min(minute.Length, samples - start));
            }
        }
        File.Move(temp, path, overwrite: true);
        return path;
    }
}
