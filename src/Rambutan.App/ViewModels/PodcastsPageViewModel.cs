using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Controls;
using Rambutan.App.Localization;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.IO;
using Rambutan.Core.Podcasts;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.ViewModels;

/// <summary>A followed show, or one the directory found, as a card.</summary>
public sealed partial class PodcastCardItem : ObservableObject, IHasAccessibleName
{
    /// <summary>Null for the directory's.</summary>
    public string? Key { get; init; }
    public required string FeedUrl { get; init; }
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public string? ArtworkUrl { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewText), nameof(HasNew), nameof(AccessibleName))]
    private int _newCount;

    /// <summary>Its last refresh failed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private string? _failure;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FollowTip), nameof(CanFollow))]
    private bool _isFollowed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFollow))]
    private bool _isBusy;

    public bool IsResult => Key is null;
    public bool HasNew => NewCount > 0;
    public string NewText => Strings.Format("podcasts.card.new", ("count", NewCount));
    public bool CanFollow => !IsBusy && !IsFollowed;
    public string FollowTip => Strings.Get(IsFollowed ? "podcasts.show.following" : "podcasts.show.follow");

    public string AccessibleName =>
        string.Join(", ", new[] { Title, Subtitle, HasNew ? NewText : null, Failure }.Where(p => !string.IsNullOrEmpty(p)));

    /// <summary>Whether it draws as <paramref name="other"/> does, but for what changes in place.</summary>
    public bool IsSameCard(PodcastCardItem other) =>
        (Key, FeedUrl, Title, Subtitle, ArtworkUrl) == (other.Key, other.FeedUrl, other.Title, other.Subtitle, other.ArtworkUrl);
}

/// <summary>
/// The Podcasts root page: one for the app's lifetime. What the user follows, or in its
/// place what the directory found for what they typed. It asks the feeds when it is
/// opened, and the directory only for a search.
/// </summary>
public sealed partial class PodcastsPageViewModel : ViewModelBase, IShownPage
{
    private const int FewInProgress = 3;
    // Few at first: the shows come after them.
    private const int FewLatest = 5;
    private const int LatestStep = 10;

    private readonly PodcastActionsViewModel _actions;
    private CancellationTokenSource? _searching;
    private CancellationTokenSource? _importing;
    private int _latestCount = FewLatest;
    private bool _isShown;
    private DateOnly _day;

    public PodcastsPageViewModel(PodcastActionsViewModel actions)
    {
        _actions = actions;
        actions.WhenChanged(this, static (vm, ids) => vm.OnChanged(ids));
        Strings.WhenChanged(this, static vm => vm.Rebuild());
    }

    public PodcastActionsViewModel Actions => _actions;
    private PodcastLibrary Library => _actions.Library;

    public void Shown()
    {
        _isShown = true;
        _ = LoadAsync();
    }

    public void Hidden() => _isShown = false;

    private async Task LoadAsync()
    {
        IsLoading = !Library.Loaded.IsCompleted;
        await Library.Loaded;
        IsLoading = false;
        Rebuild();
        await Library.RefreshOldAsync();
    }

    private void OnChanged(IReadOnlySet<string>? ids)
    {
        // The next visit builds it anew.
        if (!_isShown)
            return;
        // A new day words the dates anew.
        if (ids is null || _day != DateOnly.FromDateTime(DateTime.Now))
        {
            Rebuild();
            return;
        }
        foreach (var row in Continue.Concat(Latest).Where(r => ids.Contains(r.Id)))
            row.Refresh();
        UpdateContinue();
        UpdateCards();
    }

    // ---- What is followed ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(ShowsLibrary))]
    private bool _isLoading;

