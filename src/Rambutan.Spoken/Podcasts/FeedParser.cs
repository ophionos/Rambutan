using System.Globalization;
using System.Xml;
using Rambutan.Core.IO;
using Rambutan.Core.Podcasts;

namespace Rambutan.Spoken.Podcasts;

/// <param name="Episodes">In the feed's order.</param>
/// <param name="IsWhole">False when the feed broke off partway: more may be missing.</param>
public sealed record ParsedFeed(Podcast Show, IReadOnlyList<Episode> Episodes, bool IsWhole);

/// <summary>
/// A podcast's feed: RSS 2.0 with Apple's and the Podcasting 2.0 tags, or Atom with
/// audio enclosures. A feed is anyone's text: whatever it gets wrong is left out, and
/// only http and https addresses are taken.
/// </summary>
public static class FeedParser
{
    public const int MaxEpisodes = 5000;

    // Chapters of a book in one feed aside, no title is longer.
    private const int MaxTitle = 500;

    private static readonly string[] AudioExtensions =
        [".mp3", ".m4a", ".m4b", ".aac", ".ogg", ".oga", ".opus", ".flac", ".wav", ".mp4", ".wma"];

    /// <param name="feedUrl">Where it was read from: relative addresses start there, and the show's key is made from it.</param>
    /// <param name="charset">What the server said its text is in.</param>
    /// <exception cref="PodcastException"><see cref="PodcastFailure.NotAFeed"/>.</exception>
    public static ParsedFeed Parse(byte[] bytes, Uri feedUrl, string? charset = null)
    {
        var show = new RawShow();
        var items = new List<RawItem>();
        var isFeed = false;
        var whole = true;
        try
        {
            using var reader = LenientXml.Open(bytes, charset);
            reader.MoveToContent();
            isFeed = reader.Name.ToLowerInvariant() is "rss" or "feed" or "rdf:rdf";
            if (isFeed)
                ReadChannel(reader, show, items);
        }
        catch (XmlException) when (isFeed && items.Count > 0)
        {
            whole = false;
        }
        catch (XmlException ex)
        {
            throw NotAFeed(ex);
        }
        var title = NotesText.OneLine(show.Title, MaxTitle);
        if (!isFeed || (title is null && items.Count == 0))
            throw NotAFeed(null);

        var podcast = new Podcast(
            PodcastKeys.ForFeed(feedUrl), feedUrl.AbsoluteUri, title ?? feedUrl.Host,
            NotesText.OneLine(show.Author ?? show.Owner, MaxTitle),
            WebAddress.Clean(show.ItunesImage, feedUrl) ?? WebAddress.Clean(show.Image, feedUrl),
            WebAddress.Clean(show.Link, feedUrl),
            NotesText.FromHtml(show.Description ?? show.Summary));
        return new(podcast, Episodes(items, feedUrl), whole);
    }

    private static PodcastException NotAFeed(Exception? inner) => new(PodcastFailure.NotAFeed, "not a podcast's feed", inner);

