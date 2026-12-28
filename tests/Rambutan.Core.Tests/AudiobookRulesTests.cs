using Rambutan.Core.Audiobooks;
using Rambutan.Core.Spoken;

namespace Rambutan.Core.Tests;

public sealed class AudiobookRulesTests
{
    private static readonly DateTimeOffset At = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static BookSummary Book(string id, string title, string author, int added, string? series = null, string? number = null) =>
        new(id, "l", title) { Authors = [author], AddedAt = At.AddDays(added), Series = series, Sequence = number };

    private static readonly BookSummary[] Books =
    [
        Book("1", "Émile's Garden", "Zola B", 1),
        Book("2", "Storm", "Adams C", 3, "Weather", "10"),
        Book("3", "Drizzle", "Adams C", 2, "Weather", "2"),
    ];

    private static string Order(BookSort sort, string? query = null, Func<BookSummary, SpokenPlace?>? places = null) =>
        string.Concat(BookList.Arrange(Books, query, sort, places ?? (_ => null)).Select(b => b.Id));

    [Theory]
    [InlineData("The Book - 01.mp3", "The Book - 02.mp3", "Part 1", "Part 2")]
    [InlineData("9.mp3", "10.mp3", "Part 1", "Part 2")]
    [InlineData("01 Arrival.mp3", "02 Departure.mp3", "01 Arrival", "02 Departure")]
    public void Files_named_only_by_number_are_called_parts(string first, string second, string one, string two)
    {
        BookFile[] files = [new("a", first, TimeSpan.Zero, TimeSpan.FromHours(1)), new("b", second, TimeSpan.FromHours(1), TimeSpan.FromHours(1))];

        Assert.Equal([one, two], BookTimeline.Chapters([], files, n => $"Part {n}").Select(c => c.Title));
    }

    [Fact]
    public void Sorts_and_searches()
    {
        Assert.Equal("231", Order(BookSort.RecentlyAdded));
        Assert.Equal("312", Order(BookSort.Title));
        Assert.Equal("321", Order(BookSort.Author)); // A series in its own order: 2 before 10.
        Assert.Equal("1", Order(BookSort.Title, "emile zola"));
        Assert.Equal("32", Order(BookSort.Title, "weather"));
        Assert.Equal("", Order(BookSort.Title, "weather zola"));
    }

    [Fact]
    public void Recently_played_and_continue_listening_go_by_the_places()
    {
        SpokenPlace? Place(BookSummary b) => b.Id switch
        {
            "1" => new(b.Id, TimeSpan.FromMinutes(5), null, false, At),
            "2" => new(b.Id, TimeSpan.FromMinutes(5), null, false, At.AddHours(1)),
            _ => new(b.Id, TimeSpan.Zero, null, true, At.AddHours(2)),
        };
        Assert.Equal("321", Order(BookSort.RecentlyPlayed, places: Place));
        Assert.Equal(["2", "1"], BookList.Continue(Books, new HashSet<string>(), Place).Select(b => b.Id));
        Assert.Equal(["1"], BookList.Continue(Books, new HashSet<string> { "2" }, Place).Select(b => b.Id));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("Plain\ntext < 5 & more", "Plain\ntext < 5 & more")]
    [InlineData("<p>One\nline.</p><p>Two &amp; <b>three</b>.</p>", "One line.\n\nTwo & three.")]
    [InlineData("a<br/>b<ul><li>c</li><li>d</li></ul>", "a\nb\n\n• c\n\n• d")]
    [InlineData("<p>x</p><script>alert(1)</script><style>p{}</style>y", "x\n\ny")]
    [InlineData("<p>cut <a href=", "cut")]
    public void Descriptions_are_plain_text(string? html, string text) => Assert.Equal(text, BookText.Plain(html));

    [Fact]
    public void Places_map_between_the_book_and_its_files()
    {
        BookFile[] files =
        [
            new("a", "One.mp3", TimeSpan.Zero, TimeSpan.FromMinutes(10)),
            new("b", "", TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5)),
        ];
        Assert.Equal(("a", TimeSpan.FromMinutes(9)), Of(9));
        Assert.Equal(("b", TimeSpan.Zero), Of(10));
        Assert.Equal(("b", TimeSpan.FromMinutes(5)), Of(99));
        Assert.Equal(TimeSpan.FromMinutes(12), BookTimeline.PositionOf(files, "b", TimeSpan.FromMinutes(2)));
        Assert.Null(BookTimeline.PositionOf(files, "c", TimeSpan.Zero));
        Assert.Null(BookTimeline.Locate([], TimeSpan.Zero));
        Assert.Equal(["One", "Part 2"], BookTimeline.Chapters([], files, Part).Select(c => c.Title));
        Assert.Empty(BookTimeline.Chapters([], [files[0]], Part));
        Assert.Equal("Own", Assert.Single(BookTimeline.Chapters([new(TimeSpan.Zero, "Own")], files, Part)).Title);

        static string Part(int number) => $"Part {number}";

        (string, TimeSpan) Of(int minutes)
        {
            var at = BookTimeline.Locate(files, TimeSpan.FromMinutes(minutes))!.Value;
            return (at.File.Id, at.Offset);
        }
    }

    [Theory]
    [InlineData("nas:13378", "https://nas:13378/ https://nas:13378/audiobookshelf http://nas:13378/ http://nas:13378/audiobookshelf")]
    [InlineData("https://a.b/audiobookshelf/", "https://a.b/audiobookshelf https://a.b/audiobookshelf/audiobookshelf https://a.b/")]
    [InlineData("http://sam:secret@a.b/x?q=1#f", "http://a.b/x http://a.b/x/audiobookshelf http://a.b/ http://a.b/audiobookshelf")]
    [InlineData("https://a.b/abs/item/7", "https://a.b/abs/item/7 https://a.b/abs/item/7/audiobookshelf https://a.b/abs/item https://a.b/abs https://a.b/ https://a.b/audiobookshelf")]
    [InlineData("", "")]
    [InlineData("a b", "")]
    [InlineData("ftp://a.b", "")]
    public void Addresses_are_tried_in_order(string typed, string expected) =>
        Assert.Equal(expected, string.Join(' ', ServerAddress.Candidates(typed).Select(u => u.AbsoluteUri)));

    [Fact]
    public void Paths_go_below_the_servers_own()
    {
        Assert.Equal("https://a.b/x/api/me?q=1", ServerAddress.Append(new("https://a.b/x"), "/api/me?q=1").AbsoluteUri);
        Assert.Equal("https://a.b/api", ServerAddress.Append(new("https://a.b"), "api").AbsoluteUri);
    }

    private sealed class Clock : TimeProvider
    {
        public long Now;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    [Fact]
    public void Only_time_that_passed_while_playing_counts()
    {
        var clock = new Clock();
        var listened = new ListenedTime(clock);
        clock.Now += 9000;
        listened.Tick();
        Assert.Equal(TimeSpan.Zero, listened.Take());
        listened.Play();
        clock.Now += 1000;
        listened.Tick();
        clock.Now += 600_000; // The computer slept.
        listened.Tick();
        Assert.Equal(TimeSpan.FromSeconds(6), listened.Take());
        listened.Pause();
        clock.Now += 1000;
        Assert.Equal(TimeSpan.Zero, listened.Take());
    }

    [Fact]
    public void A_book_in_the_queue_names_no_address()
    {
        var track = BookTracks.ToTrack("k", Books[0]);
        Assert.Equal(("audiobook:k:1", null), (track.VideoId, track.ThumbnailUrl));
    }
}
