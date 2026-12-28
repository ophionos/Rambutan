using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Converters;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.ViewModels;

/// <summary>A chapter's row. The current one is where the listener is, playing or not.</summary>
public sealed partial class ChapterRowViewModel(int number, Chapter chapter, TimeSpan? length) : ObservableObject
{
    public Chapter Chapter => chapter;
    public int Number => number;
    public string Title => chapter.Title;
    public string Length => length is { } time ? DurationFormat.Clock(time) : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    private bool _isCurrent;

    public string Name => Strings.Format(IsCurrent ? "audiobooks.chapterNameCurrent" : "audiobooks.chapterName",
        ("number", number), ("title", Title), ("length", Length));
}

/// <summary>One book's page, made for each visit.</summary>
public partial class AudiobookPageViewModel : ViewModelBase, IShownPage
{
    private readonly AudiobookActions _actions;
    private readonly AudiobookFeature _feature;
    private readonly string _serverKey;
    private readonly string _bookId;
    private readonly string _id;
    private readonly Action<Action> _post;
    private CancellationTokenSource? _loading;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private bool _isDescriptionOpen;
    [ObservableProperty] private bool _canExpandDescription;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChapters), nameof(ShowsNoChapters))]
    private IReadOnlyList<ChapterRowViewModel> _chapters = [];

    /// <summary>The book itself isn't known: nothing to head the page with.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBook))]
    private LoadError? _loadError;

    /// <summary>The book is known from the list, but its description and chapters didn't come.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNoChapters))]
    private LoadError? _detailsError;

    private BookSummary? _book;
    private bool _isDetailed;

    public AudiobookPageViewModel(AudiobookActions actions, string serverKey, string bookId, Action<Action>? post = null)
    {
        _actions = actions;
        _feature = actions.Feature;
        _serverKey = serverKey;
        _bookId = bookId;
        _id = SpokenIds.Audiobook(serverKey, bookId);
        _post = post ?? (action => Dispatcher.UIThread.Post(action));
        _book = Server?.Find(bookId);
        ListenToBook(_feature, this, _id);
        ListenToPlayback(actions.Coordinator, this);
        WeakListener.Listen(_feature, this, static (f, h) => f.ServersChanged += h, static (f, h) => f.ServersChanged -= h,
            static vm => vm._post(vm.RefreshAll));
    }

    private ConnectedServer? Server => _feature.Servers.Find(_serverKey);

    private SpokenPlace? Place => _feature.Places.Find(_id) is { } place
        ? place.Duration is null ? place with { Duration = _book?.Duration } : place
        : null;

    public string Id => _id;
    public bool HasBook => _book is not null && LoadError is null;
    public string Title => _book?.Title ?? "";
    public string Subtitle => _book?.Subtitle ?? "";
    public string Authors => _book?.AuthorLine ?? "";
    public string Narrators => _book?.Narrators is { Count: > 0 } names ? Strings.Format("audiobooks.narratedBy", ("names", string.Join(", ", names))) : "";
    public string Series => _book?.Series is not { } series ? ""
        : _book.Sequence is { } number ? Strings.Format("audiobooks.series", ("series", series), ("number", number)) : series;

    public string Facts => string.Join(" • ", new[]
    {
        _book?.Duration is { } length ? DurationFormat.Total(length) : null,
        Chapters.Count > 0 ? Strings.Format("audiobooks.chapterCount", ("count", Chapters.Count)) : null,
    }.WhereNotEmpty());

    public string? CoverUrl => _feature.Covers.PathFor(_id) is { } path ? new Uri(path).AbsoluteUri : null;

    public bool IsFinished => Place?.IsFinished ?? _book?.HeardFraction >= 1;
    public bool IsBegun => Place is { IsStarted: true };
    public double Fraction => Place is { IsStarted: true } place ? place.Fraction : 0;

    public string Progress => IsFinished ? Strings.Get("audiobooks.finished")
        : Place is { IsStarted: true } place && place.Remaining is { } left
            ? Strings.Format("audiobooks.progress", ("percent", (int)(place.Fraction * 100)), ("time", DurationFormat.Total(left)))
            : "";

    private bool IsLoadedNow => _actions.IsLoaded(_id);
    public bool IsPlaying => IsLoadedNow && _actions.Coordinator.State is (PlaybackState.Playing or PlaybackState.Buffering);
    public string PlayLabel => Strings.Get(IsPlaying ? "audiobooks.pause" : IsBegun || IsLoadedNow ? "audiobooks.resume" : "common.play");
    public string FinishLabel => Strings.Get(IsFinished ? "audiobooks.markNotFinished" : "audiobooks.markFinished");
    public bool CanStartOver => IsBegun || IsFinished;

    public bool HasChapters => Chapters.Count > 0;
    public bool ShowsNoChapters => _isDetailed && Chapters.Count == 0 && DetailsError is null;

    /// <summary>The server has to be signed in to again before the book plays.</summary>
    public bool NeedsSignIn => Server?.NeedsSignIn == true;
    public string SignInNotice => Server is { } server ? Strings.Format("audiobooks.notice.signIn", ("server", server.Name)) : "";

    /// <summary>Set by the view: opens the connect dialog to sign in again.</summary>
    public Func<ConnectedServer?, Task>? ShowConnect { get; set; }

    private TrackInfo Track => BookTracks.ToTrack(_serverKey, _book!);

    public async Task LoadAsync()
    {
        _loading?.Cancel();
        using var loading = _loading = new CancellationTokenSource();
        IsLoading = true;
        LoadError = null;
        DetailsError = null;
        try
        {
            await _feature.Servers.LoadAsync().WaitAsync(loading.Token);
            _book ??= Server?.Find(_bookId);
            _feature.Covers.Request(_id);
            RefreshAll();
            if (Server is not { } server)
                throw new AudiobookException(AudiobookProblem.NotConnected);
            var details = await server.DetailsAsync(_bookId, loading.Token);
            // The list's own cover tag: it is what the kept cover is named by.
            _book = details.Summary with { CoverTag = _book?.CoverTag ?? details.Summary.CoverTag };
            Description = details.Description;
            CanExpandDescription = details.Description.Length > 320 || details.Description.Count(c => c == '\n') > 3;
            _isDetailed = true;
            ShowChapters(server.ChaptersOf(_bookId));
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            return;
        }
        catch (AudiobookException ex)
        {
            var known = Server?.ChaptersOf(_bookId) ?? [];
            if (known.Count > 0)
                ShowChapters(known);
            var error = new LoadError(
                Strings.Get(_book is null ? "audiobooks.bookFailed" : "audiobooks.detailsFailed"),
                AudiobookText.Describe(ex, Server), ex.Message, ReloadCommand)
            {
                IsOffline = ex.Problem is AudiobookProblem.Unreachable,
            };
            if (_book is null)
                LoadError = error;
            // The sign-in notice says it, with what to do.
            else if (ex.Problem is not AudiobookProblem.SignInAgain)
                DetailsError = error;
        }
        finally
        {
            if (ReferenceEquals(_loading, loading))
            {
                _loading = null;
                IsLoading = false;
            }
        }
        RefreshAll();
    }

    private void ShowChapters(IReadOnlyList<Chapter> chapters)
    {
        var end = _book?.Duration;
        Chapters =
        [
            .. chapters.Select((c, i) => new ChapterRowViewModel(i + 1, c,
                (i + 1 < chapters.Count ? chapters[i + 1].Start : end) is { } next && next > c.Start ? next - c.Start : null)),
        ];
        MarkChapter();
    }

    /// <summary>The page left the screen: what still loads for it stops.</summary>
    public void Hidden() => _loading?.Cancel();

    /// <summary>The page is on screen again; what was cut off when it left loads now.</summary>
    public void Shown()
    {
        if (!_isDetailed && !IsLoading && LoadError is null && DetailsError is null)
            _ = LoadAsync();
    }

    private void MarkChapter()
    {
        var place = Place;
        var current = place is { IsStarted: true } || (place is not null && IsLoadedNow)
            ? Core.Spoken.Chapters.IndexAt([.. Chapters.Select(c => c.Chapter)], place.Position)
            : -1;
        for (var i = 0; i < Chapters.Count; i++)
            Chapters[i].IsCurrent = i == current;
    }

    private void RefreshPlace()
    {
        MarkChapter();
        foreach (var name in (string[])[nameof(Progress), nameof(Fraction), nameof(IsBegun), nameof(IsFinished), nameof(IsPlaying),
                     nameof(PlayLabel), nameof(FinishLabel), nameof(CanStartOver), nameof(CoverUrl)])
        {
            OnPropertyChanged(name);
        }
    }

    private void RefreshAll()
    {
        OnPropertyChanged(string.Empty);
        MarkChapter();
    }

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAsync() => _book is null ? Task.CompletedTask : _actions.PlayAsync(_id, Track);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayChapterAsync(ChapterRowViewModel? row) =>
        _book is null || row is null ? Task.CompletedTask : _actions.PlayFromAsync(_id, Track, row.Chapter.Start);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task StartOverAsync() => _book is null ? Task.CompletedTask : _actions.PlayFromAsync(_id, Track, TimeSpan.Zero);

    [RelayCommand]
    private Task ToggleFinishedAsync() => _actions.MarkAsync(_id, _book?.Duration, !IsFinished);

    [RelayCommand]
    private void PlayNext()
    {
        if (_book is not null)
            _actions.PlayNext(Track);
    }

    [RelayCommand]
    private void AddToQueue()
    {
        if (_book is not null)
            _actions.AddToQueue(Track);
    }

    [RelayCommand]
    private Task OpenOnServerAsync() => Server is { } server ? _actions.OpenOnServerAsync(server, _bookId) : Task.CompletedTask;

    [RelayCommand]
    private void ToggleDescription() => IsDescriptionOpen = !IsDescriptionOpen;

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (ShowConnect is null)
            return;
        await ShowConnect(Server);
        if (!NeedsSignIn)
            await LoadAsync();
    }

    public ConnectAudiobooksViewModel NewConnect(ConnectedServer? again) => new(_feature, again);

    /// <summary>As <see cref="WeakListener"/>, for the one event with the book's id.</summary>
    private static void ListenToBook(AudiobookFeature feature, AudiobookPageViewModel page, string id)
    {
        var weak = new WeakReference<AudiobookPageViewModel>(page);
        feature.BookChanged += OnChanged;

        void OnChanged(string changed)
        {
            if (!weak.TryGetTarget(out var target))
                feature.BookChanged -= OnChanged;
            else if (changed == id)
                target._post(target.RefreshPlace);
        }
    }

    /// <summary>As <see cref="WeakListener"/>, for the player's two events with arguments.</summary>
    private static void ListenToPlayback(PlaybackCoordinator coordinator, AudiobookPageViewModel page)
    {
        var weak = new WeakReference<AudiobookPageViewModel>(page);
        coordinator.StateChanged += OnState;
        coordinator.NowPlayingChanged += OnTrack;

        void OnState(PlaybackState state) => Tell();
        void OnTrack(TrackInfo? track) => Tell();
        void Tell()
        {
            if (weak.TryGetTarget(out var target))
            {
                target._post(target.RefreshPlace);
                return;
            }
            coordinator.StateChanged -= OnState;
            coordinator.NowPlayingChanged -= OnTrack;
        }
    }
}
