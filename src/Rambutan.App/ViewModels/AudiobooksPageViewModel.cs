using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.ViewModels;

/// <summary>A line of the library picker: everything, or one library of one server.</summary>
public sealed record BookLibraryChoice(string? ServerKey, string? LibraryId, string Name)
{
    public override string ToString() => Name;
}

public sealed record BookSortChoice(BookSort Sort, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A server the page has something to say about: it needs a new sign-in,
/// didn't answer, or takes no places.</summary>
public sealed record AudiobookNotice(ConnectedServer Server, string Text, bool AsksSignIn, bool CanRetry);

/// <summary>The Audiobooks root page: one for the app's lifetime.</summary>
public partial class AudiobooksPageViewModel : ViewModelBase
{
    private readonly AudiobookActions _actions;
    private readonly AudiobookFeature _feature;
    private readonly Action<Action> _post;
    private readonly Dictionary<string, BookCardViewModel> _cards = [];
    private readonly Dictionary<string, AudiobookException> _failures = [];
    private readonly HashSet<ConnectedServer> _watched = [];
    private int _refreshing;
    private bool _isArranging;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsConnect), nameof(ShowsBooks), nameof(ShowsSkeleton))]
    private bool _isLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsConnect), nameof(ShowsBooks), nameof(ShowsSkeleton))]
    private bool _hasServers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSkeleton), nameof(ShowsEmpty), nameof(ShowsNoMatch), nameof(LoadError), nameof(Notices))]
    private bool _isRefreshing;

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private BookSortChoice _sort;
    [ObservableProperty] private BookLibraryChoice? _library;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLibraries))]
    private IReadOnlyList<BookLibraryChoice> _libraries = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEmpty), nameof(ShowsNoMatch), nameof(ShowsSkeleton), nameof(CountText))]
    private IReadOnlyList<BookCardViewModel> _books = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsContinue))]
    private IReadOnlyList<BookCardViewModel> _continue = [];

    public AudiobooksPageViewModel(AudiobookActions actions, Action<Action>? post = null)
    {
        _actions = actions;
        _feature = actions.Feature;
        _post = post ?? (action => Dispatcher.UIThread.Post(action));
        Sorts =
        [
            new(BookSort.RecentlyAdded, Strings.Get("audiobooks.sort.added")),
            new(BookSort.Title, Strings.Get("audiobooks.sort.title")),
            new(BookSort.Author, Strings.Get("audiobooks.sort.author")),
            new(BookSort.RecentlyPlayed, Strings.Get("audiobooks.sort.played")),
        ];
        _sort = Sorts[0];
        _feature.ServersChanged += () => _post(() => _ = OnServersChangedAsync());
        _feature.BookChanged += id => _post(() => OnBookChanged(id));
    }

    public IReadOnlyList<BookSortChoice> Sorts { get; }

    /// <summary>Set by the view: opens the connect dialog, for a new server or to sign in
    /// to this one again.</summary>
    public Func<ConnectedServer?, Task>? ShowConnect { get; set; }

    public bool ShowsConnect => IsLoaded && !HasServers;
    public bool ShowsBooks => IsLoaded && HasServers;
    public bool ShowsLibraries => Libraries.Count > 2;
    public bool ShowsContinue => Continue.Count > 0;

    private bool HasAnyListing => _feature.Servers.All.Any(s => s.HasListing);

    public bool ShowsSkeleton => !IsLoaded || (HasServers && IsRefreshing && !HasAnyListing);
    public bool ShowsEmpty => ShowsBooks && !IsRefreshing && HasAnyListing && Books.Count == 0 && Query.Trim().Length == 0;
    public bool ShowsNoMatch => ShowsBooks && HasAnyListing && Books.Count == 0 && Query.Trim().Length > 0;

    public string NoMatchText => Strings.Format("audiobooks.noMatch", ("query", Query.Trim()));

    public string BooksHeading => Strings.Get(string.IsNullOrWhiteSpace(Query) ? "audiobooks.all" : "audiobooks.results");

    /// <summary>How many the filter leaves, which a screen reader hears after a search.</summary>
    public string CountText => Strings.Format("audiobooks.count", ("count", Books.Count));

    /// <summary>Nothing could be listed, now or before.</summary>
    public LoadError? LoadError =>
        !ShowsBooks || IsRefreshing || HasAnyListing || _failures.Values.FirstOrDefault() is not { } error
            ? null
            : new LoadError(
                Strings.Get("audiobooks.loadFailed"),
                AudiobookText.Describe(error, _feature.Servers.Find(_failures.First().Key)),
                error.Message, RefreshCommand);

    public IReadOnlyList<AudiobookNotice> Notices =>
    [
        .. _feature.Servers.All.Select(NoticeOf).OfType<AudiobookNotice>(),
    ];

    private AudiobookNotice? NoticeOf(ConnectedServer server)
    {
        if (server.NeedsSignIn)
            return new(server, Strings.Format("audiobooks.notice.signIn", ("server", server.Name)), AsksSignIn: true, CanRetry: false);
        // With no list at all the page says it whole, in the list's place.
        if (_failures.GetValueOrDefault(server.Key) is { } error && !IsRefreshing && HasAnyListing)
        {
            return new(server, Strings.Format("audiobooks.notice.kept", ("problem", AudiobookText.Describe(error, server))),
                AsksSignIn: false, CanRetry: true);
        }
        return server.IsReadOnly
            ? new(server, Strings.Format("audiobooks.notice.readOnly", ("server", server.Name)), AsksSignIn: false, CanRetry: false)
            : null;
    }

    /// <summary>The page came on screen.</summary>
    public void Shown() => _ = ShownAsync();

    private async Task ShownAsync()
    {
        await _feature.Servers.LoadAsync();
        await OnServersChangedAsync();
        _ = _feature.ResumeAsync();
    }

    private async Task OnServersChangedAsync()
    {
        if (!_feature.Servers.IsLoaded)
            return;
        var servers = _feature.Servers.All;
        var fresh = !IsLoaded || servers.Any(s => !_watched.Contains(s));
        foreach (var server in servers)
        {
            if (_watched.Add(server))
                server.Changed += () => _post(OnListingChanged);
        }
        _watched.RemoveWhere(s => !servers.Contains(s));
        foreach (var gone in _failures.Keys.Where(k => servers.All(s => s.Key != k)).ToArray())
            _failures.Remove(gone);
        HasServers = servers.Count > 0;
        IsLoaded = true;
        OnListingChanged();
        if (fresh || _refreshing == 0)
            await RefreshAsync();
    }

    private void OnListingChanged()
    {
        var servers = _feature.Servers.All;
        var several = servers.Count > 1;
        var libraries = servers.SelectMany(s => s.Listing.Libraries.Select(l => new BookLibraryChoice(
            s.Key, l.Id, several ? $"{l.Name} ({s.Name})" : l.Name))).ToList();
        libraries.Insert(0, new BookLibraryChoice(null, null, Strings.Get("audiobooks.allLibraries")));
        // Only when it differs: a new list makes the picker drop its choice.
        if (!libraries.SequenceEqual(Libraries))
        {
            var chosen = Library;
            Libraries = libraries;
            Library = libraries.FirstOrDefault(l => l.ServerKey == chosen?.ServerKey && l.LibraryId == chosen?.LibraryId) ?? libraries[0];
        }
        Arrange();
        OnPropertyChanged(nameof(Notices));
        OnPropertyChanged(nameof(LoadError));
        OnPropertyChanged(nameof(ShowsSkeleton));
    }

    partial void OnQueryChanged(string value)
    {
        Arrange();
        OnPropertyChanged(nameof(NoMatchText));
        OnPropertyChanged(nameof(BooksHeading));
    }

    partial void OnSortChanged(BookSortChoice value) => Arrange();

    partial void OnLibraryChanged(BookLibraryChoice? value) => Arrange();

    private void Arrange()
    {
        if (_isArranging)
            return;
        _isArranging = true;
        try
        {
            var found = new List<(BookSummary Book, ConnectedServer Server)>();
            foreach (var server in _feature.Servers.All)
            {
                if (Library is { ServerKey: { } key } && key != server.Key)
                    continue;
                found.AddRange(server.Listing.Books
                    .Where(b => Library?.LibraryId is not { } library || b.LibraryId == library)
                    .Select(b => (b, server)));
            }
            var serverOf = new Dictionary<BookSummary, ConnectedServer>(ReferenceEqualityComparer.Instance);
            foreach (var (book, server) in found)
                serverOf[book] = server;
            SpokenPlace? PlaceOf(BookSummary book) => _feature.Places.Find(serverOf[book].IdOf(book.Id));

            var books = BookList.Arrange(serverOf.Keys, Query, (Sort ?? Sorts[0]).Sort, PlaceOf)
                .Select(b => CardFor(serverOf[b], b)).ToList();
            if (!books.SequenceEqual(Books))
                Books = books;
            // A search is over everything; the shelf above it would only push the answer down.
            IReadOnlyList<BookCardViewModel> begun = Query.Trim().Length > 0
                ? []
                :
                [
                    .. BookList.Continue(serverOf.Keys.Where(b => !serverOf[b].Listing.Hidden.Contains(b.Id)), new HashSet<string>(), PlaceOf)
                        .Take(12).Select(b => CardFor(serverOf[b], b)),
                ];
            if (!begun.SequenceEqual(Continue))
                Continue = begun;
            foreach (var card in begun)
                card.Refresh();
            OnPropertyChanged(nameof(ShowsEmpty));
            OnPropertyChanged(nameof(ShowsNoMatch));
        }
        finally
        {
            _isArranging = false;
        }
    }

    /// <summary>The same card for the same book, so a refresh that changed nothing
    /// leaves the grid, its scroll place and the focus as they were.</summary>
    private BookCardViewModel CardFor(ConnectedServer server, BookSummary book)
    {
        var id = server.IdOf(book.Id);
        if (_cards.TryGetValue(id, out var card) && ReferenceEquals(card.Server, server) && Same(card.Book, book))
            return card;
        return _cards[id] = new BookCardViewModel(_actions, server, book);

        static bool Same(BookSummary a, BookSummary b) =>
            ReferenceEquals(a, b) ||
            (a.Authors.SequenceEqual(b.Authors) && a.Narrators.SequenceEqual(b.Narrators) &&
             a with { Authors = b.Authors, Narrators = b.Narrators } == b);
    }

    private void OnBookChanged(string id)
    {
        if (!_cards.TryGetValue(id, out var card))
            return;
        card.Refresh();
        var isBegun = _feature.Places.Find(id) is { IsStarted: true };
        if (isBegun != Continue.Contains(card) && Query.Trim().Length == 0)
            Arrange();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshAsync()
    {
        _refreshing++;
        IsRefreshing = true;
        try
        {
            await Task.WhenAll(_feature.Servers.All.Where(s => !s.NeedsSignIn).Select(RefreshAsync));
        }
        finally
        {
            IsRefreshing = --_refreshing > 0;
        }
        OnListingChanged();
    }

    private async Task RefreshAsync(ConnectedServer server)
    {
        try
        {
            await server.RefreshAsync();
            _failures.Remove(server.Key);
        }
        catch (AudiobookException ex)
        {
            // Asking to sign in again says it already.
            if (ex.Problem is AudiobookProblem.SignInAgain or AudiobookProblem.Off)
                _failures.Remove(server.Key);
            else
                _failures[server.Key] = ex;
        }
        catch (Exception ex)
        {
            AppLog.Write("audiobooks", $"listing failed: {ex}");
            _failures[server.Key] = new AudiobookException(AudiobookProblem.BadAnswer, inner: ex);
        }
    }

    [RelayCommand]
    private Task ConnectAsync() => ShowConnect?.Invoke(null) ?? Task.CompletedTask;

    [RelayCommand]
    private Task SignInAsync(ConnectedServer server) => ShowConnect?.Invoke(server) ?? Task.CompletedTask;

    [RelayCommand]
    private void ClearQuery() => Query = "";

    [RelayCommand]
    private void Open(BookCardViewModel card) => _actions.OpenPage?.Invoke(card.Server.Key, card.Book.Id);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAsync(BookCardViewModel card) => _actions.PlayAsync(card.Id, card.Track);

    /// <summary>The dialog for <see cref="ShowConnect"/>.</summary>
    public ConnectAudiobooksViewModel NewConnect(ConnectedServer? again) => new(_feature, again);
}
