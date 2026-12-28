using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <param name="deviceId">This installation's, which stays: opening a book ends the
/// account's other sessions with the same one.</param>
internal sealed class AudiobookshelfClient(ServerSession session, string deviceId, string version, TimeProvider clock) : IAudiobookClient
{
    /// <summary>The first with refresh tokens and API keys.</summary>
    public static readonly Version MinVersion = new(2, 26, 0);

    private const int PageSize = 200;

    /// <summary>The session the server opened for the book that plays. Its places go there.</summary>
    private static readonly TimeSpan SessionPlaceAge = TimeSpan.FromSeconds(30);

    private volatile OpenSession? _open;

    private sealed record OpenSession(string Id, string BookId);

    public async Task<IReadOnlyList<BookLibrary>> LibrariesAsync(CancellationToken ct)
    {
        var json = await GetAsync("api/libraries", ct).ConfigureAwait(false);
        return
        [
            .. json.List("libraries")
                .Where(l => l.Text("mediaType") == "book" && l.Text("id") is not null)
                .Select(l => new BookLibrary(l.Text("id")!, l.Text("name") ?? "")),
        ];
    }

    public async Task<IReadOnlyList<BookSummary>> BooksAsync(BookLibrary library, CancellationToken ct)
    {
        var books = new Dictionary<string, BookSummary>();
        for (var page = 0; ; page++)
        {
            var json = await GetAsync(
                $"api/libraries/{Uri.EscapeDataString(library.Id)}/items?limit={PageSize}&page={page}&minified=1&sort=addedAt&desc=1", ct).ConfigureAwait(false);
            var count = 0;
            foreach (var item in json.List("results"))
            {
                count++;
                if (Summary(item, library.Id) is { } book && (item.Get("media")?.Number("numTracks") ?? 1) > 0)
                    books.TryAdd(book.Id, book);
            }
            // The total alone could be wrong, and would never end.
            if (count == 0 || (page + 1) * (double)PageSize >= (json.Number("total") ?? 0))
                return [.. books.Values];
        }
    }

    public async Task<IReadOnlyDictionary<string, ServerPlace>> PlacesAsync(CancellationToken ct)
    {
        var json = await GetAsync("api/me", ct).ConfigureAwait(false);
        var places = new Dictionary<string, ServerPlace>();
        foreach (var progress in json.List("mediaProgress"))
        {
            if (progress.Text("episodeId") is null && progress.Text("libraryItemId") is { } id && Place(progress) is { } place)
                places[id] = place;
        }
        return places;
    }

    public async Task<ServerPlace?> PlaceAsync(string bookId, CancellationToken ct)
    {
        var answer = await session.SendAsync(HttpMethod.Get, $"api/me/progress/{Uri.EscapeDataString(bookId)}", ct: ct).ConfigureAwait(false);
        if (answer.Status is HttpStatusCode.NotFound)
            return null;
        AudiobookSignIn.ThrowUnlessSuccess(answer);
        return Place(answer.Json());
    }

    public async Task<BookDetails> DetailsAsync(string bookId, CancellationToken ct)
    {
        // Without "expanded" it lists no files.
        var json = await GetAsync($"api/items/{Uri.EscapeDataString(bookId)}?expanded=1", ct).ConfigureAwait(false);
        var media = json.Get("media") ?? default;
        var metadata = media.Get("metadata") ?? default;
        return new BookDetails(
            Summary(json, "") ?? throw new AudiobookException(AudiobookProblem.BadAnswer),
            BookText.Plain(metadata.Text("description") ?? metadata.Text("descriptionPlain")),
            Chapters(media), Files(media.List("tracks")));
    }

    public async Task<OpenedBook> OpenAsync(string bookId, string? refused, CancellationToken ct)
    {
        var answer = await session.SendAsync(HttpMethod.Post, $"api/items/{Uri.EscapeDataString(bookId)}/play", new JsonObject
        {
            ["deviceInfo"] = Device(),
            ["mediaPlayer"] = "Rambutan",
            // Else the server converts the book while it plays, whatever its format.
            ["forceDirectPlay"] = true,
            ["supportedMimeTypes"] = new JsonArray("audio/mpeg", "audio/mp4", "audio/flac", "audio/ogg", "audio/aac", "audio/opus"),
        }, ct: ct).ConfigureAwait(false);
        AudiobookSignIn.ThrowUnlessSuccess(answer);
        var json = answer.Json();
        if (json.Text("id") is not { } id)
            throw new AudiobookException(AudiobookProblem.BadAnswer);
        _open = new OpenSession(id, bookId);

        var files = Files(json.List("audioTracks"));
        if (files.Count == 0)
            throw new AudiobookException(AudiobookProblem.NoAudio);
        await session.CheckFileAsync($"public/session/{id}/track/{files[0].Id}", isPublic: true, ct).ConfigureAwait(false);
        // The session's own addresses need no token, so none can run out during a long book.
        var segments = files.Select(f => new MediaSegment(
            ServerAddress.Append(session.Server.Address, $"public/session/{id}/track/{f.Id}").AbsoluteUri, f.Start, f.Duration)).ToList();
        return new OpenedBook(files, segments, null, Chapters(json), json.Seconds("duration"), json.Seconds("startTime"));
    }

