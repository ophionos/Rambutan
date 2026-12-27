using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Converters;
using Rambutan.Core.Catalog;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Downloads;
using Rambutan.Core.Lists;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Sidebar;
using Rambutan.App.Localization;

namespace Rambutan.App.ViewModels;

public partial class PlaylistPageViewModel : ViewModelBase, ITrackMenuHost, IPinnablePage
{
    private readonly ICatalog _catalog;
    private readonly PlaybackCoordinator _coordinator;
    private readonly NavigationService _navigation;
    private readonly TrackActionsViewModel _actions;
    private readonly string _playlistId;
    private ContinuationToken? _continuation;
    private string? _subtitleInfo;

    [ObservableProperty] private string _title = "";
    /// <summary>Who made the playlist, ahead of <see cref="Details"/>: a link when it
    /// carries a channel. Null for a collaborative playlist, and when the subtitle
    /// already names the owner.</summary>
    [ObservableProperty] private ArtistRef? _owner;
    /// <summary>"Playlist • 2026".</summary>
    [ObservableProperty] private string _details = "";
    /// <summary>"101 songs • 7+ hours": the header's own total when it gives one,
    /// since the rows loaded so far may be only the first page.</summary>
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string? _thumbnailUrl;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy))] private bool _isLoading = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBusy))] private bool _isCopying;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private LoadError? _loadError;

    /// <summary>The page is the copy kept with the downloads, because the catalog
    /// couldn't be reached; null on a live page. A copy is never editable.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeptNotice))]
    private DateTimeOffset? _keptAt;

    /// <summary>"Offline copy from …": says the page may be out of date and that
    /// songs not downloaded won't play.</summary>
    public string? KeptNotice => KeptAt is { } at ? Strings.Format("page.keptCopy", ("date", at.ToLocalTime().ToString("d"))) : null;

    /// <summary>The account owns this playlist, so it can be renamed or deleted and
    /// its rows removed or dragged into a new order. Other playlists' rows carry
    /// setVideoIds too, so those don't tell; signed out, nothing is editable.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DragReorderCommand), nameof(ListHelp))]
    [NotifyCanExecuteChangedFor(nameof(RenameCommand), nameof(DeleteCommand), nameof(RemoveTrackCommand))]
    private bool _isEditable;

    /// <summary>The rows loaded, in the playlist's order. The list shows, and
    /// plays, <see cref="Find"/>'s <c>Shown</c>; what acts on the whole playlist
    /// (Download all, the copy, the edits) goes by these.</summary>
    public ObservableCollection<TrackInfo> Tracks { get; } = [];

    /// <summary>The page's filter and sort. Either loads the pages not loaded yet.</summary>
    public ListFinder<TrackInfo> Find { get; }

    /// <summary>What a playlist's songs can be sorted by.</summary>
    internal static readonly ListSort[] SongSorts =
        [ListSort.Default, ListSort.Title, ListSort.Artist, ListSort.Album, ListSort.Duration];

    internal static ListKeys KeysOf(TrackInfo track) =>
        new(track.Title, track.ArtistDisplay, track.Album, track.Duration);

    /// <summary>The pane has room for a column beside the rows (the view says
    /// so, from <see cref="Rambutan.Core.Layout.SideColumnFit"/>). The related
    /// playlists are asked for only once it has.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSideColumn))]
    private bool _hasSideRoom;

    /// <summary>YouTube Music's related playlists; null until they arrive, and
    /// when it has none, the request failed or the page is a kept copy.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSideColumn))]
    private Shelf? _related;

    public bool ShowsSideColumn => HasSideRoom && Related is not null;

    private ContinuationToken? _relatedContinuation;
    private bool _relatedAsked;

    /// <summary>Counts the loads, so an answer for a page since reloaded is dropped.</summary>
    private int _load;

    partial void OnHasSideRoomChanged(bool value)
    {
        if (value)
            _ = LoadRelatedAsync();
    }

    /// <summary>Asks once per load for the related playlists. A failure leaves
    /// the page without them and says nothing: they are an extra.</summary>
    private async Task LoadRelatedAsync()
    {
        if (_relatedAsked || !HasSideRoom || _relatedContinuation is not { } token)
            return;
        _relatedAsked = true;
        var load = _load;
        try
        {
            var page = await _catalog.GetPlaylistContinuationAsync(_playlistId, token);
            if (load != _load)
                return;
            Related = page.Related;
            // A playlist whose tracks have no next page pages with this token
            // too: the answer is that page, so it isn't asked for again.
            if (token == _continuation && !IsLoadingMore)
            {
                _continuation = page.Continuation;
                HasMore = _continuation is not null;
                foreach (var track in page.Tracks)
                    Tracks.Add(track);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("playlist", $"couldn't load the related playlists of {_playlistId}: {ex.Message}");
        }
    }

    [RelayCommand]
    private Task OpenEntryAsync(CatalogEntry entry) => _navigation.OpenEntryAsync(entry);

    [RelayCommand]
    private Task PlayEntryAsync(CatalogEntry entry) => _navigation.PlayEntryAsync(entry);

    /// <summary>What the list hands to Controls/DragReorder: null on a playlist that
    /// can't be reordered, or whose rows show filtered or sorted, so a row never
    /// looks draggable and then refuses the drop.</summary>
    public IAsyncRelayCommand<ReorderRequest>? DragReorderCommand => IsEditable && !Find.IsActive ? ReorderCommand : null;

    /// <summary>The list's screen-reader help, which names the move keys only where they work.</summary>
    public string? ListHelp => HelpFor(IsEditable, Find);

    internal static string? HelpFor(bool editable, ListFinder find) =>
        !editable ? null : Strings.Get(find.IsActive ? "playlist.listHelpArranged" : "playlist.listHelp");

    public PlaylistPageViewModel(
        ICatalog catalog, PlaybackCoordinator coordinator,
        NavigationService navigation, TrackActionsViewModel actions, string playlistId)
    {
        _catalog = catalog;
        _coordinator = coordinator;
        _navigation = navigation;
        _actions = actions;
        _playlistId = playlistId;
        Find = new ListFinder<TrackInfo>(Tracks, KeysOf, SongSorts, () => HasMore, LoadRestAsync);
        Find.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ListFinder.IsActive))
                return;
            OnPropertyChanged(nameof(DragReorderCommand));
            OnPropertyChanged(nameof(ListHelp));
        };
    }

    /// <summary>The page is on screen (again): a filter left with pages still to
    /// load goes on loading them.</summary>
    public void OnShown() => Find.Resume();

    /// <summary>Another page took the screen: no more pages load for the filter.</summary>
    public void OnHidden() => Find.Suspend();

    public PinKind PinKind => PinKind.Playlist;
    public string PinId => CollectionActionsViewModel.PlaylistPinId(_playlistId);

    private SidebarPinToggle? _pin;

    /// <summary>The header's Pin entry; null where pins aren't composed.</summary>
    public SidebarPinToggle? Pin =>
        _pin ??= _navigation?.Collections is { Pins: not null } collections
            ? new SidebarPinToggle(collections, PinKind.Playlist, PinId, () => Title, () => ThumbnailUrl)
            : null;

    public async Task LoadAsync()
    {
        IsLoading = true;
        LoadError = null;
        _load++;
        try
        {
            var playlist = await _catalog.GetPlaylistAsync(_playlistId);
            // A retry from a kept copy loads over it.
            Tracks.Clear();
            Related = null;
            // The copy kept with the downloads has no related playlists.
            _relatedContinuation = playlist.KeptAt is null ? playlist.RelatedContinuation : null;
            _relatedAsked = false;
            KeptAt = playlist.KeptAt;
            _subtitleInfo = playlist.SubtitleInfo;
            Title = playlist.Title;
            Details = playlist.SubtitleInfo ?? "";
            Owner = OwnerOf(playlist);
            ThumbnailUrl = playlist.ThumbnailUrl;
            IsEditable = playlist.IsEditable;
            _continuation = playlist.Continuation;
            HasMore = _continuation is not null;
            foreach (var track in playlist.Tracks)
                Tracks.Add(track);
            Summary = string.IsNullOrEmpty(playlist.SecondSubtitle)
                ? DurationFormat.Summary(Tracks)
                : playlist.SecondSubtitle;
            Pin?.Refresh();
            Find.Continue();
            // After the tracks are on the page: the column is an extra.
            _ = LoadRelatedAsync();
        }
        catch (Exception ex)
        {
            LoadError = LoadError.From(ex, LoadSubject.Playlist, ReloadCommand);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>The header's owner, unless the subtitle already has it as one of
    /// its parts (older headers put it there: "Playlist • Name • 2024").</summary>
    internal static ArtistRef? OwnerOf(PlaylistPage playlist) =>
        playlist.Author is { Name.Length: > 0 } author &&
        !(playlist.SubtitleInfo ?? "").Split(" • ").Contains(author.Name)
            ? author
            : null;

    /// <summary>Continuation-driven paging; the view calls this near scroll end.</summary>
    [RelayCommand]
    public Task LoadMoreAsync()
    {
        // Whoever needs every page waits for the one already on its way.
        if (_loadingMore.IsCompleted && _continuation is not null)
            _loadingMore = LoadNextPageAsync(_continuation);
        return _loadingMore;
    }

    private Task _loadingMore = Task.CompletedTask;

    /// <summary>The most pages loaded in a row for the whole playlist, in case the
    /// server ever repeats a token.</summary>
    private const int MaxPages = 200;

    /// <summary>Loads the pages not loaded yet, until none is left, one fails
    /// (<see cref="LoadError"/>) or it is cancelled.</summary>
    private async Task LoadRestAsync(CancellationToken ct)
    {
        for (var page = 0; page < MaxPages && _continuation is not null && !ct.IsCancellationRequested; page++)
        {
            await LoadMoreAsync();
            if (LoadError is not null)
                return;
        }
    }

    private async Task LoadNextPageAsync(ContinuationToken token)
    {
        var load = _load;
        IsLoadingMore = true;
        LoadError = null;
        try
        {
            var page = await _catalog.GetPlaylistContinuationAsync(_playlistId, token);
            // The page was loaded anew meanwhile, from its first page.
            if (load != _load)
                return;
            _continuation = page.Continuation;
            HasMore = _continuation is not null;
            // The last page of a short playlist carries the related playlists.
            if (page.Related is { } related && KeptAt is null)
            {
                Related = related;
                _relatedAsked = true;
            }
            foreach (var track in page.Tracks)
                Tracks.Add(track);
        }
        catch (Exception ex)
        {
            if (load == _load)
                LoadError = LoadError.From(ex, LoadSubject.MoreTracks, LoadMoreCommand);
        }
        finally
        {
            IsLoadingMore = false;
        }
        // After Try again on a failed page, a filter goes on with the rest.
        if (LoadError is null)
            Find.Continue();
    }

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync();

    [RelayCommand]
    private Task PlayAllAsync() =>
        Find.Shown.Count > 0 ? _coordinator.PlayQueueAsync(Find.Shown.ToList()) : Task.CompletedTask;

    /// <summary>Plays the tracks shown in a random order (like Play all, it
    /// doesn't wait for pages not yet scrolled to).</summary>
    [RelayCommand]
    private Task ShuffleAsync() =>
        Find.Shown.Count > 0
            ? _coordinator.PlayQueueAsync(EntryPlayback.Shuffled(Find.Shown, Random.Shared))
            : Task.CompletedTask;

    public bool CanDownload => _actions?.Downloads is not null;

    public bool CanCopyToLocal => _navigation?.Collections.CanCopyToLocal == true;

    /// <summary>The page loads, or the copy loads every page of the playlist.</summary>
    public bool IsBusy => IsLoading || IsCopying;

    /// <summary>Copies every page of the playlist, not only the rows loaded. The
    /// header shows the load, as a card does (not the name prompt that follows).</summary>
    [RelayCommand]
    private async Task CopyToLocalAsync()
    {
        var collections = _navigation.Collections;
        var entry = new PlaylistEntry { Title = Title, PlaylistId = _playlistId };
        void Follow() => IsCopying = collections.IsLoading(entry);
        collections.LoadingChanged += Follow;
        try
        {
            await collections.CopyToLocalCommand.ExecuteAsync(entry);
        }
        finally
        {
            collections.LoadingChanged -= Follow;
            IsCopying = false;
        }
    }

    private CollectionDownloadButton? _downloadButton;

    /// <summary>The header's Download button; null where downloads aren't offered.</summary>
    public CollectionDownloadButton? DownloadButton =>
        _downloadButton ??= _actions is { Downloads: not null }
            ? new CollectionDownloadButton(
                _actions, Tracks, DownloadTracks, DownloadAllAsync, () => Title, "playlist.downloadTip")
            : null;

    /// <summary>The playlist's tracks for its Download button. Rows not scrolled to
    /// yet are unknown, so "all downloaded" needs every page, or the copy kept with
    /// the downloads, which listed them all.</summary>
    private (IEnumerable<string> Ids, bool Complete) DownloadTracks()
    {
        var ids = Tracks.Select(t => t.VideoId);
        if (_continuation is null)
            return (ids, true);
        return _actions.KeptCollections?.Find(KeptCollectionKind.Playlist, _playlistId) is { } kept
            ? (ids.Concat(kept.Tracks.Select(t => t.VideoId)), true)
            : (ids, false);
    }

    /// <summary>Downloads the whole playlist: the pages not scrolled to yet are
    /// loaded first (bounded, in case the server ever repeats a token). A live
    /// page is kept with the downloads, so it opens offline.</summary>
    [RelayCommand]
    private async Task DownloadAllAsync()
    {
        if (_actions is null)
            return;
        await LoadRestAsync(CancellationToken.None);
        if (_continuation is not null && LoadError is { } error)
        {
            _actions.ReportError(Strings.Format("toast.download.loadFailed", ("error", error.Detail)));
            return;
        }
        // Kept with the downloads once every page is in, so it opens offline.
        _actions.DownloadAll(Tracks, KeptAt is null
            ? new KeptCollection(KeptCollectionKind.Playlist, _playlistId, Title, Owner?.Name, Owner?.BrowseId,
                _subtitleInfo, ThumbnailUrl, Tracks.ToList(), DateTimeOffset.UtcNow)
            : null);
    }

    [RelayCommand]
    private Task PlayFromAsync(TrackInfo track)
    {
        var shown = Find.Shown.ToList();
        return _coordinator.PlayQueueAsync(shown, Math.Max(0, shown.IndexOf(track)));
    }


    // ---- Mutations. Outcomes, failures included, are toasts: the page's
    // error slot is for loads, and a failed edit leaves the page as it was. ----

    /// <summary>"Remove from playlist" in the shared track menu, for rows of a
    /// playlist the account owns that carry a setVideoId.</summary>
    public TrackMenuExtras MenuExtrasFor(object? row, TrackInfo track) =>
        !IsEditable || track.SetVideoId is null
            ? TrackMenuExtras.None
            : new TrackMenuExtras(Edit:
                [new(Strings.Get("menu.removeFromPlaylist"), "Icon.Delete", RemoveTrackCommand, track)]);

    /// <summary>Removes at once, with Undo on the toast rather than a confirm dialog
    /// in front: the ✕ is hover-revealed and easy to hit by mistake.</summary>
    [RelayCommand(CanExecute = nameof(IsEditable))]
    private async Task RemoveTrackAsync(TrackInfo track)
    {
        if (!IsEditable || track.SetVideoId is null)
        {
            _actions?.ReportError(Strings.Get("toast.playlist.notEditable"));
            return;
        }

        var index = Tracks.IndexOf(track);
        try
        {
            await _catalog.RemoveFromPlaylistAsync(_playlistId, track.VideoId, track.SetVideoId);
            Tracks.Remove(track);
            await RefreshSummaryAsync();
            _actions?.Toasts.Offer(Strings.Format("toast.playlist.removed", ("title", track.Title)), Strings.Get("common.undo"), () => RestoreAsync(track, index));
        }
        catch (NotSignedInException)
        {
            _actions?.ReportError(Strings.Get("toast.signInToEditPlaylists"));
        }
        catch (Exception ex)
        {
            _actions?.ReportError(Strings.Format("toast.playlist.removeFailed", ("title", track.Title), ("error", ex.Message)));
        }
    }

    /// <summary>
    /// Undo for <see cref="RemoveTrackAsync"/>: re-adds the track before whichever row
    /// now holds its old position, so it lands where it was even if other rows moved
    /// meanwhile. The restored row gets its new setVideoId, so it can be removed again.
    /// </summary>
    internal async Task RestoreAsync(TrackInfo track, int index)
    {
        var at = Math.Clamp(index, 0, Tracks.Count);
        var successor = at < Tracks.Count ? Tracks[at] : null;

        try
        {
            var setVideoId = await _catalog.InsertIntoPlaylistAsync(
                _playlistId, track.VideoId, successor?.SetVideoId);
            var restored = track with { SetVideoId = setVideoId };

            if (setVideoId is not null && successor is not null && Tracks.IndexOf(successor) is >= 0 and var before)
            {
                Tracks.Insert(before, restored);
                _actions?.Report(Strings.Format("toast.playlist.restored", ("title", track.Title)));
            }
            else if (!HasMore)
            {
                Tracks.Add(restored);
                _actions?.Report(setVideoId is null && successor is not null
                    ? Strings.Format("toast.playlist.restoredAtEnd", ("title", track.Title))
                    : Strings.Format("toast.playlist.restored", ("title", track.Title)));
            }
            else
            {
                // It went to the end of the whole playlist, past the pages not loaded
                // yet; adding it here would show it twice once paging gets there.
                _actions?.Report(Strings.Format("toast.playlist.restoredAtEnd", ("title", track.Title)));
            }
            await RefreshSummaryAsync();
        }
        catch (NotSignedInException)
        {
            _actions?.ReportError(Strings.Get("toast.signInToEditPlaylists"));
        }
        catch (Exception ex)
        {
            _actions?.ReportError(Strings.Format("toast.playlist.restoreFailed", ("title", track.Title), ("error", ex.Message)));
        }
    }

    /// <summary>
    /// The header's "12 songs • 52 minutes" after a row was removed or put back.
    /// It is YouTube Music's own text, which counts the pages not loaded
    /// yet, so the rows can recount it only when every page is loaded. Otherwise
    /// the header is read again; if that fails, the old text stays.
    /// </summary>
    private async Task RefreshSummaryAsync()
    {
        if (!HasMore)
        {
            Summary = DurationFormat.Summary(Tracks);
            return;
        }

        try
        {
            var fresh = await _catalog.GetPlaylistAsync(_playlistId);
            if (fresh.KeptAt is null && !string.IsNullOrEmpty(fresh.SecondSubtitle))
                Summary = fresh.SecondSubtitle;
        }
        catch (Exception ex)
        {
            AppLog.Write("playlist", $"couldn't reread the header of {_playlistId}: {ex.Message}");
        }
    }

    /// <summary>
    /// Drag-reorder and Alt+↑/↓. The row moves at once and goes back if YTM refuses
    /// the move. YTM places a row before another row, never at an index, so a drop
    /// on the last loaded row while more pages exist loads the next page first:
    /// "before nothing" would mean the end of the whole playlist.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanReorder))]
    private async Task ReorderAsync(ReorderRequest request)
    {
        var track = Tracks[request.From];
        var successor = PlaylistMoves.Successor(Tracks.Select(t => t.SetVideoId!).ToList(), request.From, request.To);
        Tracks.Move(request.From, request.To);

        try
        {
            if (successor is null && HasMore)
            {
                if (!IsLoadingMore)
                    await LoadMoreAsync();
                if (LoadError is { } error)
                    throw new InvalidOperationException(error.Detail);
                var at = Tracks.IndexOf(track);
                successor = at + 1 < Tracks.Count ? Tracks[at + 1].SetVideoId : null;
                // Still nothing after it while the playlist goes on (a page already
                // loading, or one that brought no rows): don't send it to the end.
                if (successor is null && HasMore)
                    throw new InvalidOperationException(Strings.Get("playlist.moveNotLoaded"));
            }
            await _catalog.MovePlaylistItemAsync(_playlistId, track.SetVideoId!, successor);
        }
        catch (Exception ex)
        {
            if (Tracks.IndexOf(track) is >= 0 and var now)
                Tracks.Move(now, Math.Min(request.From, Tracks.Count - 1));
            _actions?.ReportError(ex is NotSignedInException
                ? Strings.Get("toast.signInToEditPlaylists")
                : Strings.Format("toast.playlist.moveFailed", ("title", track.Title), ("error", ex.Message)));
        }
    }

    private bool CanReorder(ReorderRequest? request) =>
        IsEditable && !Find.IsActive && request is { From: >= 0, To: >= 0 } &&
        request.From < Tracks.Count && request.To < Tracks.Count && request.From != request.To &&
        Tracks.All(t => t.SetVideoId is not null);

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private async Task RenameAsync()
    {
        if (!IsEditable || _actions?.TextPrompt is null)
            return;

        var name = await _actions.TextPrompt(Strings.Get("prompt.renamePlaylist"), Title);
        if (string.IsNullOrWhiteSpace(name) || name == Title)
            return;

        try
        {
            await _catalog.RenamePlaylistAsync(_playlistId, name);
            Title = name;
            Pin?.Refresh();
            _actions.NotifyLibraryChanged(LibrarySectionKind.Playlists);
            _actions.Report(Strings.Get("toast.playlist.renamed"));
        }
        catch (NotSignedInException)
        {
            _actions.ReportError(Strings.Get("toast.signInToEditPlaylists"));
        }
        catch (Exception ex)
        {
            _actions.ReportError(Strings.Format("toast.playlist.renameFailed", ("error", ex.Message)));
        }
    }

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private async Task DeleteAsync()
    {
        if (!IsEditable || _actions?.Confirm is null)
            return;
        if (!await _actions.Confirm(Strings.Format("confirm.deletePlaylist", ("title", Title))))
            return;

        try
        {
            await _catalog.DeletePlaylistAsync(_playlistId);
            _actions.NotifyLibraryChanged(LibrarySectionKind.Playlists);
            _actions.Report(Strings.Format("toast.playlist.deleted", ("title", Title)));
            _navigation?.Back();
        }
        catch (NotSignedInException)
        {
            _actions.ReportError(Strings.Get("toast.signInToEditPlaylists"));
        }
        catch (Exception ex)
        {
            _actions.ReportError(Strings.Format("toast.playlist.deleteFailed", ("error", ex.Message)));
        }
    }
}
