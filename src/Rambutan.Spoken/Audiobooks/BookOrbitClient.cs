using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>
/// Its places are within one file and carry a revision; here they are places in the
/// whole book, as everywhere in the app.
/// </summary>
internal sealed class BookOrbitClient(ServerSession session, TimeProvider clock) : IAudiobookClient
{
    /// <summary>The first that gives tokens to an app; API keys came with 3.8.0.</summary>
    public static readonly Version MinVersion = new(3, 0, 0);

    private const string Api = "api/v1/";
    private const int PageSize = 200;
    private const int InProgressAsked = 30;

    /// <summary>Its tokens last a quarter of an hour. One this fresh carries a file's
    /// opening and the seeks soon after it.</summary>
    private static readonly TimeSpan SpareToPlay = TimeSpan.FromMinutes(10);

    /// <summary>The server drops shorter ones.</summary>
    private static readonly TimeSpan ShortestListening = TimeSpan.FromSeconds(10);

    private static readonly string[] AudioFormats =
        ["m4b", "m4a", "mp3", "aac", "flac", "ogg", "oga", "opus", "wav", "wma", "mka"];

    private readonly ConcurrentDictionary<string, Manifest> _manifests = new();
    private readonly ConcurrentDictionary<string, int> _revisions = new();
    private Listening? _listening;

    /// <param name="FileIds">Each asset's file, which its listening counts for; null when the server didn't say.</param>
    /// <param name="IsMeasured">Whether every file's length is known.</param>
    private sealed record Manifest(
        string Revision, IReadOnlyList<BookFile> Files, IReadOnlyList<string?> FileIds, IReadOnlyList<Chapter> Chapters,
        TimeSpan? Duration, bool IsMeasured);

    /// <summary>One stretch of listening to one file; the server replaces it as it grows.</summary>
    private sealed record Listening(string Id, string BookId, string FileId, DateTimeOffset StartedAt, TimeSpan Heard);

    private sealed record State(ServerPlace Place, int Revision, bool IsCompleted);

    public async Task<IReadOnlyList<BookLibrary>> LibrariesAsync(CancellationToken ct)
    {
        var json = await GetAsync("libraries", ct).ConfigureAwait(false);
        if (json.ValueKind is not JsonValueKind.Array)
            throw new AudiobookException(AudiobookProblem.BadAnswer);
        return
        [
            .. json.EnumerateArray().Where(l => l.Text("id") is not null)
                .Select(l => new BookLibrary(l.Text("id")!, l.Text("name") ?? "")),
        ];
    }