    public async Task<ServerPlace?> SendAsync(PlaceReport report, CancellationToken ct)
    {
        var isOpen = _open is { } o && o.BookId == report.BookId;
        // The server takes what a session says as heard now, over a later place too. So a
        // place from a while ago, as after a long pause, goes with its own time.
        if (!report.IsLive || clock.GetUtcNow() - report.Place.ChangedAt > SessionPlaceAge)
        {
            var later = report.Place.NeedsSync || report.Listened > TimeSpan.Zero
                ? await SendLateAsync(report, ct).ConfigureAwait(false)
                : null;
            if (isOpen && report.Closes)
            {
                await session.SendAsync(HttpMethod.Post, $"api/session/{_open!.Id}/close", ct: ct).ConfigureAwait(false);
                _open = null;
            }
            return later;
        }
        if (_open is { } open && isOpen)
        {
            var body = new JsonObject
            {
                ["currentTime"] = PositionOf(report.Place),
                ["timeListened"] = Math.Round(report.Listened.TotalSeconds, 3),
            };
            if (report.Place.Duration is { } length)
                body["duration"] = length.TotalSeconds;
            var answer = await session.SendAsync(
                HttpMethod.Post, $"api/session/{open.Id}/{(report.Closes ? "close" : "sync")}", body, ct: ct).ConfigureAwait(false);
            if (report.Closes || answer.Status is HttpStatusCode.NotFound)
                _open = null;
            // Gone after a restart of the server; the place still goes, below.
            if (answer.Status is not HttpStatusCode.NotFound)
            {
                AudiobookSignIn.ThrowUnlessSuccess(answer);
                if (report.Place is { IsFinished: true, Duration: null })
                    await PatchAsync(report, Finished(report.Place), ct).ConfigureAwait(false);
                return null;
            }
        }
        return await SendLateAsync(report, ct).ConfigureAwait(false);
    }

    /// <summary>A place without an open session: it says when it was, and the server
    /// keeps its own when that is later.</summary>
    private async Task<ServerPlace?> SendLateAsync(PlaceReport report, CancellationToken ct)
    {
        var place = report.Place;
        var has = await PlaceAsync(report.BookId, ct).ConfigureAwait(false);
        if (has is not null && has.ChangedAt > place.ChangedAt)
            return has;
        var isReset = !place.IsFinished && place.Position == TimeSpan.Zero;
        if (isReset && has is null)
            return null;

        if ((!place.IsFinished && !isReset) || report.Listened > TimeSpan.Zero)
            await SendLocalSessionAsync(report, ct).ConfigureAwait(false);
        if (place.IsFinished)
        {
            await PatchAsync(report, Finished(place), ct).ConfigureAwait(false);
        }
        else if (isReset)
        {
            var body = new JsonObject { ["currentTime"] = 0, ["progress"] = 0 };
            if (has!.IsFinished)
                body["isFinished"] = false;
            await PatchAsync(report, body, ct).ConfigureAwait(false);
        }
        return null;
    }

