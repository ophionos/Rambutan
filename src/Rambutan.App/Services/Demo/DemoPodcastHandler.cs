using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Playback;
using Rambutan.Core.Podcasts;

namespace Rambutan.App.Services.Demo;

/// <summary>
/// The podcast directory and a dozen invented shows for demo mode: their feeds, chapters
/// and audio, answered as their servers would. A search finds every show, those with the
/// words first; one that starts with "nothing" finds none. Some shows misbehave on
/// purpose: a feed that is gone, one that wants a sign-in, one that moved, one that is a
/// web page, an episode whose audio is missing, one without a cover, one with a thousand
/// episodes, and one with a new episode every five minutes.
/// <c>RAMBUTAN_DEMO_FAIL=podcasts</c> (or <c>all</c>) fails everything as if offline,
/// <c>podcasts-search</c> only the directory, <c>podcasts-audio</c> only the audio.
/// </summary>
public sealed class DemoPodcastHandler : HttpMessageHandler
{
    public const string Area = "podcasts";
    public const string SearchArea = "podcasts-search";
    public const string AudioArea = "podcasts-audio";

    private const string FeedHost = "feeds.demo.example";
    private const string AudioHost = "audio.demo.example";

    // About 24 Mbit/s: a download takes long enough to be seen and canceled.
    private const int BytesPerTick = 150_000;
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(50);

    private sealed record Show(
        string Id, string Title, string? Author, string About, int Count, TimeSpan Every, int Minutes, string[] Titles)
    {
        public bool HasCover { get; init; } = true;
        public bool HasChapters { get; init; }
        public bool HasDates { get; init; } = true;
        public bool HasNotes { get; init; } = true;
        public int EpisodesInSeason { get; init; }
    }

    private static readonly Show[] Shows =
    [
        new("long-way", "The Long Way Round", "Iris Vantongeren & Theo Mbeki",
            "<p>Two friends cross a continent by the slowest route they can find, and talk to whoever they meet.</p><p>New episodes every Thursday. Write to us at <a href=\"https://longway.demo.example/letters\">our letters page</a>, or read the diary at https://longway.demo.example/diary.</p>",
            48, TimeSpan.FromDays(7), 52,
            ["The ferry that wasn't", "A bakery at the end of the line", "Counting bridges", "The night bus", "Letters from the last three villages, and one from home", "Fog", "Somebody else's bicycle", "What the lock-keeper said"])
        { HasChapters = true, EpisodesInSeason = 12 },
        new("kitchen", "Kitchen Table Science", "Dr. Oluwaseun Park",
            "Small experiments with things you already own.", 26, TimeSpan.FromDays(14), 23,
            ["Why bread goes stale", "The tallest foam", "Salt, slowly", "An onion in the dark", "Listening to a kettle"]),
        new("bulletin", "Harbour Bulletin", "Harbour Radio",
            "Wind, tide and what came in. A new one every five minutes.", 12, TimeSpan.FromMinutes(5), 2,
            ["Harbour bulletin"]),
        new("long-title", "An Unreasonably Thorough and Entirely Unabridged History of Municipal Water Towers, Their Builders and the People Who Look After Them",
            "The Society for the Appreciation of Elevated Tanks and Allied Structures", "Exactly what it says.", 9, TimeSpan.FromDays(30), 64,
            ["Part one, in which a tower is proposed, opposed, redesigned twice, and finally built in the wrong field", "Rivets"])
        { HasCover = false },
        new("nachtzug", "Nachtzug nach Überall", "Jördis Köhler",
            "Geschichten für alle, die unterwegs nicht schlafen können.", 31, TimeSpan.FromDays(10), 38,
            ["Der letzte Speisewagen", "Größenwahn auf Gleis 7", "Ein Schaffner erzählt", "Fünf Grenzen, eine Decke"]),
        new("dead-letter", "Dead Letter Office", "Marguerite Osei",
            "Mail that never arrived, opened decades later. The newest episode's audio is missing from its server.", 14, TimeSpan.FromDays(7), 31,
            ["To the occupant", "Postage due", "A key, no address", "Return to sender"]),
        new("archive", "Daily Word Archive", "Fennimore Press",
            "One word a day, for years.", 1200, TimeSpan.FromDays(1), 4,
            ["Petrichor", "Sonder", "Limn", "Quire", "Susurrus", "Halcyon", "Gloaming", "Apricity", "Tarn"])
        { HasNotes = false },
        new("machiaruki", "夜の街歩き", "三浦 和子", "静かな通りを歩く番組です。", 17, TimeSpan.FromDays(9), 27,
            ["雨の商店街", "橋の下", "終電のあと"]),
        new("undated", "Tapes From the Attic", null, "Found recordings, in the order they came out of the box.", 8, TimeSpan.Zero, 11,
            ["Tape 1", "Tape 2", "Tape 3"]) { HasDates = false },
        new("empty", "Coming Soon-ish", "Procrastination Audio", "The first episode is nearly done.", 0, TimeSpan.Zero, 0, []),
        new("moved", "Field Notes, Relocated", "Asel Nurlanova", "The feed moved; the show goes on.", 20, TimeSpan.FromDays(5), 18,
            ["Wet boots", "A map with no names", "Three herons", "The wrong hill"]),
        new("gone", "The Vanished Hour", "Unknown Signals", "", 0, TimeSpan.Zero, 0, []),
        new("private", "Members' Room", "Quiet Club", "", 0, TimeSpan.Zero, 0, []),
        new("page", "Just a Website", "Somebody", "", 0, TimeSpan.Zero, 0, []),
    ];

