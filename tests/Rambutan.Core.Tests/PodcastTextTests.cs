using System.Text;
using Rambutan.Core.IO;
using Rambutan.Core.Podcasts;

namespace Rambutan.Core.Tests;

public class PodcastTextTests
{
    [Theory]
    [InlineData("Tue, 03 Nov 2026 06:00:00 GMT", "2026-11-03T06:00:00Z")]
    [InlineData("Tue, 03 Nov 2026 06:00:00 +0100", "2026-11-03T05:00:00Z")]
    [InlineData("Tue, 03 Nov 2026 06:00:00 -05:30", "2026-11-03T11:30:00Z")]
    [InlineData("Tue, 3 Nov 2026 06:00 EST", "2026-11-03T11:00:00Z")]
    [InlineData("Tuesday, 03 November 2026 06:00:00 PDT", "2026-11-03T13:00:00Z")]
    // The weekday is wrong.
    [InlineData("Mon, 03 Nov 2026 06:00:00 GMT", "2026-11-03T06:00:00Z")]
    [InlineData("03 Nov 26 06:00:00 UT", "2026-11-03T06:00:00Z")]
    [InlineData("Nov 3, 2026 6:05 PM", "2026-11-03T18:05:00Z")]
    [InlineData("  Tue,03 Nov 2026 06:00:00   Z ", "2026-11-03T06:00:00Z")]
    [InlineData("Tue, 03 Nov 2026", "2026-11-03T00:00:00Z")]
    [InlineData("Tue, 03 Nov 2026 24:00:00 GMT", "2026-11-04T00:00:00Z")]
    [InlineData("2026-11-03T06:00:00Z", "2026-11-03T06:00:00Z")]
    [InlineData("2026-11-03T06:00:00+02:00", "2026-11-03T04:00:00Z")]
    [InlineData("2026-11-03 06:00:00", "2026-11-03T06:00:00Z")]
    public void ReadsTheDatesFeedsWrite(string text, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), PodcastText.Date(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("31 Feb 2026 10:00:00 GMT")]
    [InlineData("Thu, 01 Jan 0001 00:00:00 GMT")]
    [InlineData("Tue, 03 Nov 20266 06:00:00 GMT")]
    [InlineData("+ - : , ::")]
    public void ADateThatIsNoneIsNull(string? text) => Assert.Null(PodcastText.Date(text));

    [Theory]
    [InlineData("3723", 3723)]
    [InlineData("62:03", 3723)]
    [InlineData("1:02:03", 3723)]
    [InlineData(" 01:02:03 ", 3723)]
    [InlineData("3723.4", 3723)]
    [InlineData("0", null)]
    [InlineData("00:00:00", null)]
    [InlineData("", null)]
    [InlineData("an hour", null)]
    [InlineData("-5", null)]
    [InlineData("1:2:3:4", null)]
    [InlineData("99999999999999", null)]
    public void ReadsALength(string text, int? seconds) =>
        Assert.Equal(seconds is { } s ? TimeSpan.FromSeconds(s) : null, PodcastText.Length(text));

