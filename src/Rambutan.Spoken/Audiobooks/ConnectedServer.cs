using System.Collections.Concurrent;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>One connected server: its books as last listed, and the requests for more.
/// Used from any thread.</summary>
public sealed class ConnectedServer
{
    private readonly BookListStore _store;
    private readonly SpokenPlaces _places;
    private readonly Func<int, string> _untitledChapter;
    private readonly ConcurrentDictionary<string, IReadOnlyList<Chapter>> _chapters = new();
    private readonly Lock _gate = new();
    private Task? _refreshing;
    private volatile BookListing _listing;
    private volatile IReadOnlyDictionary<string, BookSummary> _byId;

    internal ConnectedServer(ServerSession session, IAudiobookClient client, BookListStore store, SpokenPlaces places, Func<int, string> untitledChapter)
    {
        Session = session;
        Client = client;
        _store = store;
        _places = places;
        _untitledChapter = untitledChapter;
        Key = session.Server.Key;
        HasListing = store.Load() is { } saved && (_listing = saved) is not null;
        _listing ??= BookListing.Empty;
        _byId = _listing.Books.ToDictionary(b => b.Id);
        session.NeedsSignInChanged += () => Changed?.Invoke();
    }

    internal ServerSession Session { get; }

    internal IAudiobookClient Client { get; }

    /// <summary>In its books' ids.</summary>
    public string Key { get; }

    public AudiobookServerKind Kind => Session.Server.Kind;

    public Uri Address => Session.Server.Address;

    public string Username => Session.Server.Username;

    /// <summary>What to call it: the host, with the port when it has one of its own.</summary>
    public string Name => Address.Authority;

    public bool NeedsSignIn => Session.NeedsSignIn;

    /// <summary>The API key may only read, so places stay on this computer.</summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>Whether its books were ever listed, now or in an earlier run.</summary>
    public bool HasListing { get; private set; }

    public BookListing Listing => _listing;

    /// <summary>The list, the sign-in or what the key may do changed. On any thread.</summary>
    public event Action? Changed;

    public BookSummary? Find(string bookId) => _byId.GetValueOrDefault(bookId);

    public string IdOf(string bookId) => SpokenIds.Audiobook(Key, bookId);

    /// <summary>What the player shows as chapters; empty until the book was opened or its page shown.</summary>
    public IReadOnlyList<Chapter> ChaptersOf(string bookId) => _chapters.GetValueOrDefault(bookId) ?? [];

    public Uri PageOf(string bookId) => Client.PageOf(bookId);

    /// <summary>Lists its books again and takes the places it has. Callers share one
    /// run; cancelling stops only the wait.</summary>
    /// <exception cref="AudiobookException"/>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        Task refresh;
        lock (_gate)
            refresh = _refreshing ??= Task.Run(RunRefreshAsync, CancellationToken.None);
        return refresh.WaitAsync(ct);
    }

    private async Task RunRefreshAsync()
    {
        try
        {
            var libraries = await Client.LibrariesAsync(CancellationToken.None).ConfigureAwait(false);
            var books = new Dictionary<string, BookSummary>();
            var held = new List<BookLibrary>();
            foreach (var library in libraries)
            {
                try
                {
                    var found = await Client.BooksAsync(library, CancellationToken.None).ConfigureAwait(false);
                    foreach (var book in found)
                        books.TryAdd(book.Id, book);
                    if (found.Count > 0)
                        held.Add(library);
                }
                catch (AudiobookException ex) when (ex.Problem is AudiobookProblem.Refused or AudiobookProblem.NotFound)
                {
                    // One library taken away meanwhile, or closed to an API key.
                }
            }
            var hidden = _listing.Hidden;
            try
            {
                var places = await Client.PlacesAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (var (bookId, place) in places)
                {
                    if (books.ContainsKey(bookId))
                        _places.Merge(place.ToPlace(IdOf(bookId)));
                }
                hidden = places.Where(p => p.Value.IsHidden).Select(p => p.Key).ToHashSet();
            }
            catch (AudiobookException ex) when (ex.Problem is not (AudiobookProblem.SignInAgain or AudiobookProblem.Off))
            {
                AppLog.Write("audiobooks", $"{Session.Server} didn't give its places: {ex.Message}");
            }

            var listing = new BookListing(held, [.. books.Values], hidden);
            _byId = books;
            _listing = listing;
            HasListing = true;
            try
            {
                _store.Save(listing);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("audiobooks", $"couldn't keep the list of {Session.Server}: {ex.Message}");
            }
        }
        catch (AudiobookException ex)
        {
            AppLog.Write("audiobooks", $"{Session.Server} didn't list its books: {ex.Message}");
            throw;
        }
        finally
        {
            lock (_gate)
                _refreshing = null;
        }
        Changed?.Invoke();
    }

    /// <summary>A book's description, chapters and files, and its place brought up to date.</summary>
    /// <exception cref="AudiobookException"/>
    public async Task<BookDetails> DetailsAsync(string bookId, CancellationToken ct)
    {
        var place = PlaceAsync(bookId, ct);
        var details = await Client.DetailsAsync(bookId, ct).ConfigureAwait(false);
        Remember(bookId, details.Chapters, details.Files);
        await place.ConfigureAwait(false);
        return details;
    }

    /// <summary>Takes the server's place in a book when it is the later one. False when the
    /// server didn't say within <see cref="PlaceLimit"/>, which nothing should wait for.</summary>
    internal async Task<bool> PlaceAsync(string bookId, CancellationToken ct)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(PlaceLimit);
        try
        {
            if (await Client.PlaceAsync(bookId, limited.Token).WaitAsync(limited.Token).ConfigureAwait(false) is { } place)
                _places.Merge(place.ToPlace(IdOf(bookId)));
            return true;
        }
        catch (Exception ex) when (ex is AudiobookException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            AppLog.Write("audiobooks", $"{Session.Server} didn't give a place: {ex.Message}");
            return false;
        }
    }

    /// <summary>Books that started without the server's place, by the time of the place
    /// they started from.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _unconfirmed = new();

    /// <param name="from">When the place it started from was made; null without one.</param>
    /// <param name="isConfirmed">Whether the server said where it has the book.</param>
    internal void Started(string bookId, DateTimeOffset? from, bool isConfirmed)
    {
        if (isConfirmed)
            _unconfirmed.TryRemove(bookId, out _);
        else
            _unconfirmed[bookId] = from ?? DateTimeOffset.MinValue;
    }

    /// <summary>Null when the book started with the server's place known.</summary>
    internal DateTimeOffset? UnconfirmedSince(string bookId) =>
        _unconfirmed.TryGetValue(bookId, out var from) ? from : null;

    internal static readonly TimeSpan PlaceLimit = TimeSpan.FromSeconds(3);

    internal void Remember(string bookId, IReadOnlyList<Chapter> chapters, IReadOnlyList<BookFile> files) =>
        _chapters[bookId] = BookTimeline.Chapters(chapters, files, _untitledChapter);

    internal void SetReadOnly(bool isReadOnly)
    {
        if (IsReadOnly == isReadOnly)
            return;
        IsReadOnly = isReadOnly;
        Changed?.Invoke();
    }
}
