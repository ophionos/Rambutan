using Rambutan.Core.Models;
using Rambutan.Core.Spoken;

namespace Rambutan.Core.Audiobooks;

/// <summary>One of a server's libraries that can hold audiobooks.</summary>
public sealed record BookLibrary(string Id, string Name);

/// <summary>A book as a server's list has it.</summary>
/// <param name="Id">The server's own id, which may hold any character.</param>
public sealed record BookSummary(string Id, string LibraryId, string Title)
{
    public string? Subtitle { get; init; }
    public IReadOnlyList<string> Authors { get; init; } = [];
    public IReadOnlyList<string> Narrators { get; init; } = [];
    public string? Series { get; init; }

    /// <summary>Its number in the series, as the server writes it ("1", "2.5", "1-3").</summary>
    public string? Sequence { get; init; }

    /// <summary>Null where the server's list doesn't say.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Null when it has no cover; another value when the cover changed.</summary>
    public string? CoverTag { get; init; }

    public DateTimeOffset? AddedAt { get; init; }

    /// <summary>How much of it was heard, 0 to 1, where the list says so without a
    /// place; for a card only, as it has no time to compare a place by.</summary>
    public double? HeardFraction { get; init; }

    public string AuthorLine => string.Join(", ", Authors);
}

/// <summary>One audio file of a book, on the whole book's timeline.</summary>
public sealed record BookFile(string Id, string Title, TimeSpan Start, TimeSpan Duration);

/// <param name="Description">Plain text; empty without one.</param>
/// <param name="Chapters">In order of their start; empty when it has none.</param>
public sealed record BookDetails(
    BookSummary Summary, string Description, IReadOnlyList<Chapter> Chapters, IReadOnlyList<BookFile> Files);

public static class BookTracks
{
    /// <summary>A book as the queue holds it. It has no cover address: the track is
    /// saved and shown to other programs, and the address names the user's server.</summary>
    public static TrackInfo ToTrack(string serverKey, BookSummary book) => new()
    {
        VideoId = SpokenIds.Audiobook(serverKey, book.Id),
        Title = book.Title,
        Artists = [.. book.Authors.Select(name => new ArtistRef(name, null))],
        Duration = book.Duration,
    };
}
