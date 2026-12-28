using System.Text;
using Rambutan.Core.Podcasts;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.Spoken.Tests;

public class FeedParserTests
{
    private static readonly Uri Address = new("https://shows.example/feeds/one.xml");

    private static ParsedFeed Parse(string xml, string? charset = null) => FeedParser.Parse(Encoding.UTF8.GetBytes(xml), Address, charset);

    private static string Rss(string items, string channel = "<title>Show</title>") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd"><channel>{channel}{items}</channel></rss>
        """;

    private static string Item(string guid, string audio, string date = "", string extra = "") =>
        $"<item><title>T {guid}</title>{(guid.Length > 0 ? $"<guid>{guid}</guid>" : "")}<pubDate>{date}</pubDate><enclosure url=\"{audio}\" type=\"audio/mpeg\" length=\"12\"/>{extra}</item>";

    [Fact]
    public void ReadsAWholeFeed()
    {
        var feed = Parse("""
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:podcast="https://podcastindex.org/namespace/1.0"
              xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:atom="http://www.w3.org/2005/Atom">
            <channel>
              <atom:link href="https://shows.example/self" rel="self"/>
              <title>Night &amp; Trains</title>
              <link>https://trains.example/</link>
              <description><![CDATA[<p>Slow trains.</p><p>Every week.</p>]]></description>
              <itunes:author>Ada Moss</itunes:author>
              <itunes:owner><itunes:name>Owner</itunes:name><itunes:email>x@y.example</itunes:email></itunes:owner>
              <image><url>http://trains.example/small.png</url><title>Not the title</title><link>https://no.example</link></image>
              <itunes:image href="https://trains.example/big.jpg"/>
              <item>
                <title>The sleeper</title>
                <link>/episodes/1</link>
                <itunes:title>Sleeper</itunes:title>
                <guid isPermaLink="false">ep-1</guid>
                <pubDate>Tue, 03 Nov 2026 06:00:00 GMT</pubDate>
                <description>Short.</description>
                <content:encoded><![CDATA[<p>Long &amp; full.</p>]]></content:encoded>
                <enclosure url="https://cdn.example/1.mp3?x=1&amp;y=2" length="1234" type="audio/mpeg"/>
                <itunes:duration>01:02:03</itunes:duration>
                <itunes:season>2</itunes:season><itunes:episode>7</itunes:episode>
                <itunes:image href="/ep1.jpg"/>
                <podcast:chapters url="https://cdn.example/1.json" type="application/json+chapters"/>
              </item>
            </channel></rss>
            """);

        Assert.True(feed.IsWhole);
        Assert.Equal(new Podcast(PodcastKeys.ForFeed(Address), Address.AbsoluteUri, "Night & Trains", "Ada Moss",
            "https://trains.example/big.jpg", "https://trains.example/", "Slow trains.\n\nEvery week."), feed.Show);
        Assert.Equal(new Episode(PodcastKeys.ForEpisode("ep-1", ""), "The sleeper", "https://cdn.example/1.mp3?x=1&y=2",
            new DateTimeOffset(2026, 11, 3, 6, 0, 0, TimeSpan.Zero), new TimeSpan(1, 2, 3), "Long & full.",
            "https://shows.example/ep1.jpg", "https://cdn.example/1.json", 2, 7, 1234, "audio/mpeg", "https://shows.example/episodes/1"), Assert.Single(feed.Episodes));
    }

    /// <summary>Feeds repeat tags and use two names for one thing; each is read past once.</summary>
    [Fact]
    public async Task TagsSaidTwiceAreReadOnce()
    {
        string[] channel = ["title", "itunes:author", "author", "itunes:owner", "description", "subtitle", "itunes:summary", "link", "itunes:image", "logo", "icon"];
        string[] item =
        [
            "title", "itunes:title", "guid", "id", "pubDate", "published", "dc:date", "updated", "content:encoded", "content", "description", "summary",
            "itunes:summary", "itunes:duration", "itunes:season", "podcast:season", "itunes:episode", "podcast:episode", "itunes:image", "podcast:chapters",
        ];
        static string Twice(IEnumerable<string> names) => string.Concat(names.Select(n => $"<{n}>1</{n}><{n}>2</{n}>"));
        var xml = "<rss><channel>" + Twice(channel) +
            "<image><url>https://a.example/1.png</url><url>https://a.example/2.png</url></image><image><url>https://a.example/3.png</url></image>" +
            "<itunes:owner><itunes:name>a</itunes:name><itunes:name>b</itunes:name></itunes:owner>" +
            "<item>" + Twice(item) + "<enclosure url=\"https://a.example/1.mp3\"/><enclosure url=\"https://a.example/2.mp3\"/></item></channel></rss>";

        // Off this thread, so an endless read fails the test rather than hang it.
        var feed = await Task.Run(() => Parse(xml)).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(("1", "1"), (feed.Show.Title, feed.Show.Author));
        var episode = Assert.Single(feed.Episodes);
        Assert.Equal(("1", "https://a.example/1.mp3", 1, 1), (episode.Title, episode.AudioUrl, episode.Season, episode.Number));
    }

    [Fact]
    public void ItemsWithoutAudioAreLeftOut()
    {
        var feed = Parse(Rss("""
            <item><title>Text only</title></item>
            <item/>
            <item><title>Video</title><enclosure url="https://a.example/v.mp4" type="video/mp4"/></item>
            <item><title>File</title><enclosure url="file:///etc/passwd" type="audio/mpeg"/></item>
            <item><title>Paper</title><enclosure url="https://a.example/x.pdf" type="application/pdf"/></item>
            <item><title>By name</title><enclosure url="https://a.example/x.mp3" type="application/octet-stream"/></item>
            <item><title>Bare</title><enclosure url="https://a.example/listen/5"/></item>
            """));
        Assert.Equal(["By name", "Bare"], feed.Episodes.Select(e => e.Title));
    }

    [Fact]
    public void AnEpisodeWithoutAGuidIsKnownByItsAudio()
    {
        var feed = Parse(Rss(Item("", "https://a.example/1.mp3") + Item("", "https://a.example/2.mp3") + Item("", "https://a.example/1.mp3")));
        Assert.Equal([PodcastKeys.ForEpisode(null, "https://a.example/1.mp3"), PodcastKeys.ForEpisode(null, "https://a.example/2.mp3")],
            feed.Episodes.Select(e => e.Key));
    }

    [Fact]
    public void ANewEpisodeUnderAnOldGuidDoesNotTakeItsPlace()
    {
        var old = Item("same", "https://a.example/1.mp3", "Tue, 03 Nov 2026 06:00:00 GMT");
        var key = Assert.Single(Parse(Rss(old)).Episodes).Key;

        var feed = Parse(Rss(Item("same", "https://a.example/2.mp3", "Tue, 10 Nov 2026 06:00:00 GMT") + old));

        Assert.Equal(["https://a.example/2.mp3", "https://a.example/1.mp3"], feed.Episodes.Select(e => e.AudioUrl));
        Assert.Equal(key, feed.Episodes[1].Key);
        Assert.NotEqual(key, feed.Episodes[0].Key);
    }

    [Fact]
    public void KeepsTheNewestOfAnEndlessFeed()
    {
        var items = new StringBuilder();
        var first = new DateTime(2000, 1, 1);
        for (var i = 0; i < FeedParser.MaxEpisodes + 10; i++)
            items.Append(Item($"g{i}", $"https://a.example/{i}.mp3", first.AddDays(i).ToString("r")));
        var feed = Parse(Rss(items.ToString()));
        Assert.Equal(FeedParser.MaxEpisodes, feed.Episodes.Count);
        Assert.Equal("T g10", feed.Episodes[0].Title);
    }

    [Fact]
    public void ForgivesWhatFeedsGetWrong()
    {
        // A line before the declaration, an undeclared prefix, HTML's entities, a bare
        // ampersand, a control character and a document type.
        var feed = Parse("\n\n<?xml version=\"1.0\"?><!DOCTYPE rss SYSTEM \"http://my.netscape.com/publish/formats/rss-0.91.dtd\">" +
            "<rss><channel><title>Caf&eacute; Q&A \u0001&copy; 2026</title><itunes:author>Me</itunes:author>" +
            Item("1", "https://a.example/1.mp3?a=1&b=2") + "</channel></rss>");
        Assert.Equal("Café Q&A © 2026", feed.Show.Title);
        Assert.Equal("Me", feed.Show.Author);
        Assert.Equal("https://a.example/1.mp3?a=1&b=2", feed.Episodes[0].AudioUrl);
    }

    [Fact]
    public void NoEntityOfAFeedsOwnIsExpanded()
    {
        var feed = Parse("<!DOCTYPE rss [<!ENTITY x SYSTEM \"file:///etc/passwd\"><!ENTITY y \"boom\">]><rss><channel><title>A &x; &y;</title>" +
            Item("1", "https://a.example/1.mp3") + "</channel></rss>");
        Assert.Equal("A &x; &y;", feed.Show.Title);
    }

    [Theory]
    [InlineData("windows-1252", "iso-8859-1", null)]
    [InlineData("windows-1252", "utf-8", null)]
    [InlineData("windows-1251", "windows-1251", null)]
    [InlineData("windows-1251", null, "windows-1251")]
    [InlineData("utf-8", "iso-8859-1", "iso-8859-1")]
    [InlineData("utf-16", "utf-16", null)]
    public void ReadsTheEncodingTheBytesAreIn(string real, string? declared, string? served)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var title = real == "windows-1251" ? "Поезда" : "Été à Zürich";
        var xml = $"<?xml version=\"1.0\"{(declared is null ? "" : $" encoding=\"{declared}\"")}?><rss><channel><title>{title}</title>{Item("1", "https://a.example/1.mp3")}</channel></rss>";
        Assert.Equal(title, FeedParser.Parse(Encoding.GetEncoding(real).GetBytes(xml), Address, served).Show.Title);
    }

    [Fact]
    public void AFeedThatBreaksOffKeepsWhatCame()
    {
        var feed = Parse("<rss><channel><title>Show</title>" + Item("1", "https://a.example/1.mp3") + "<item><title>Cut");
        Assert.False(feed.IsWhole);
        Assert.Single(feed.Episodes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"error\":1}")]
    [InlineData("<!DOCTYPE html><html><head><title>Sign in</title></head><body><br></body></html>")]
    [InlineData("<rss><channel></channel></rss>")]
    [InlineData("<opml><body/></opml>")]
    public void WhatIsNoFeedSaysSo(string text) =>
        Assert.Equal(PodcastFailure.NotAFeed, Assert.Throws<PodcastException>(() => Parse(text)).Failure);

    [Fact]
    public void AnEmptyShowIsAFeed() => Assert.Empty(Parse(Rss("")).Episodes);

    [Fact]
    public void ReadsAtomToo()
    {
        var feed = Parse("""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>Atom show</title><author><name>Bo</name></author>
            <link rel="self" href="https://a.example/self"/><link href="https://a.example/"/>
            <entry><id>e1</id><title>First</title><published>2026-11-03T06:00:00Z</published><updated>2026-11-04T06:00:00Z</updated>
            <link rel="alternate" href="https://a.example/1"/><link rel="enclosure" type="audio/ogg" length="5" href="/1.ogg"/>
            <content type="html">&lt;p&gt;Notes&lt;/p&gt;</content></entry></feed>
            """);
        Assert.Equal(("Atom show", "Bo", "https://a.example/"), (feed.Show.Title, feed.Show.Author, feed.Show.Homepage));
        var episode = Assert.Single(feed.Episodes);
        Assert.Equal(("First", "https://shows.example/1.ogg", "Notes", 3), (episode.Title, episode.AudioUrl, episode.Description, episode.PublishedAt!.Value.Day));
    }

    [Fact]
    public void ReadsAChaptersFile()
    {
        var chapters = ChaptersFile.Parse("""
            {"version":"1.2.0","chapters":[{"startTime":60.5,"title":"Two &amp; more"},{"startTime":0,"title":"One"},
             {"startTime":70,"title":"Hidden","toc":false},{"startTime":80},{"startTime":"x","title":"Bad"},{"startTime":-1,"title":"Bad"},7]}
            """u8.ToArray());
        Assert.Equal([(0.0, "One"), (60.5, "Two & more")], chapters.Select(c => (c.Start.TotalSeconds, c.Title)));
        Assert.Empty(ChaptersFile.Parse("not json"u8.ToArray()));
        Assert.Empty(ChaptersFile.Parse("[]"u8.ToArray()));
        Assert.Empty(ChaptersFile.Parse("{\"chapters\":[{\"startTime\":1,\"title\":\"\\ud800\"}]}"u8.ToArray()));
    }
}
