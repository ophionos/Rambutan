using Rambutan.Core.Audiobooks;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>A place a server has, its time already on this computer's clock.</summary>
internal sealed record ServerPlace(TimeSpan Position, TimeSpan? Duration, bool IsFinished, DateTimeOffset ChangedAt)
{
    /// <summary>The user took it off the server's own "continue listening".</summary>
    public bool IsHidden { get; init; }

    public SpokenPlace ToPlace(string id) => new(id, Position, Duration, IsFinished, ChangedAt) { SyncedAt = ChangedAt };
}

/// <summary>A book ready to play.</summary>
/// <param name="Chapters">Its own only.</param>
/// <param name="Place">What opening it said of the listener's place, when it did.</param>
internal sealed record OpenedBook(
    IReadOnlyList<BookFile> Files, IReadOnlyList<MediaSegment> Segments, IReadOnlyDictionary<string, string>? Headers,
    IReadOnlyList<Chapter> Chapters, TimeSpan? Duration, TimeSpan? Place)
{
    /// <summary>The token its addresses were given with; null when they need none.</summary>
    public string? Token { get; init; }
}

/// <summary>A place to put on the server.</summary>
/// <param name="Listened">Listening since the last one that went through.</param>
/// <param name="IsLive">The book plays now, so this place is the newest there is.</param>
/// <param name="Closes">Nothing more follows for now: another book, a stop, the app's end.</param>
internal sealed record PlaceReport(string BookId, SpokenPlace Place, TimeSpan Listened, bool IsLive, bool Closes);

/// <summary>
/// One server's books behind the model both servers share. Every call may throw
/// <see cref="AudiobookException"/>; the calls for one server's places come one at a time.
/// </summary>
internal interface IAudiobookClient
{
    Task<IReadOnlyList<BookLibrary>> LibrariesAsync(CancellationToken ct);

    /// <summary>Every audiobook of the library.</summary>
    Task<IReadOnlyList<BookSummary>> BooksAsync(BookLibrary library, CancellationToken ct);

    /// <summary>The places the server gives without asking book by book: all, or those in progress.</summary>
    Task<IReadOnlyDictionary<string, ServerPlace>> PlacesAsync(CancellationToken ct);

    /// <summary>Null when it has none.</summary>
    Task<ServerPlace?> PlaceAsync(string bookId, CancellationToken ct);

    Task<BookDetails> DetailsAsync(string bookId, CancellationToken ct);

    /// <param name="refused">The token whose addresses stopped being served, to get another.</param>
    Task<OpenedBook> OpenAsync(string bookId, string? refused, CancellationToken ct);

    /// <summary>Puts a place on the server, never over a later one.</summary>
    /// <returns>The later place the server has instead, or null when it took this one.</returns>
    Task<ServerPlace?> SendAsync(PlaceReport report, CancellationToken ct);

    /// <summary>Null without a cover.</summary>
    Task<byte[]?> CoverAsync(string bookId, string? tag, CancellationToken ct);

    /// <summary>The book's page on the server, for a browser.</summary>
    Uri PageOf(string bookId);

    Task SignOutAsync(CancellationToken ct);
}