    private readonly DemoOptions _options;
    private readonly string _audio;
    private readonly DateTimeOffset _today = new(DateTime.UtcNow.Date.AddHours(5), TimeSpan.Zero);
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <param name="directory">Where the generated audio goes; emptied now.</param>
    public DemoPodcastHandler(DemoOptions options, string directory)
    {
        _options = options;
        _audio = directory;
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
        Directory.CreateDirectory(directory);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!;
        AppLog.Write("demo", $"podcasts {url.Host}{url.AbsolutePath}");
        await Task.Delay(_options.Latency, ct);
        var isSearch = url.Host == "itunes.apple.com";
        if (_options.Fails(isSearch ? SearchArea : url.Host == AudioHost ? AudioArea : Area))
            throw new HttpRequestException($"Demo: '{Area}' is set to fail (RAMBUTAN_DEMO_FAIL).");

        if (isSearch)
            return Text(Find(url), "text/javascript");
        if (url.Host == AudioHost)
            return await AudioAsync(request, ct);
        if (url.Host != FeedHost)
            throw new HttpRequestException("Demo: no such server.");
        var name = Path.GetFileNameWithoutExtension(url.AbsolutePath);
        if (url.AbsolutePath.StartsWith("/chapters/", StringComparison.Ordinal))
            return Text(Chapters(name), "application/json+chapters");
        return name switch
        {
            "gone" => new(HttpStatusCode.NotFound),
            "private" => new(HttpStatusCode.Unauthorized),
            "page" => Text("<!DOCTYPE html><html><body><p>Hello.</body></html>", "text/html"),
            "moved" => new(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri($"https://{FeedHost}/new/relocated.xml") } },
            "relocated" => Text(Feed(Shows.First(s => s.Id == "moved")), "application/rss+xml"),
            _ when Shows.FirstOrDefault(s => s.Id == name) is { } show => Text(Feed(show), "application/rss+xml"),
            _ => new(HttpStatusCode.NotFound),
        };
    }

    private static HttpResponseMessage Text(string text, string type) =>
        new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, type) };

    // ---- The directory ----

    private static string Find(Uri url)
    {
        var query = url.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        IEnumerable<Show> found = Shows;
        if (query.TryGetValue("id", out var id))
        {
            found = int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= Shows.Length ? [Shows[n - 1]] : [];
        }
        else if (query.TryGetValue("term", out var term))
        {
            var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            found = term.StartsWith("nothing", StringComparison.OrdinalIgnoreCase) ? []
                : Shows.OrderByDescending(s => words.Count(w => $"{s.Title} {s.Author}".Contains(w, StringComparison.CurrentCultureIgnoreCase)));
        }
        using var bytes = new MemoryStream();
        using (var json = new Utf8JsonWriter(bytes))
        {
            json.WriteStartObject();
            json.WriteStartArray("results");
            foreach (var show in found)
            {
                json.WriteStartObject();
                json.WriteString("collectionName", show.Title);
                json.WriteString("artistName", show.Author);
                json.WriteString("feedUrl", $"https://{FeedHost}/{show.Id}.xml");
                if (show.HasCover)
                    json.WriteString("artworkUrl600", Cover(show));
                json.WriteNumber("trackCount", show.Count);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string Cover(Show show) => $"https://{FeedHost}/covers/{show.Id}.jpg";

    // ---- Feeds ----

    // The bulletin counts up for ever, so its episodes are named by when they came.
    private (string Id, DateTimeOffset At, int Number) Episode(Show show, int index)
    {
        if (show.Every < TimeSpan.FromHours(1) && show.HasDates)
        {
            var slot = DateTimeOffset.UtcNow.Ticks / show.Every.Ticks - index;
            return ($"{show.Id}-{slot}", new DateTimeOffset(slot * show.Every.Ticks, TimeSpan.Zero), 0);
        }
        var number = show.Count - index;
        return ($"{show.Id}-{number}", _today - TimeSpan.FromDays(1) - show.Every * index, number);
    }

    private static TimeSpan LengthOf(Show show, string id)
    {
        var hash = (unchecked((uint)id.Aggregate(17, (h, c) => h * 31 + c) * 2654435761u) >> 16) & 0xFFFF;
        return TimeSpan.FromSeconds(show.Minutes * 60 * (0.75 + hash / 131072.0));
    }

    private string Feed(Show show)
    {
        var xml = new StringBuilder("""
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:podcast="https://podcastindex.org/namespace/1.0"><channel>
            """);
        xml.Append($"<title>{X(show.Title)}</title><link>https://{show.Id}.demo.example/</link><description>{X(show.About)}</description>");
        if (show.Author is { } author)
            xml.Append($"<itunes:author>{X(author)}</itunes:author>");
        if (show.HasCover)
            xml.Append($"<itunes:image href=\"{Cover(show)}\"/>");
        for (var i = 0; i < show.Count; i++)
        {
            var (id, at, number) = Episode(show, i);
            var length = LengthOf(show, id);
            var title = show.Titles[(show.Count - i - 1) % show.Titles.Length];
            if (number == 0)
                title = $"{title}, {at:HH:mm} UTC";
            else if (number > show.Titles.Length)
                title = $"{title} ({(number - 1) / show.Titles.Length + 1})";
            xml.Append($"<item><title>{X(title)}</title><guid isPermaLink=\"false\">{id}</guid>");
            if (show.HasDates)
                xml.Append($"<pubDate>{at.UtcDateTime:r}</pubDate>");
            xml.Append($"<itunes:duration>{(int)length.TotalSeconds}</itunes:duration>");
            xml.Append($"<enclosure url=\"https://{AudioHost}/{id}.wav\" length=\"{44 + (long)length.TotalSeconds * 16_000}\" type=\"audio/wav\"/>");
            if (show.EpisodesInSeason > 0)
                xml.Append($"<itunes:season>{(number - 1) / show.EpisodesInSeason + 1}</itunes:season><itunes:episode>{(number - 1) % show.EpisodesInSeason + 1}</itunes:episode>");
            if (show.HasChapters && number % 3 != 1)
                xml.Append($"<podcast:chapters url=\"https://{FeedHost}/chapters/{id}.json\" type=\"application/json+chapters\"/>");
            if (show.HasNotes)
                xml.Append($"<description>{X(Notes(show, title))}</description>");
            xml.Append("</item>");
        }
        return xml.Append("</channel></rss>").ToString();
    }

    private static string Notes(Show show, string title) =>
        $"<p>In this episode: <b>{X(title)}</b>, and what we made of it &amp; what we didn&rsquo;t.</p>" +
        $"<ul><li>Pictures: <a href=\"https://{show.Id}.demo.example/pictures\">the gallery</a></li><li>Further reading: https://library.demo.example/shelf?q={show.Id}</li></ul>" +
        "<p>Thanks to everyone who wrote in. The music is ours; the rain was real.<br/>See you next time.</p><script>track()</script>";

    private static string X(string text) => SecurityElement.Escape(text);

    private static string Chapters(string id)
    {
        string[] names = ["Hello again", "How we got here", "The conversation", "A short walk, with weather and a rather long title that has to end somewhere", "Letters", "Goodbye"];
        var show = Shows.FirstOrDefault(s => id.StartsWith(s.Id + "-", StringComparison.Ordinal)) ?? Shows[0];
        var length = LengthOf(show, id).TotalSeconds;
        double[] starts = [0, 45, length * 0.15, length * 0.5, length * 0.75, length - 60];
        return $$"""{"version":"1.2.0","chapters":[{{string.Join(',', names.Select((n, i) =>
            string.Create(CultureInfo.InvariantCulture, $"{{\"startTime\":{starts[i]:0.#},\"title\":\"{n}\"}}")))}}]}""";
    }

    // ---- Audio ----

    /// <summary>What a stream of an episode plays: its generated audio on disk.</summary>
    public async Task<ResolvedMedia> StreamAsync(string id, Episode episode, CancellationToken ct) =>
        new(await FileAsync(Path.GetFileNameWithoutExtension(new Uri(episode.AudioUrl).AbsolutePath), ct), "pcm_u8");

    private async Task<string> FileAsync(string name, CancellationToken ct)
    {
        var show = Shows.FirstOrDefault(s => name.StartsWith(s.Id + "-", StringComparison.Ordinal))
            ?? throw new HttpRequestException("Demo: no such audio.");
        var path = Path.Combine(_audio, string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')) + ".wav");
        await _writing.WaitAsync(ct);
        try
        {
            if (!File.Exists(path))
            {
                await Task.Run(() =>
                {
                    using (var file = File.Create(path + ".tmp"))
                        DemoStreamSource.WriteTrack(file, name, TimeSpan.FromSeconds((long)LengthOf(show, name).TotalSeconds));
                    File.Move(path + ".tmp", path, overwrite: true);
                }, ct);
            }
        }
        finally
        {
            _writing.Release();
        }
        return path;
    }

    private async Task<HttpResponseMessage> AudioAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var name = Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath);
        var deadLetter = Shows.First(s => s.Id == "dead-letter");
        if (name == $"dead-letter-{deadLetter.Count}" || !Shows.Any(s => name.StartsWith(s.Id + "-", StringComparison.Ordinal)))
            return new(HttpStatusCode.NotFound);
        var file = File.OpenRead(await FileAsync(name, ct));
        var total = file.Length;
        var from = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
        if (from >= total)
        {
            file.Dispose();
            return new(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new ByteArrayContent([]) { Headers = { ContentRange = new(total) } } };
        }
        file.Position = from;
        var content = new StreamContent(new PacedStream(file));
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Headers.ContentLength = total - from;
        if (request.Headers.Range is not null)
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, total - 1, total);
        return new(request.Headers.Range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
        {
            Content = content,
            Headers = { ETag = new EntityTagHeaderValue($"\"{name}\"") },
        };
    }

    /// <summary>A server's own pace, from a local file.</summary>
    private sealed class PacedStream(Stream file) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Tick, cancellationToken);
            return await file.ReadAsync(buffer[..Math.Min(buffer.Length, BytesPerTick)], cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => file.Read(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                file.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
