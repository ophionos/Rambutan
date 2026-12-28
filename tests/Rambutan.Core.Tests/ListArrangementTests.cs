using System.Diagnostics;
using Rambutan.Core.Lists;

namespace Rambutan.Core.Tests;

/// <summary>Finding and sorting within a list the app holds.</summary>
public class ListArrangementTests
{
    private static readonly ListKeys[] Rows =
    [
        new("Jóga", "Björk", "Homogenic", TimeSpan.FromSeconds(305)),
        new("army of me", "Björk", "Post", TimeSpan.FromSeconds(234)),
        new("Around the World", "Daft Punk", "Homework", TimeSpan.FromSeconds(429)),
        new("Untagged"),
        new("Hyperballad", "Björk", "Post", TimeSpan.FromSeconds(321)),
    ];

    private static int[] Arrange(string? query, ListSort sort = ListSort.Default) =>
        ListArrangement.Arrange(Rows, r => r, query, sort);

    [Theory]
    [InlineData("bjork", new[] { 0, 1, 4 })]
    [InlineData("BJÖRK post", new[] { 1, 4 })]
    [InlineData("  joga   homogenic ", new[] { 0 })]
    [InlineData("daft bjork", new int[0])]
    [InlineData("home", new[] { 2 })]
    [InlineData("hom", new[] { 0, 2 })]
    [InlineData(null, new[] { 0, 1, 2, 3, 4 })]
    [InlineData("   ", new[] { 0, 1, 2, 3, 4 })]
    public void EveryWordIsInTheTitleArtistOrAlbum(string? query, int[] expected) =>
        Assert.Equal(expected, Arrange(query));

    [Theory]
    [InlineData(ListSort.Title, new[] { 1, 2, 4, 0, 3 })]
    [InlineData(ListSort.Artist, new[] { 0, 1, 4, 2, 3 })]
    [InlineData(ListSort.Album, new[] { 2, 0, 1, 4, 3 })]
    [InlineData(ListSort.Duration, new[] { 1, 0, 4, 2, 3 })]
    public void SortingIgnoresCase_KeepsTies_AndPutsRowsWithoutOneLast(ListSort sort, int[] expected) =>
        Assert.Equal(expected, Arrange(null, sort));

    [Fact]
    public void AFilterAndAnOrderWorkTogether() =>
        Assert.Equal([1, 4, 0], Arrange("bjork", ListSort.Title));

    [Fact]
    public void Newest_PutsTheNewestFirst()
    {
        var day = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ListKeys[] rows = [new("a", Newest: day), new("b"), new("c", Newest: day.AddDays(2))];

        Assert.Equal([2, 0, 1], ListArrangement.Arrange(rows, r => r, null, ListSort.Newest));
    }

    /// <summary>It runs off the UI thread; this only keeps it from going quadratic.</summary>
    [Fact]
    public void FiveThousandRows_TakeNoNoticeableTime()
    {
        var rows = Enumerable.Range(0, 5000)
            .Select(i => new ListKeys($"Sóng number {i * 7919 % 5000}", $"Artist {i % 300}", $"Album {i % 900}", TimeSpan.FromSeconds(i % 400)))
            .ToArray();
        ListArrangement.Arrange(rows, r => r, "song 1", ListSort.Artist);

        var clock = Stopwatch.StartNew();
        ListArrangement.Arrange(rows, r => r, "song 1", ListSort.Artist);
        var filtered = clock.ElapsedMilliseconds;
        clock.Restart();
        ListArrangement.Arrange(rows, r => r, null, ListSort.Artist);

        TestContext.Current.SendDiagnosticMessage($"filter {filtered} ms, sort {clock.ElapsedMilliseconds} ms");
        Assert.InRange(filtered + clock.ElapsedMilliseconds, 0, 2000);
    }
}