    public async Task<IReadOnlyList<BookSummary>> BooksAsync(BookLibrary library, CancellationToken ct)
    {
        var books = new Dictionary<string, BookSummary>();
        for (var page = 0; ; page++)
        {
            // Libraries hold every kind of book; only the files' formats tell.
            var body = new JsonObject
            {
                ["filter"] = new JsonObject
                {
                    ["type"] = "group",
                    ["join"] = "AND",
                    ["rules"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "rule",
                        ["field"] = "format",
                        ["operator"] = "includesAny",
                        ["value"] = new JsonArray([.. AudioFormats.Select(f => JsonValue.Create(f))]),
                    }),
                },
                ["sort"] = new JsonArray(new JsonObject { ["field"] = "addedAt", ["dir"] = "desc" }),
                ["pagination"] = new JsonObject { ["page"] = page, ["size"] = PageSize },
            };
            var answer = await session.SendAsync(
                HttpMethod.Post, $"{Api}libraries/{Uri.EscapeDataString(library.Id)}/books", body, ct: ct).ConfigureAwait(false);
            AudiobookSignIn.ThrowUnlessSuccess(answer);
            var json = answer.Json();
            var count = 0;
            foreach (var card in json.List("items"))
            {
                count++;
                if (Summary(card, library.Id) is { } book && HasAudio(card))
                    books.TryAdd(book.Id, book);
            }
            if (count == 0 || (page + 1) * (double)PageSize >= (json.Number("total") ?? 0))
                return [.. books.Values];
        }
    }

    /// <summary>Those of the books in progress: its lists give a percentage, and no place.</summary>
    public async Task<IReadOnlyDictionary<string, ServerPlace>> PlacesAsync(CancellationToken ct)
    {
        var json = await GetAsync($"dashboard/scrollers/continue-listening?limit={InProgressAsked}", ct).ConfigureAwait(false);
        var ids = json.List("books").Where(HasAudio).Select(b => b.Text("id")).OfType<string>().ToList();
        var places = new ConcurrentDictionary<string, ServerPlace>();
        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (id, inner) =>
        {
            try
            {
                if (await PlaceAsync(id, inner).ConfigureAwait(false) is { } place)
                    places[id] = place;
            }
            catch (AudiobookException ex) when (ex.Problem is not (AudiobookProblem.SignInAgain or AudiobookProblem.Unreachable or AudiobookProblem.Off))
            {
                // One book it can't give the place of leaves the others.
            }
        }).ConfigureAwait(false);
        return places;
    }

    public async Task<ServerPlace?> PlaceAsync(string bookId, CancellationToken ct)
    {
        var state = GetAsync($"audiobooks/{Uri.EscapeDataString(bookId)}/playback-state", ct);
        var manifest = await ManifestAsync(bookId, again: false, ct).ConfigureAwait(false);
        return ToState(bookId, await state.ConfigureAwait(false), manifest)?.Place;
    }

    public async Task<BookDetails> DetailsAsync(string bookId, CancellationToken ct)
    {
        var details = GetAsync($"books/{Uri.EscapeDataString(bookId)}", ct);
        var manifest = await ManifestAsync(bookId, again: true, ct).ConfigureAwait(false);
        var json = await details.ConfigureAwait(false);
        var audio = json.Get("audioMetadata") ?? default;
        var summary = Summary(json, json.Text("libraryId") ?? "") ?? throw new AudiobookException(AudiobookProblem.BadAnswer);
        return new BookDetails(
            summary with
            {
                Narrators = summary.Narrators.Count > 0 ? summary.Narrators : Names(audio, "narrators"),
                Duration = manifest.Duration ?? audio.Seconds("durationSeconds"),
            },
            BookText.Plain(json.Text("description")), manifest.Chapters, manifest.Files);
    }

    public async Task<OpenedBook> OpenAsync(string bookId, string? refused, CancellationToken ct)
    {
        var manifest = await ManifestAsync(bookId, again: true, ct).ConfigureAwait(false);
        if (manifest.Files.Count == 0)
            throw new AudiobookException(AudiobookProblem.NoAudio);
        if (manifest.Files.Count > 1 && !manifest.IsMeasured)
            throw new AudiobookException(AudiobookProblem.UnknownLengths);
        if (refused is not null)
            await session.RefreshAsync(refused, ct).ConfigureAwait(false);
        await session.CheckFileAsync(AssetPath(bookId, manifest.Files[0]), isPublic: false, ct).ConfigureAwait(false);
        var token = await session.TokenAsync(SpareToPlay, ct).ConfigureAwait(false);
        var segments = manifest.Files.Select(f => new MediaSegment(
            ServerAddress.Append(session.Server.Address, AssetPath(bookId, f)).AbsoluteUri, f.Start, f.Duration)).ToList();
        return new OpenedBook(
            manifest.Files, segments, new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
            manifest.Chapters, manifest.Duration, null) { Token = token };
    }

    private static string AssetPath(string bookId, BookFile file) =>
        $"{Api}audiobooks/{Uri.EscapeDataString(bookId)}/assets/{Uri.EscapeDataString(file.Id)}/content";

    public async Task<ServerPlace?> SendAsync(PlaceReport report, CancellationToken ct)
    {
        var manifest = await ManifestAsync(report.BookId, again: false, ct).ConfigureAwait(false);
        var place = report.Place;
        var isReset = !place.IsFinished && place.Position == TimeSpan.Zero;
        var wasCompleted = false;
        if (!report.IsLive || !_revisions.ContainsKey(report.BookId))
        {
            var has = await StateAsync(report.BookId, manifest, ct).ConfigureAwait(false);
            if (has is not null && has.Place.ChangedAt > place.ChangedAt)
                return has.Place;
            wasCompleted = has?.IsCompleted == true;
            _revisions[report.BookId] = has?.Revision ?? 0;
            if (has is null && isReset)
                return null;
        }

        var operation = Guid.NewGuid().ToString();
        JsonElement saved = default;
        for (var attempt = 0; ; attempt++)
        {
            if (Locate(manifest, place) is not { } at)
                throw new AudiobookException(AudiobookProblem.NoAudio);
            var answer = await session.SendAsync(
                HttpMethod.Put, $"{Api}audiobooks/{Uri.EscapeDataString(report.BookId)}/playback-state", new JsonObject
                {
                    ["assetId"] = at.File.Id,
                    ["positionMs"] = (long)at.Offset.TotalMilliseconds,
                    ["capturedAt"] = ServerTime(place.ChangedAt),
                    ["operationId"] = operation,
                    ["baseRevision"] = _revisions.GetValueOrDefault(report.BookId),
                    ["manifestRevision"] = manifest.Revision,
                }, ct: ct).ConfigureAwait(false);
            if (answer.IsSuccess)
            {
                saved = answer.Json();
                break;
            }
            // Three devices writing at once is already unlikely.
            if (attempt == 3)
                AudiobookSignIn.ThrowUnlessSuccess(answer);
            if (answer.Status is HttpStatusCode.Conflict)
            {
                // Someone else wrote since: the later of the two places stays.
                var has = await StateAsync(report.BookId, manifest, ct).ConfigureAwait(false);
                if (has is not null && has.Place.ChangedAt > place.ChangedAt)
                    return has.Place;
                wasCompleted = has?.IsCompleted == true;
                _revisions[report.BookId] = has?.Revision ?? 0;
            }
            else if (answer.Status is HttpStatusCode.PreconditionFailed || (answer.Status is HttpStatusCode.BadRequest && attempt == 0))
            {
                // The book's files changed; the place is on the whole book's clock, so
                // it is only a matter of finding its file again.
                manifest = await ManifestAsync(report.BookId, again: true, ct).ConfigureAwait(false);
            }
            else
            {
                AudiobookSignIn.ThrowUnlessSuccess(answer);
            }
        }
        if (saved.Number("revision") is { } revision)
            _revisions[report.BookId] = (int)revision;

        // Its own rule finishes a book only when it knows every file's length.
        if (place.IsFinished && !saved.Is("completed"))
            await StatusAsync(report.BookId, "read", ct).ConfigureAwait(false);
        else if (isReset && wasCompleted && !report.IsLive)
            await StatusAsync(report.BookId, "unread", ct).ConfigureAwait(false);
        await SendListeningAsync(report, manifest, ct).ConfigureAwait(false);
        return null;
    }

    private async Task StatusAsync(string bookId, string status, CancellationToken ct) =>
        AudiobookSignIn.ThrowUnlessSuccess(await session.SendAsync(
            HttpMethod.Patch, $"{Api}books/{Uri.EscapeDataString(bookId)}/status", new JsonObject { ["status"] = status }, ct: ct).ConfigureAwait(false));

    /// <summary>The time listened, for the server's statistics. It is sent whole each
    /// time, so one that fails is made up by the next.</summary>
    private async Task SendListeningAsync(PlaceReport report, Manifest manifest, CancellationToken ct)
    {
        if (Locate(manifest, report.Place) is not { } at || manifest.FileIds[IndexOf(manifest, at.File)] is not { } fileId)
            return;
        var now = clock.GetUtcNow();
        if (_listening is not { } listening || listening.BookId != report.BookId || listening.FileId != fileId)
            listening = new Listening(Guid.NewGuid().ToString(), report.BookId, fileId, now - report.Listened, TimeSpan.Zero);
        listening = listening with { Heard = listening.Heard + report.Listened };
        _listening = report.Closes ? null : listening;
        if (listening.Heard < ShortestListening || report.Listened == TimeSpan.Zero)
            return;
        try
        {
            var body = new JsonObject
            {
                ["sessionId"] = listening.Id,
                ["startedAt"] = Iso(listening.StartedAt + session.ClockOffset),
                ["endedAt"] = Iso(now + session.ClockOffset),
                ["durationSeconds"] = (int)listening.Heard.TotalSeconds,
                ["sessionType"] = "listen",
            };
            if (report.Place.Duration is { Ticks: > 0 })
                body["endProgress"] = Math.Round(report.Place.Fraction * 100, 2);
            AudiobookSignIn.ThrowUnlessSuccess(await session.SendAsync(
                HttpMethod.Post, $"{Api}books/files/{Uri.EscapeDataString(fileId)}/sessions", body, ct: ct).ConfigureAwait(false));
        }
        catch (AudiobookException ex)
        {
            AppLog.Write("audiobooks", $"{session.Server} didn't take the time listened: {ex.Message}");
        }
    }

    public async Task<byte[]?> CoverAsync(string bookId, string? tag, CancellationToken ct)
    {
        var answer = await session.SendAsync(
            HttpMethod.Get, $"{Api}books/{Uri.EscapeDataString(bookId)}/cover?medium=audio&size=display&t={Uri.EscapeDataString(tag ?? "")}",
            maxBytes: AudiobookHttp.MaxCover, ct: ct).ConfigureAwait(false);
        if (answer.Status is HttpStatusCode.NotFound)
            return null;
        AudiobookSignIn.ThrowUnlessSuccess(answer);
        return answer.Body;
    }

    public Uri PageOf(string bookId) => ServerAddress.Append(session.Server.Address, $"book/{Uri.EscapeDataString(bookId)}");

    public async Task SignOutAsync(CancellationToken ct)
    {
        if (session.Server.RefreshToken is { } refresh)
            await session.SignOutAsync(Api + "auth/logout", null, new JsonObject { ["refreshToken"] = refresh }, ct).ConfigureAwait(false);
    }

    private async Task<State?> StateAsync(string bookId, Manifest manifest, CancellationToken ct) =>
        ToState(bookId, await GetAsync($"audiobooks/{Uri.EscapeDataString(bookId)}/playback-state", ct).ConfigureAwait(false), manifest);

    private State? ToState(string bookId, JsonElement json, Manifest manifest)
    {
        if (json.ValueKind is not JsonValueKind.Object || json.Date("capturedAt") is not { } at)
            return null;
        var isCompleted = json.Is("completed");
        // A file that is gone since: the percentage still says about where.
        var position = json.Text("assetId") is { } asset
            ? BookTimeline.PositionOf(manifest.Files, asset, json.Milliseconds("positionMs") ?? TimeSpan.Zero)
            : null;
        position ??= manifest.Duration * Math.Clamp((json.Number("percentage") ?? 0) / 100, 0, 1) ?? TimeSpan.Zero;
        var revision = (int)(json.Number("revision") ?? 0);
        _revisions[bookId] = revision;
        return new State(new ServerPlace(position.Value, manifest.Duration, isCompleted, at - session.ClockOffset), revision, isCompleted);
    }

    private static (BookFile File, TimeSpan Offset)? Locate(Manifest manifest, SpokenPlace place)
    {
        if (place.IsFinished && manifest.IsMeasured && manifest.Files.Count > 0)
            return (manifest.Files[^1], manifest.Files[^1].Duration);
        return BookTimeline.Locate(manifest.Files, place.Position);
    }

    private static int IndexOf(Manifest manifest, BookFile file)
    {
        for (var i = 0; i < manifest.Files.Count; i++)
        {
            if (manifest.Files[i].Id == file.Id)
                return i;
        }
        return 0;
    }

    private async Task<Manifest> ManifestAsync(string bookId, bool again, CancellationToken ct)
    {
        if (!again && _manifests.TryGetValue(bookId, out var known))
            return known;
        var json = await GetAsync($"audiobooks/{Uri.EscapeDataString(bookId)}/manifest", ct).ConfigureAwait(false);
        if (json.Text("revision") is not { } revision)
            throw new AudiobookException(AudiobookProblem.BadAnswer);
        var files = new List<BookFile>();
        var fileIds = new List<string?>();
        var start = TimeSpan.Zero;
        var isMeasured = true;
        foreach (var asset in json.List("assets").OrderBy(a => a.Number("sequence") ?? 0))
        {
            if (asset.Text("assetId") is not { } id)
                throw new AudiobookException(AudiobookProblem.BadAnswer);
            var length = asset.Milliseconds("durationMs") ?? TimeSpan.Zero;
            isMeasured &= length > TimeSpan.Zero;
            // The files have no names here; their numbers stand in.
            files.Add(new BookFile(id, "", start, length));
            fileIds.Add(asset.Text("fileId"));
            start += length;
        }
        var chapters = json.List("chapters").Where(c => c.Milliseconds("startMs") is not null)
            .Select(c => new Chapter(c.Milliseconds("startMs")!.Value, c.Text("title") ?? "")).ToList();
        var total = json.Milliseconds("totalDurationMs");
        var manifest = new Manifest(revision, files, fileIds, chapters, total is { Ticks: > 0 } ? total : null, isMeasured);
        _manifests[bookId] = manifest;
        return manifest;
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        var answer = await session.SendAsync(HttpMethod.Get, Api + path, ct: ct).ConfigureAwait(false);
        AudiobookSignIn.ThrowUnlessSuccess(answer);
        // "No place yet" may come as null or as nothing at all.
        return answer.Body.Length == 0 ? default : answer.Json();
    }

    private string ServerTime(DateTimeOffset at)
    {
        var now = clock.GetUtcNow();
        return Iso((at > now ? now : at) + session.ClockOffset);
    }

    private static string Iso(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static bool HasAudio(JsonElement card)
    {
        var files = card.List("files").ToList();
        return files.Count == 0 || files.Any(f => AudioFormats.Contains(f.Text("format")?.ToLowerInvariant()));
    }

    /// <summary>A card of a list, or the book's own page of facts: names are texts in one
    /// and objects in the other.</summary>
    private static BookSummary? Summary(JsonElement card, string libraryId)
    {
        if (card.Text("id") is not { } id)
            return null;
        var isRead = card.Get("readStatus")?.Text("status") is "read";
        return new BookSummary(id, card.Text("libraryId") ?? libraryId, card.Text("title") ?? "")
        {
            Subtitle = card.Text("subtitle"),
            Authors = Names(card, "authors"),
            Narrators = Names(card, "narrators"),
            Series = card.Text("seriesName"),
            Sequence = card.Text("seriesIndex"),
            CoverTag = card.Get("hasCover") is { ValueKind: JsonValueKind.False } ? null : card.Text("coverVersion") ?? "0",
            AddedAt = card.Date("addedAt"),
            HeardFraction = isRead ? 1 : card.Number("readingProgress") is { } percent ? Math.Clamp(percent / 100, 0, 1) : null,
        };
    }

    private static IReadOnlyList<string> Names(JsonElement from, string field) =>
        [.. from.List(field).Select(n => n.ValueKind is JsonValueKind.Object ? n.Text("name") : n.AsText()).OfType<string>()];
}
