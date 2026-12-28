using System.Text;
using System.Xml;
using Rambutan.Core.IO;

namespace Rambutan.Core.Podcasts;

/// <param name="Title">What the list calls it, or null.</param>
public sealed record OpmlFeed(string? Title, string Url);

/// <summary>OPML, the list of feeds that podcast apps exchange.</summary>
public static class Opml
{
    /// <summary>A longer file is no list of shows.</summary>
    public const long MaxBytes = 16L * 1024 * 1024;

    public const int MaxFeeds = 5000;

    /// <summary>Every feed in it, from any depth of folders, each once, in order.</summary>
    /// <exception cref="PodcastException"><see cref="PodcastFailure.NotAFeed"/>: it isn't OPML.</exception>
    public static IReadOnlyList<OpmlFeed> Read(byte[] bytes)
    {
        var feeds = new List<OpmlFeed>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var isOpml = false;
        try
        {
            using var reader = LenientXml.Open(bytes);
            while (feeds.Count < MaxFeeds && reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;
                if (reader.Name.Equals("opml", StringComparison.OrdinalIgnoreCase))
                    isOpml = true;
                if (!reader.Name.Equals("outline", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? url = null, title = null, text = null;
                while (reader.MoveToNextAttribute())
                {
                    switch (reader.Name.ToLowerInvariant())
                    {
                        case "xmlurl":
                            url = WebAddress.Clean(reader.Value);
                            break;
                        case "title":
                            title = NotesText.OneLine(reader.Value);
                            break;
                        case "text":
                            text = NotesText.OneLine(reader.Value);
                            break;
                    }
                }
                if (url is not null && seen.Add(WithoutScheme(url)))
                    feeds.Add(new(text ?? title, url));
            }
        }
        catch (XmlException ex)
        {
            // Cut off or damaged later on: what was read still counts.
            if (!isOpml || feeds.Count == 0)
                throw new PodcastException(PodcastFailure.NotAFeed, "not OPML", ex);
        }
        return isOpml ? feeds : throw new PodcastException(PodcastFailure.NotAFeed, "not OPML");
    }

    private static string WithoutScheme(string url) => url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..].TrimEnd('/');

    public static byte[] Write(IEnumerable<Podcast> shows, string title, DateTimeOffset now)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            CheckCharacters = false,
        }))
        {
            writer.WriteStartElement("opml");
            writer.WriteAttributeString("version", "2.0");
            writer.WriteStartElement("head");
            writer.WriteElementString("title", title);
            writer.WriteElementString("dateCreated", now.ToUniversalTime().ToString("r"));
            writer.WriteEndElement();
            writer.WriteStartElement("body");
            foreach (var show in shows)
            {
                writer.WriteStartElement("outline");
                writer.WriteAttributeString("type", "rss");
                writer.WriteAttributeString("text", show.Title);
                writer.WriteAttributeString("title", show.Title);
                writer.WriteAttributeString("xmlUrl", show.FeedUrl);
                if (show.Homepage is { } page)
                    writer.WriteAttributeString("htmlUrl", page);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        return stream.ToArray();
    }
}