    [ObservableProperty] private bool _isRefreshing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContinue))]
    private IReadOnlyList<EpisodeRow> _continue = [];

    /// <summary>More are in progress than show.</summary>
    [ObservableProperty] private bool _hasMoreContinue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatest))]
    private IReadOnlyList<EpisodeRow> _latest = [];

    [ObservableProperty] private bool _hasMoreLatest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasShows))]
    private IReadOnlyList<PodcastCardItem> _shows = [];

    /// <summary>Which shows couldn't be refreshed; their kept episodes stay.</summary>
    [ObservableProperty] private string? _refreshFailure;

    public bool HasContinue => Continue.Count > 0;
    public bool HasLatest => Latest.Count > 0;
    public bool HasShows => Shows.Count > 0;
    public bool IsEmpty => !IsLoading && !HasShows && !HasContinue && !IsSearchOpen;
    public bool ShowsLibrary => !IsLoading && !IsSearchOpen;

    /// <summary>Why nothing can be followed or left; null when it can.</summary>
    public string? ReadOnlyNote => Library.CanChange ? null : Strings.Get("podcasts.readOnly");

    private bool _showsAllContinue;

    private void Rebuild()
    {
        _day = DateOnly.FromDateTime(DateTime.Now);
        IsRefreshing = Library.IsRefreshing;
        var latest = Library.Latest(_latestCount + 1);
        HasMoreLatest = latest.Count > _latestCount;
        Latest = Reuse(Latest, latest.Take(_latestCount));
        UpdateContinue();
        UpdateCards();
        var failed = Library.Shows.Where(s => s.Failure is not null).ToList();
        RefreshFailure = failed.Count switch
        {
            0 => null,
            1 => Strings.Format("podcasts.refreshFailed.one",
                ("title", failed[0].Podcast.Title), ("reason", PodcastTexts.Failure(failed[0].Failure!.Value))),
            _ when failed.All(s => s.Failure is PodcastFailure.Unreachable) =>
                Strings.Format("podcasts.refreshFailed.unreachable", ("count", failed.Count)),
            _ => Strings.Format("podcasts.refreshFailed.several", ("count", failed.Count)),
        };
        foreach (var card in Results)
            card.IsFollowed = Library.FindByFeed(card.FeedUrl) is not null;
        OnPropertyChanged(nameof(ReadOnlyNote));
        ImportCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void UpdateContinue()
    {
        var begun = Library.InProgress();
        HasMoreContinue = !_showsAllContinue && begun.Count > FewInProgress;
        Continue = Reuse(Continue, _showsAllContinue ? begun : begun.Take(FewInProgress));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void UpdateCards()
    {
        var shows = Library.Shows.OrderBy(s => s.Podcast.Title, StringComparer.Create(Strings.Culture, ignoreCase: true));
        var cards = shows.Select(s => new PodcastCardItem
        {
            Key = s.Podcast.Key,
            FeedUrl = s.Podcast.FeedUrl,
            Title = s.Podcast.Title,
            Subtitle = s.Podcast.Author,
            ArtworkUrl = s.Podcast.ArtworkUrl,
            NewCount = Library.NewCount(s),
            Failure = s.Failure is { } failure ? PodcastTexts.Failure(failure) : null,
        }).ToList();
        if (cards.Count == Shows.Count && cards.Zip(Shows).All(p => p.First.IsSameCard(p.Second)))
        {
            foreach (var (now, card) in cards.Zip(Shows))
                (card.NewCount, card.Failure) = (now.NewCount, now.Failure);
        }
        else
        {
            Shows = cards;
        }
    }

    // The rows stay the same objects, and the list too when nothing moved, so the
    // focus stays where it is.
    private IReadOnlyList<EpisodeRow> Reuse(IReadOnlyList<EpisodeRow> old, IEnumerable<ShowEpisode> now)
    {
        var known = old.ToDictionary(r => r.Id);
        var rows = now.Select(item =>
        {
            if (!known.TryGetValue(item.Id, out var row) || row.Title != item.Episode.Title && item.Episode.Title.Length > 0)
                return new EpisodeRow(item, _actions, namesShow: true);
            row.Take(item);
            return row;
        }).ToList();
        return rows.SequenceEqual(old) ? old : rows;
    }

    [RelayCommand]
    private void ShowAllContinue()
    {
        _showsAllContinue = true;
        UpdateContinue();
    }

    [RelayCommand]
    private void ShowMoreLatest()
    {
        _latestCount += LatestStep;
        Rebuild();
    }

    [RelayCommand(CanExecute = nameof(HasShows))]
    private Task RefreshAsync() => Library.RefreshAllAsync();

    [RelayCommand]
    private void OpenCard(PodcastCardItem? card)
    {
        if (card is not null)
            _actions.OpenShow(card.FeedUrl, card.Title, card.ArtworkUrl);
    }

    // ---- Search ----

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private bool _isSearching;

    /// <summary>The results are in place of what is followed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(ShowsLibrary))]
    private bool _isSearchOpen;

    [ObservableProperty] private string _resultsTitle = "";
    [ObservableProperty] private IReadOnlyList<PodcastCardItem> _results = [];
    [ObservableProperty] private bool _hasNoResults;
    [ObservableProperty] private LoadError? _searchError;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SearchAsync()
    {
        switch (PodcastQuery.Parse(Query))
        {
            case null:
                CloseSearch();
                return;
            case PodcastQuery.Feed feed:
                CloseSearch();
                _actions.OpenShow(feed.Url);
                return;
            case PodcastQuery.AppleShow apple:
                await FindAsync(Query.Trim(), async ct =>
                    await _actions.Directory.LookUpAsync(apple.Id, ct) is { } show ? [show] : [], opensOnly: true);
                return;
            case PodcastQuery.Search words:
                await FindAsync(words.Term, ct => _actions.Directory.SearchAsync(words.Term, ct), opensOnly: false);
                return;
        }
    }

    private async Task FindAsync(string asked, Func<CancellationToken, Task<IReadOnlyList<DirectoryShow>>> ask, bool opensOnly)
    {
        _searching?.Cancel();
        var searching = _searching = new CancellationTokenSource();
        Results = [];
        HasNoResults = false;
        SearchError = null;
        ResultsTitle = opensOnly ? Strings.Get("podcasts.search.appleLink") : Strings.Format("podcasts.search.results", ("query", asked));
        IsSearching = IsSearchOpen = true;
        try
        {
            var found = await ask(searching.Token);
            if (_searching != searching)
                return;
            if (opensOnly && found.Count == 1)
            {
                CloseSearch();
                _actions.OpenShow(found[0].FeedUrl, found[0].Title, found[0].ArtworkUrl);
                return;
            }
            Results =
            [
                .. found.Select(s => new PodcastCardItem
                {
                    FeedUrl = s.FeedUrl,
                    Title = s.Title,
                    Subtitle = s.Author,
                    ArtworkUrl = s.ArtworkUrl,
                    IsFollowed = Library.FindByFeed(s.FeedUrl) is not null,
                }),
            ];
            HasNoResults = found.Count == 0;
        }
        catch (OperationCanceledException)
        {
        }
        catch (PodcastException ex)
        {
            AppLog.Write("podcasts", $"a search failed: {ex.Message}");
            if (_searching == searching)
                SearchError = PodcastTexts.Error("podcasts.search.failed", ex, SearchCommand,
                    ex.Failure is PodcastFailure.Unreachable ? "podcasts.search.unreachable" : "podcasts.search.badAnswer");
        }
        finally
        {
            if (_searching == searching)
                IsSearching = false;
        }
    }

    [RelayCommand]
    private void CloseSearch()
    {
        _searching?.Cancel();
        _searching = null;
        IsSearching = IsSearchOpen = HasNoResults = false;
        SearchError = null;
        Results = [];
        Query = "";
        Rebuild();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task FollowAsync(PodcastCardItem? card)
    {
        if (card is not { CanFollow: true })
            return;
        card.IsBusy = true;
        try
        {
            card.IsFollowed = await _actions.FollowAsync(card.FeedUrl);
        }
        finally
        {
            card.IsBusy = false;
        }
    }

    // ---- OPML ----

    /// <summary>Opens a file for reading; null when the user picks none. Set by the view.</summary>
    public Func<Task<Stream?>>? PickImportFile { get; set; }

    /// <summary>Opens a file for writing, named as suggested; null when the user picks none.</summary>
    public Func<string, Task<Stream?>>? PickExportFile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsImport))]
    private bool _isImporting;

    [ObservableProperty] private double _importProgress;

    /// <summary>Where the import is, then what it did.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsImport))]
    private string? _importStatus;

    /// <summary>One line for each show that couldn't be followed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportFailures))]
    private IReadOnlyList<string> _importFailures = [];

    private IReadOnlyList<OpmlFeed> _failedFeeds = [];

    public bool ShowsImport => IsImporting || ImportStatus is not null;
    public bool HasImportFailures => ImportFailures.Count > 0;

    private bool CanImport() => Library.CanChange;

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        if (PickImportFile is null)
            return;
        IReadOnlyList<OpmlFeed> feeds;
        try
        {
            await using var file = await PickImportFile();
            if (file is null)
                return;
            var bytes = await BoundedRead.ReadAllAsync(file, Opml.MaxBytes, CancellationToken.None);
            feeds = await Task.Run(() => Opml.Read(bytes));
        }
        catch (Exception ex) when (ex is PodcastException or IOException or UnauthorizedAccessException or InputTooLargeException)
        {
            AppLog.Write("podcasts", $"couldn't read an imported list: {ex.Message}");
            _actions.Toasts.Show(Strings.Get(ex is IOException or UnauthorizedAccessException
                ? "podcasts.import.unreadable" : "podcasts.import.notOpml"), ToastKind.Error);
            return;
        }
        if (feeds.Count == 0)
        {
            _actions.Toasts.Show(Strings.Get("podcasts.import.nothing"));
            return;
        }
        await ImportAsync(feeds);
    }

    [RelayCommand]
    private Task RetryImport() => ImportAsync(_failedFeeds);

    private async Task ImportAsync(IReadOnlyList<OpmlFeed> feeds)
    {
        if (IsImporting || feeds.Count == 0)
            return;
        CloseSearch();
        using var importing = _importing = new CancellationTokenSource();
        ImportFailures = [];
        _failedFeeds = [];
        ImportProgress = 0;
        ImportStatus = Strings.Format("podcasts.import.progress", ("done", 0), ("count", feeds.Count));
        IsImporting = true;
        try
        {
            var progress = new Progress<int>(done =>
            {
                // It comes later than the end, now and then.
                if (!IsImporting || _importing != importing)
                    return;
                ImportProgress = 100.0 * done / feeds.Count;
                ImportStatus = Strings.Format("podcasts.import.progress", ("done", done), ("count", feeds.Count));
            });
            var result = await Library.ImportAsync(feeds, ((IProgress<int>)progress).Report, importing.Token);
            _failedFeeds = [.. result.Failed.Select(f => f.Feed)];
            ImportFailures =
            [
                .. result.Failed.Select(f => Strings.Format("podcasts.import.failure",
                    ("title", f.Feed.Title ?? new Uri(f.Feed.Url).Host), ("reason", PodcastTexts.Failure(f.Failure)))),
            ];
            ImportStatus = string.Join(' ', new[]
            {
                Strings.Format("podcasts.import.followed", ("count", result.Followed)),
                result.Already > 0 ? Strings.Format("podcasts.import.already", ("count", result.Already)) : null,
                result.Failed.Count > 0 ? Strings.Format("podcasts.import.failed", ("count", result.Failed.Count)) : null,
            }.OfType<string>());
        }
        catch (OperationCanceledException)
        {
            ImportStatus = Strings.Get("podcasts.import.stopped");
        }
        catch (PodcastsReadOnlyException)
        {
            ImportStatus = Strings.Get("podcasts.readOnly");
        }
        finally
        {
            _importing = null;
            IsImporting = false;
        }
    }

    [RelayCommand]
    private void StopImport() => _importing?.Cancel();

    [RelayCommand]
    private void DismissImport()
    {
        ImportStatus = null;
        ImportFailures = [];
        _failedFeeds = [];
    }

    [RelayCommand(CanExecute = nameof(HasShows))]
    private async Task ExportAsync()
    {
        if (PickExportFile is null)
            return;
        try
        {
            await using var file = await PickExportFile("rambutan-podcasts.opml");
            if (file is null)
                return;
            var shows = Library.Shows.Count;
            await file.WriteAsync(Library.Export(Strings.Get("podcasts.export.title")));
            await file.FlushAsync();
            _actions.Toasts.Show(Strings.Format("podcasts.export.done", ("count", shows)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("podcasts", $"couldn't write the exported list: {ex.Message}");
            _actions.Toasts.Show(Strings.Get("podcasts.export.failed"), ToastKind.Error);
        }
    }

    /// <summary>Podcasts were turned off: nothing it asked for goes on.</summary>
    public void Leave()
    {
        _isShown = false;
        _importing?.Cancel();
        if (IsSearchOpen)
            CloseSearch();
    }
}