    [Theory]
    [InlineData("https://a.example/x.mp3", "https://a.example/x.mp3")]
    [InlineData("//cdn.example/x.mp3", "https://cdn.example/x.mp3")]
    [InlineData("/x.mp3", "https://shows.example/x.mp3")]
    [InlineData("x.mp3?a=b", "https://shows.example/feeds/x.mp3?a=b")]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("ftp://a.example/x.mp3", null)]
    [InlineData("C:\\Windows\\x.mp3", null)]
    [InlineData(" ", null)]
    [InlineData("http://a\uFFFD.example/x.mp3", null)]
    public void OnlyWebAddressesAreTaken(string address, string? expected) =>
        Assert.Equal(expected, WebAddress.Clean(address, new Uri("https://shows.example/feeds/one.xml")));

    [Theory]
    [InlineData("http://localhost/x")]
    [InlineData("http://127.0.0.1:41742/x")]
    [InlineData("http://2130706433/x")]
    [InlineData("http://0x7f.1/x")]
    [InlineData("http://10.1.2.3/x")]
    [InlineData("http://172.20.0.1/x")]
    [InlineData("http://192.168.1.1/x")]
    [InlineData("http://169.254.169.254/x")]
    [InlineData("http://100.64.0.9/x")]
    [InlineData("http://[::1]/x")]
    [InlineData("http://[::ffff:192.168.1.1]/x")]
    [InlineData("http://[fd00::1]/x")]
    [InlineData("http://[fe80::1]/x")]
    [InlineData("http://nas/x")]
    [InlineData("http://nas.local./x")]
    [InlineData("http://router.lan/x")]
    public void OnlyAServerAtHomeMayNameAnotherThere(string address)
    {
        Assert.Null(WebAddress.Clean(address, new Uri("https://shows.example/one.xml")));
        Assert.NotNull(WebAddress.Clean(address, new Uri("http://192.168.1.5/one.xml")));
        // What the user typed is theirs to ask for.
        Assert.NotNull(WebAddress.Clean(address));
    }

    [Theory]
    [InlineData("http://172.32.0.1/")]
    [InlineData("http://100.128.0.1/")]
    [InlineData("http://[2606:4700::1]/")]
    [InlineData("https://local.example/")]
    public void OthersAreTheInternet(string address) => Assert.False(WebAddress.IsLocal(new Uri(address)));

    [Fact]
    public void ARelativeAddressAloneIsNone()
    {
        Assert.Null(WebAddress.Clean("/etc/passwd"));
        Assert.Null(WebAddress.Clean("x.mp3"));
    }

    [Fact]
    public void AQueryIsWordsAFeedOrAnAppleShow()
    {
        Assert.Null(PodcastQuery.Parse("  "));
        Assert.Equal(new PodcastQuery.Search("night trains"), PodcastQuery.Parse(" night trains "));
        Assert.Equal(new PodcastQuery.Search("trains"), PodcastQuery.Parse("trains"));
        Assert.Equal(new PodcastQuery.Search("AC/DC"), PodcastQuery.Parse("AC/DC"));
        Assert.Equal(new PodcastQuery.Search("radio.co"), PodcastQuery.Parse("radio.co"));
        Assert.Equal(new PodcastQuery.Feed("https://a.example/feed.xml"), PodcastQuery.Parse("https://a.example/feed.xml"));
        Assert.Equal(new PodcastQuery.Feed("https://a.example/feed.xml"), PodcastQuery.Parse("a.example/feed.xml"));
        Assert.Equal(new PodcastQuery.Feed("https://a.example/feed.xml"), PodcastQuery.Parse("feed://a.example/feed.xml"));
        Assert.Equal(new PodcastQuery.Feed("https://a.example/feed.xml"), PodcastQuery.Parse("feed:https://a.example/feed.xml"));
        Assert.Equal(new PodcastQuery.Feed("https://a.example/feed.xml"), PodcastQuery.Parse("itpc://a.example/feed.xml"));
        Assert.Equal(new PodcastQuery.AppleShow("123456"),
            PodcastQuery.Parse("https://podcasts.apple.com/fr/podcast/night-trains/id123456?i=1000"));
        Assert.IsType<PodcastQuery.Search>(PodcastQuery.Parse("file:///etc/passwd"));
    }

    [Theory]
    [InlineData("<p>One</p><p>Two<br>Three</p>", "One\n\nTwo\nThree")]
    [InlineData("<ul><li>A</li><li>B</li></ul>after", "• A\n• B\n\nafter")]
    [InlineData("Fish &amp; chips &#8212; caf&eacute;&nbsp;now", "Fish & chips — café now")]
    [InlineData("a<script>var x = '<p>no</p>';</script>b<style>p{}</style>c", "abc")]
    [InlineData("1 < 2 and 3 > 2", "1 < 2 and 3 > 2")]
    [InlineData("<!-- hidden <p> -->shown", "shown")]
    [InlineData("plain\nlines\n\n\n\nstay", "plain\nlines\n\nstay")]
    [InlineData("<p>lines\nin a\nparagraph</p>", "lines in a paragraph")]
    [InlineData("See <a href=\"https://a.example/x\">the map</a>.", "See the map (https://a.example/x).")]
    [InlineData("See <a data-href='no' href='https://a.example/x'>https://a.example/x</a>.", "See https://a.example/x.")]
    [InlineData("See <a href=\"https://www.a.example/\">a.example</a>.", "See https://www.a.example/.")]
    [InlineData("<a href=\"javascript:alert(1)\">press</a>", "press")]
    [InlineData("<a href=\"https://a.example\"><img src=x></a>pic", "pic")]
    [InlineData("cut <b", "cut")]
    public void HtmlBecomesText(string html, string expected) => Assert.Equal(expected, NotesText.FromHtml(html));

    [Fact]
    public void NothingIsNull()
    {
        Assert.Null(NotesText.FromHtml(null));
        Assert.Null(NotesText.FromHtml("<p> &nbsp; </p>"));
        Assert.Null(NotesText.OneLine("<b></b>"));
        Assert.Equal("Two lines", NotesText.OneLine("Two\n lines"));
    }

    [Fact]
    public async Task HostileHtmlIsReadInOnePass()
    {
        await Task.Run(() =>
        {
            Assert.NotNull(NotesText.FromHtml(new string('<', 2_000_000)));
            NotesText.FromHtml(string.Concat(Enumerable.Repeat("<a href=", 300_000)));
            NotesText.FromHtml(string.Concat(Enumerable.Repeat("<script>", 300_000)));
            Assert.Equal(NotesText.MaxLength, NotesText.FromHtml(new string('x', 3_000_000))!.Length);
            NotesText.Links(string.Concat(Enumerable.Repeat("http", 500_000)));
            LenientXml.Open(Encoding.UTF8.GetBytes(new string('&', 1_000_000))).Dispose();
        }).WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void FindsTheLinksInAText()
    {
        const string text = "Go to https://a.example/b_(c), or (http://d.example/?q=1). Not httpx or https://.";
        var links = NotesText.Links(text);
        Assert.Equal(["https://a.example/b_(c)", "http://d.example/?q=1"], links.Select(l => l.Url));
        Assert.Equal("https://a.example/b_(c)", text.Substring(links[0].Start, links[0].Length));
        Assert.Empty(NotesText.Links(null));
    }

    [Fact]
    public void OpmlIsReadThroughItsFolders()
    {
        const string opml = """
            <?xml version="1.0"?><opml version="2.0"><head><title>x</title></head><body>
            <outline text="Folder"><outline text="Deep"><outline type="rss" text="One &amp; only" xmlUrl="https://a.example/1"/></outline></outline>
            <outline type="rss" title="Two" xmlurl="http://a.example/2/"/>
            <outline type="rss" text="Again" xmlUrl="http://a.example/1"/>
            <outline type="rss" text="Bad" xmlUrl="file:///etc/passwd"/>
            <outline text="No address"/>
            </body></opml>
            """;
        Assert.Equal([new OpmlFeed("One & only", "https://a.example/1"), new OpmlFeed("Two", "http://a.example/2/")],
            Opml.Read(Encoding.UTF8.GetBytes(opml)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<rss><channel/></rss>")]
    [InlineData("<html><body>x</body></html>")]
    public void WhatIsNotOpmlSaysSo(string text) =>
        Assert.Equal(PodcastFailure.NotAFeed, Assert.Throws<PodcastException>(() => Opml.Read(Encoding.UTF8.GetBytes(text))).Failure);

    [Fact]
    public void ATornListStillGivesItsShows() =>
        Assert.Single(Opml.Read("<opml><body><outline xmlUrl='https://a.example/1'/><outline xmlUrl='https://a.ex"u8.ToArray()));

    [Fact]
    public void AnExportIsReadBack()
    {
        Podcast[] shows =
        [
            new("k1", "https://a.example/1?x=1&y=2", "Quotes \" & 1 < 2", null, null, "https://a.example/", null),
            new("k2", "https://b.example/2", "Été 🎙", null, null, null, null),
        ];
        var read = Opml.Read(Opml.Write(shows, "My shows", DateTimeOffset.UnixEpoch));
        Assert.Equal(shows.Select(s => new OpmlFeed(s.Title, s.FeedUrl)), read);
    }

    [Fact]
    public void NoEntityIsExpandedAndNothingIsFetched()
    {
        const string bomb = """
            <?xml version="1.0"?><!DOCTYPE opml [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;"><!ENTITY f SYSTEM "file:///etc/passwd">]>
            <opml><body><outline text="&b;&f;" xmlUrl="https://a.example/1"/></body></opml>
            """;
        Assert.Equal("&b;&f;", Opml.Read(Encoding.UTF8.GetBytes(bomb)).Single().Title);
    }
}