    private async Task SendLocalSessionAsync(PlaceReport report, CancellationToken ct)
    {
        var at = ServerTime(report.Place.ChangedAt);
        var body = new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["libraryItemId"] = report.BookId,
            ["mediaType"] = "book",
            ["mediaPlayer"] = "Rambutan",
            ["deviceInfo"] = Device(),
            ["playMethod"] = 3,
            ["currentTime"] = PositionOf(report.Place),
            ["startTime"] = PositionOf(report.Place),
            ["timeListening"] = Math.Round(report.Listened.TotalSeconds, 3),
            ["startedAt"] = at - (long)report.Listened.TotalMilliseconds,
            ["updatedAt"] = at,
        };
        if (report.Place.Duration is { } length)
            body["duration"] = length.TotalSeconds;
        AudiobookSignIn.ThrowUnlessSuccess(
            await session.SendAsync(HttpMethod.Post, "api/session/local", body, ct: ct).ConfigureAwait(false));
    }

    /// <summary>A finished book is at its end: the server calls it unfinished again when
    /// its place moves to one with more left than its own rule allows.</summary>
    private static double PositionOf(SpokenPlace place) =>
        (place is { IsFinished: true, Duration: { } length } ? length : place.Position).TotalSeconds;

    private static JsonObject Finished(SpokenPlace place)
    {
        var body = new JsonObject { ["isFinished"] = true, ["progress"] = 1 };
        if (place.Duration is { } length)
        {
            body["duration"] = length.TotalSeconds;
            body["currentTime"] = PositionOf(place);
        }
        return body;
    }

    private async Task PatchAsync(PlaceReport report, JsonObject body, CancellationToken ct)
    {
        body["lastUpdate"] = ServerTime(report.Place.ChangedAt);
        AudiobookSignIn.ThrowUnlessSuccess(await session.SendAsync(
            HttpMethod.Patch, $"api/me/progress/{Uri.EscapeDataString(report.BookId)}", body, ct: ct).ConfigureAwait(false));
    }

    public async Task<byte[]?> CoverAsync(string bookId, string? tag, CancellationToken ct)
    {
        var answer = await session.SendPublicAsync(
            $"api/items/{Uri.EscapeDataString(bookId)}/cover?width=480&format=jpeg&ts={Uri.EscapeDataString(tag ?? "")}",
            AudiobookHttp.MaxCover, null, ct).ConfigureAwait(false);
        if (answer.Status is HttpStatusCode.NotFound)
            return null;
        AudiobookSignIn.ThrowUnlessSuccess(answer);
        return answer.Body;
    }

    public Uri PageOf(string bookId) => ServerAddress.Append(session.Server.Address, $"item/{Uri.EscapeDataString(bookId)}");

    public async Task SignOutAsync(CancellationToken ct)
    {
        if (session.Server.RefreshToken is { } refresh)
            await session.SignOutAsync("logout", ("x-refresh-token", refresh), null, ct).ConfigureAwait(false);
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        var answer = await session.SendAsync(HttpMethod.Get, path, ct: ct).ConfigureAwait(false);
        AudiobookSignIn.ThrowUnlessSuccess(answer);
        return answer.Json() is { ValueKind: JsonValueKind.Object } json ? json : throw new AudiobookException(AudiobookProblem.BadAnswer);
    }

    private JsonObject Device() => new()
    {
        ["deviceId"] = deviceId,
        ["clientName"] = "Rambutan",
        ["clientVersion"] = version,
    };

    private long ServerTime(DateTimeOffset at)
    {
        // Never later than now, or the server's next own change would lose to it.
        var now = clock.GetUtcNow();
        return ((at > now ? now : at) + session.ClockOffset).ToUnixTimeMilliseconds();
    }

    private ServerPlace? Place(JsonElement progress) =>
        progress.Date("lastUpdate") is not { } at
            ? null
            : new ServerPlace(
                progress.Seconds("currentTime") ?? TimeSpan.Zero, progress.Seconds("duration") is { Ticks: > 0 } length ? length : null,
                progress.Is("isFinished"), at - session.ClockOffset)
            {
                IsHidden = progress.Is("hideFromContinueListening"),
            };

    private static BookSummary? Summary(JsonElement item, string libraryId)
    {
        if (item.Text("id") is not { } id || item.Text("mediaType") is "podcast" || item.Get("media") is not { } media ||
            media.Get("metadata") is not { } metadata)
        {
            return null;
        }
        // The expanded item has lists, the one in a page of items only their names joined.
        var authors = metadata.List("authors").Select(a => a.Text("name")).OfType<string>().ToList();
        var narrators = metadata.Texts("narrators");
        string? series = null, sequence = null;
        if (metadata.List("series").FirstOrDefault() is { ValueKind: JsonValueKind.Object } first)
            (series, sequence) = (first.Text("name"), first.Text("sequence"));
        else if (metadata.Text("seriesName") is { } joined)
            (series, sequence) = SplitSeries(joined);
        return new BookSummary(id, item.Text("libraryId") ?? libraryId, metadata.Text("title") ?? "")
        {
            Subtitle = metadata.Text("subtitle"),
            Authors = authors.Count > 0 ? authors : SplitNames(metadata.Text("authorName")),
            Narrators = narrators.Count > 0 ? narrators : SplitNames(metadata.Text("narratorName")),
            Series = series,
            Sequence = sequence,
            Duration = media.Seconds("duration") is { Ticks: > 0 } length ? length : null,
            CoverTag = media.Text("coverPath") is null ? null : item.Text("updatedAt") ?? "0",
            AddedAt = item.Date("addedAt"),
        };
    }

    private static IReadOnlyList<string> SplitNames(string? names) =>
        names?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>"Wayfinders #1, Other #3": the first.</summary>
    private static (string Name, string? Sequence) SplitSeries(string joined)
    {
        var hash = joined.IndexOf(" #", StringComparison.Ordinal);
        if (hash < 0)
            return (joined, null);
        var end = joined.IndexOf(", ", hash, StringComparison.Ordinal);
        return (joined[..hash], (end < 0 ? joined[(hash + 2)..] : joined[(hash + 2)..end]).Trim());
    }

    private static List<Chapter> Chapters(JsonElement from) =>
        [.. from.List("chapters").Where(c => c.Seconds("start") is not null).Select(c => new Chapter(c.Seconds("start")!.Value, c.Text("title") ?? ""))];

    private static List<BookFile> Files(IEnumerable<JsonElement> tracks)
    {
        var files = new List<BookFile>();
        var start = TimeSpan.Zero;
        foreach (var track in tracks)
        {
            var at = track.Seconds("startOffset") ?? start;
            var length = track.Seconds("duration") ?? TimeSpan.Zero;
            files.Add(new BookFile(
                track.Text("index") ?? (files.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), track.Text("title") ?? "", at, length));
            start = at + length;
        }
        return files;
    }
}