    private static void ReadChannel(XmlReader reader, RawShow show, List<RawItem> items)
    {
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }
            switch (reader.Name.ToLowerInvariant())
            {
                case "channel":
                    // Its children are read as the feed's own, so items outside it (RSS 1.0) count too.
                    reader.Read();
                    break;
                case "item" or "entry":
                    items.Add(ReadItem(reader));
                    break;
                case "title":
                    Keep(ref show.Title, Text(reader));
                    break;
                case "itunes:author":
                    Keep(ref show.Author, Text(reader));
                    break;
                case "author" or "itunes:owner":
                    Keep(ref show.Owner, OwnerName(reader));
                    break;
                case "description" or "subtitle":
                    Keep(ref show.Description, Text(reader));
                    break;
                case "itunes:summary":
                    Keep(ref show.Summary, Text(reader));
                    break;
                case "link":
                    // Atom's is an attribute; the first without another role is the page.
                    var rel = reader.GetAttribute("rel");
                    var href = reader.GetAttribute("href");
                    var text = Text(reader);
                    if (rel is null or "alternate")
                        show.Link ??= href ?? text;
                    break;
                case "itunes:image":
                    show.ItunesImage ??= reader.GetAttribute("href") ?? reader.GetAttribute("url");
                    Skip(reader);
                    break;
                case "image":
                    Keep(ref show.Image, ImageUrl(reader));
                    break;
                case "logo" or "icon":
                    Keep(ref show.Image, Text(reader));
                    break;
                default:
                    Skip(reader);
                    break;
            }
        }
    }

    private static RawItem ReadItem(XmlReader reader)
    {
        var item = new RawItem();
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return item;
        }
        var depth = reader.Depth;
        reader.Read();
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }
            switch (reader.Name.ToLowerInvariant())
            {
                case "title":
                    Keep(ref item.Title, Text(reader));
                    break;
                case "itunes:title":
                    Keep(ref item.ItunesTitle, Text(reader));
                    break;
                case "guid" or "id":
                    Keep(ref item.Guid, Text(reader));
                    break;
                case "pubdate" or "published":
                    Keep(ref item.Date, Text(reader));
                    break;
                case "dc:date" or "updated":
                    Keep(ref item.OtherDate, Text(reader));
                    break;
                case "content:encoded" or "content":
                    Keep(ref item.Content, Text(reader));
                    break;
                case "description" or "summary":
                    Keep(ref item.Description, Text(reader));
                    break;
                case "itunes:summary":
                    Keep(ref item.Summary, Text(reader));
                    break;
                case "itunes:duration":
                    Keep(ref item.Duration, Text(reader));
                    break;
                case "itunes:season" or "podcast:season":
                    Keep(ref item.Season, Text(reader));
                    break;
                case "itunes:episode" or "podcast:episode":
                    Keep(ref item.Number, Text(reader));
                    break;
                case "itunes:image":
                    item.Image ??= reader.GetAttribute("href") ?? reader.GetAttribute("url");
                    Skip(reader);
                    break;
                case "podcast:chapters":
                    item.Chapters ??= reader.GetAttribute("url");
                    Skip(reader);
                    break;
                case "enclosure":
                    item.TakeAudio(reader.GetAttribute("url"), reader.GetAttribute("type"), reader.GetAttribute("length"));
                    Skip(reader);
                    break;
                case "media:content":
                    // Only where nothing else says it, so after an enclosure it changes nothing.
                    if (reader.GetAttribute("type") is { } media && media.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                        item.TakeAudio(reader.GetAttribute("url"), media, reader.GetAttribute("fileSize"));
                    Skip(reader);
                    break;
                case "link" when reader.GetAttribute("rel") is "enclosure":
                    item.TakeAudio(reader.GetAttribute("href"), reader.GetAttribute("type"), reader.GetAttribute("length"));
                    Skip(reader);
                    break;
                case "link" when reader.GetAttribute("rel") is null or "alternate":
                    var href = reader.GetAttribute("href");
                    var address = Text(reader);
                    item.Link ??= href ?? address;
                    break;
                default:
                    Skip(reader);
                    break;
            }
        }
        reader.Read();
        return item;
    }

    private static string? Text(XmlReader reader) =>
        LenientXml.ReadText(reader) is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    // Never "field ??= Text(reader)": with the field set, the reader wouldn't move on.
    private static void Keep(ref string? field, string? read) => field ??= read;

    private static void Skip(XmlReader reader) => reader.Skip();

    // <author>name</author>, or a <name> inside it; an e-mail address beside it is left out.
    private static string? OwnerName(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return null;
        }
        var depth = reader.Depth;
        string? name = null, own = null;
        reader.Read();
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.Name.ToLowerInvariant() is "name" or "itunes:name")
                    Keep(ref name, Text(reader));
                else
                    Skip(reader);
                continue;
            }
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                own ??= reader.Value;
            reader.Read();
        }
        reader.Read();
        return name ?? (own?.Contains('@') == true ? null : own);
    }

    private static string? ImageUrl(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return null;
        }
        var depth = reader.Depth;
        string? url = null;
        reader.Read();
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType != XmlNodeType.Element)
                reader.Read();
            else if (reader.Name.Equals("url", StringComparison.OrdinalIgnoreCase))
                Keep(ref url, Text(reader));
            else
                Skip(reader);
        }
        reader.Read();
        return url;
    }

    private static List<Episode> Episodes(List<RawItem> items, Uri feedUrl)
    {
        var found = new List<(RawItem Item, string Audio, DateTimeOffset? Date)>(items.Count);
        foreach (var item in items)
        {
            if (item.AudioUrl is not null && WebAddress.Clean(item.AudioUrl, feedUrl) is { } audio && IsAudio(item.AudioType, audio))
                found.Add((item, audio, PodcastText.Date(item.Date) ?? PodcastText.Date(item.OtherDate)));
        }

        if (found.Count > MaxEpisodes)
        {
            // Undated ones are as new as their place in the feed says.
            var kept = found.Select((f, i) => (f, i)).OrderByDescending(x => x.f.Date ?? DateTimeOffset.MaxValue).ThenBy(x => x.i)
                .Take(MaxEpisodes).Select(x => x.i).ToHashSet();
            found = [.. found.Where((_, i) => kept.Contains(i))];
        }

        // Of several episodes under one guid, the oldest had it first, and what is
        // kept under its key stays its own; the later ones go by their audio.
        var owners = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < found.Count; i++)
        {
            if (found[i].Item.Guid?.Trim() is not { } guid)
                continue;
            if (!owners.TryGetValue(guid, out var owner) || found[owner].Audio == found[i].Audio ||
                (found[i].Date ?? DateTimeOffset.MinValue) <= (found[owner].Date ?? DateTimeOffset.MinValue))
            {
                owners[guid] = i;
            }
        }

        var episodes = new List<Episode>(found.Count);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < found.Count; i++)
        {
            var (item, audio, date) = found[i];
            var guid = item.Guid?.Trim();
            var key = PodcastKeys.ForEpisode(
                guid is not null && (owners[guid] == i || found[owners[guid]].Audio == audio) ? guid : null, audio);
            if (!keys.Add(key))
                continue;
            episodes.Add(new Episode(
                key,
                NotesText.OneLine(item.Title ?? item.ItunesTitle, MaxTitle) ?? "",
                audio, date, PodcastText.Length(item.Duration),
                NotesText.FromHtml(item.Content ?? item.Description ?? item.Summary),
                WebAddress.Clean(item.Image, feedUrl),
                WebAddress.Clean(item.Chapters, feedUrl),
                Number(item.Season), Number(item.Number),
                long.TryParse(item.AudioLength, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null,
                item.AudioType?.Split(';')[0].Trim().ToLowerInvariant() is { Length: > 0 and < 100 } type ? type : null,
                WebAddress.Clean(item.Link, feedUrl)));
        }
        return episodes;
    }

    private static int? Number(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

    // The type is often missing or wrong ("application/octet-stream"), so then the
    // address decides; with neither saying anything, an enclosure is audio.
    private static bool IsAudio(string? type, string url)
    {
        type = type?.Trim().ToLowerInvariant() ?? "";
        if (type.StartsWith("audio/", StringComparison.Ordinal) || type == "application/ogg")
            return true;
        if (type.StartsWith("video/", StringComparison.Ordinal) || type.StartsWith("image/", StringComparison.Ordinal))
            return false;
        var extension = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
        return AudioExtensions.Contains(extension) || (type.Length == 0 && extension.Length == 0);
    }

    private sealed class RawShow
    {
        public string? Title, Author, Owner, Description, Summary, Link, ItunesImage, Image;
    }

    private sealed class RawItem
    {
        public string? Title, ItunesTitle, Guid, Date, OtherDate, Content, Description, Summary, Duration;
        public string? Season, Number, Image, Chapters, Link, AudioUrl, AudioType, AudioLength;

        public void TakeAudio(string? url, string? type, string? length)
        {
            var isAudio = type?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true;
            // The first, unless a later one is plainly audio and the first isn't.
            if (string.IsNullOrWhiteSpace(url) ||
                (AudioUrl is not null && (!isAudio || AudioType?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true)))
                return;
            (AudioUrl, AudioType, AudioLength) = (url, type, length);
        }
    }
}
