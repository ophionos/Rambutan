using Rambutan.Core.Text;

namespace Rambutan.Core.Lists;

/// <summary>The orders a long list can be put in.</summary>
public enum ListSort
{
    /// <summary>The list's own: a playlist's positions, the library's order.</summary>
    Default,
    Title,
    /// <summary>By artist, then album, then the list's own order.</summary>
    Artist,
    /// <summary>By album; the songs of one keep the list's own order.</summary>
    Album,
    /// <summary>Shortest first.</summary>
    Duration,
    /// <summary>Newest file first.</summary>
    Newest,
}

/// <summary>What a row is found and sorted by.</summary>
/// <param name="Artist">A card's second line, which names its artist or owner.</param>
/// <param name="Newest">When the file was written or downloaded.</param>
public readonly record struct ListKeys(
    string? Title, string? Artist = null, string? Album = null,
    TimeSpan? Duration = null, DateTimeOffset? Newest = null);

/// <summary>
/// Finding and sorting within a list the app already holds. Every word of the
/// query has to appear in the row's title, artist or album, ignoring case and
/// accents. Nothing is ranked: the matches keep the order asked for.
/// </summary>
public static class ListArrangement
{
    /// <summary>
    /// The indexes of the rows that match <paramref name="query"/> (all of them
    /// for a blank one), in the order they show. Rows equal by the sort keep
    /// their own order; rows without what it sorts by go last.
    /// </summary>
    public static int[] Arrange<T>(
        IReadOnlyList<T> rows, Func<T, ListKeys> keys, string? query, ListSort sort, CancellationToken ct = default)
    {
        var words = FoldedText.Words(query);
        var found = new List<(int Index, ListKeys Keys)>(words.Length == 0 ? rows.Count : 16);
        for (var i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var key = keys(rows[i]);
            if (words.Length == 0 || Matches(key, words))
                found.Add((i, key));
        }

        var text = StringComparer.CurrentCultureIgnoreCase;
        // OrderBy is stable, which is what keeps equal rows in the list's order.
        IEnumerable<(int Index, ListKeys Keys)> ordered = sort switch
        {
            ListSort.Title => found.OrderBy(r => string.IsNullOrWhiteSpace(r.Keys.Title)).ThenBy(r => r.Keys.Title, text),
            ListSort.Artist => found
                .OrderBy(r => string.IsNullOrWhiteSpace(r.Keys.Artist)).ThenBy(r => r.Keys.Artist, text)
                .ThenBy(r => string.IsNullOrWhiteSpace(r.Keys.Album)).ThenBy(r => r.Keys.Album, text),
            ListSort.Album => found.OrderBy(r => string.IsNullOrWhiteSpace(r.Keys.Album)).ThenBy(r => r.Keys.Album, text),
            ListSort.Duration => found.OrderBy(r => r.Keys.Duration ?? TimeSpan.MaxValue),
            ListSort.Newest => found.OrderByDescending(r => r.Keys.Newest ?? DateTimeOffset.MinValue),
            _ => found,
        };
        return ordered.Select(r => r.Index).ToArray();
    }

    private static bool Matches(in ListKeys keys, string[] words)
    {
        var title = FoldedText.Of(keys.Title);
        string? artist = null, album = null;
        foreach (var word in words)
        {
            if (title.Contains(word, StringComparison.Ordinal))
                continue;
            artist ??= FoldedText.Of(keys.Artist);
            if (artist.Contains(word, StringComparison.Ordinal))
                continue;
            album ??= FoldedText.Of(keys.Album);
            if (!album.Contains(word, StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
