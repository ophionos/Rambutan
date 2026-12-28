using System.Globalization;
using Rambutan.Core.Spoken;
using Rambutan.Core.Text;

namespace Rambutan.Core.Audiobooks;

public enum BookSort
{
    RecentlyAdded,
    Title,
    Author,
    RecentlyPlayed,
}

/// <summary>The order and the search of a list of books, over what is loaded.</summary>
public static class BookList
{
    /// <param name="query">Every word has to be in the title, the author, the narrator
    /// or the series, whatever its case and accents.</param>
    /// <param name="placeOf">The listener's place in a book.</param>
    public static IReadOnlyList<BookSummary> Arrange(
        IEnumerable<BookSummary> books, string? query, BookSort sort, Func<BookSummary, SpokenPlace?> placeOf)
    {
        var words = SettingsFilter.Words(query);
        var found = words.Length == 0
            ? books
            : books.Where(b => SettingsFilter.Matches(words, [b.Title, b.Subtitle, b.Series, .. b.Authors, .. b.Narrators]));
        var text = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        return sort switch
        {
            BookSort.Title => [.. found.OrderBy(b => b.Title, text)],
            BookSort.Author =>
            [
                .. found.OrderBy(b => b.Authors.Count == 0).ThenBy(b => b.AuthorLine, text)
                    .ThenBy(b => b.Series ?? "", text).ThenBy(SequenceNumber).ThenBy(b => b.Title, text),
            ],
            BookSort.RecentlyPlayed =>
            [
                .. found.Select(b => (Book: b, Played: PlayedAt(placeOf(b))))
                    .OrderByDescending(p => p.Played).ThenBy(p => p.Book.Title, text).Select(p => p.Book),
            ],
            _ => [.. found.OrderByDescending(b => b.AddedAt ?? DateTimeOffset.MinValue).ThenBy(b => b.Title, text)],
        };
    }

    /// <summary>The books begun and not finished, the last heard first.</summary>
    public static IReadOnlyList<BookSummary> Continue(
        IEnumerable<BookSummary> books, IReadOnlySet<string> hidden, Func<BookSummary, SpokenPlace?> placeOf) =>
    [
        .. books.Where(b => !hidden.Contains(b.Id))
            .Select(b => (Book: b, Place: placeOf(b)))
            .Where(p => p.Place is { IsStarted: true })
            .OrderByDescending(p => p.Place!.ChangedAt)
            .Select(p => p.Book),
    ];

    private static DateTimeOffset PlayedAt(SpokenPlace? place) =>
        place is { IsStarted: true } or { IsFinished: true } ? place.ChangedAt : DateTimeOffset.MinValue;

    private static double SequenceNumber(BookSummary book)
    {
        var text = book.Sequence.AsSpan().Trim();
        var length = 0;
        while (length < text.Length && (char.IsAsciiDigit(text[length]) || text[length] == '.'))
            length++;
        return double.TryParse(text[..length], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            ? number
            : double.MaxValue;
    }
}
