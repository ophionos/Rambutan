using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.ViewModels;

/// <summary>
/// What every list and page of podcasts does with an episode or a show, and where
/// they hear that one changed. One for the app's lifetime; UI thread only.
/// </summary>
public sealed partial class PodcastActionsViewModel : ViewModelBase
{
    private const int MaxFollowing = 100;

    private readonly PodcastService _podcasts;
    private readonly SpokenPlaces _places;
    private readonly PlaybackCoordinator _coordinator;
    private readonly TrackActionsViewModel _tracks;
    private readonly NavigationService _navigation;
    private readonly Action<Action> _post;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly List<(WeakReference<object> Owner, Action<object, IReadOnlySet<string>?> Changed)> _watchers = [];
    private HashSet<string>? _changedIds = [];
    private string? _sounding;
    private bool _showsChanged;
    private bool _isPosted;

    /// <param name="post">Runs an action on the UI thread later; tests pass their own.</param>
    public PodcastActionsViewModel(
        PodcastService podcasts, SpokenPlaces places, PlaybackCoordinator coordinator, TrackActionsViewModel tracks,
        NavigationService navigation, Action<Action>? post = null, TimeProvider? clock = null)
    {
        _podcasts = podcasts;
        _places = places;
        _coordinator = coordinator;
        _tracks = tracks;
        _navigation = navigation;
        _post = post ?? (action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background));
        _clock = clock ?? TimeProvider.System;
        places.Changed += id =>
        {
            if (SpokenIds.IsPodcast(id))
                Note(id);
        };
        podcasts.Downloads.Changed += Note;
        podcasts.Library.Changed += () => Note(null, shows: true);
        coordinator.StateChanged += _ => NoteSounding();
        coordinator.NowPlayingChanged += _ => NoteSounding();

        var openSpoken = tracks.OpenSpoken;
        tracks.OpenSpoken = id =>
        {
            if (SpokenIds.IsPodcast(id))
                OpenEpisode(id);
            else
                openSpoken?.Invoke(id);
        };
        var spokenMenu = tracks.SpokenMenu;
        tracks.SpokenMenu = (track, extras) => MenuFor(track, extras) ?? spokenMenu?.Invoke(track, extras);
    }

    public PodcastLibrary Library => _podcasts.Library;
    public PodcastDirectory Directory => _podcasts.Directory;
    public ToastHostViewModel Toasts => _tracks.Toasts;
    public DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>Opens a web address in the browser; false when nothing opened it. Set by App.</summary>
    public Func<string, Task<bool>>? OpenInBrowser { get; set; }

    // ---- Changes ----

    /// <summary>
    /// Calls <paramref name="changed"/> on the UI thread, a burst at once, with the ids
    /// of the episodes whose place or download changed, or null when shows or anything
    /// may have. For as long as <paramref name="owner"/> lives: pass a <c>static</c> lambda.
    /// </summary>
    public void WhenChanged<T>(T owner, Action<T, IReadOnlySet<string>?> changed) where T : class
    {
        _watchers.RemoveAll(w => !w.Owner.TryGetTarget(out _));
        _watchers.Add((new WeakReference<object>(owner), (o, ids) => changed((T)o, ids)));
    }

    private void Note(string? id) => Note(id, shows: false);

    // On any thread, under the coordinator's lock at times: it only reads.
    private void NoteSounding()
    {
        var now = _coordinator.State is PlaybackState.Playing && _coordinator.NowPlaying?.VideoId is { } id && SpokenIds.IsPodcast(id) ? id : null;
        var before = Interlocked.Exchange(ref _sounding, now);
        if (before == now)
            return;
        if (before is not null)
            Note(before);
        if (now is not null)
            Note(now);
    }

    private void Note(string? id, bool shows)
    {
        lock (_gate)
        {
            _showsChanged |= shows;
            if (id is null)
                _changedIds = null;
            else
                _changedIds?.Add(id);
            if (_isPosted)
                return;
            _isPosted = true;
        }
        _post(Tell);
    }

    private void Tell()
    {
        IReadOnlySet<string>? ids;
        lock (_gate)
        {
            ids = _showsChanged ? null : _changedIds;
            _changedIds = [];
            _showsChanged = _isPosted = false;
        }
        foreach (var (owner, changed) in _watchers.ToArray())
        {
            if (owner.TryGetTarget(out var target))
                changed(target, ids);
        }
    }

    // ---- What a row shows ----

    public SpokenPlace? PlaceOf(string id) => _places.Find(id);

    public bool IsNew(ShowEpisode episode) => Library.IsNew(episode);

    public EpisodeDownload DownloadOf(string id) => _podcasts.Downloads.StateOf(id);

    public bool CanDownload(EpisodeRow row) =>
        row.Item.Show.IsFollowed || row.IsDownloaded || row.IsDownloading;

    /// <summary>It is heard now, so Play would pause it.</summary>
    public bool IsSounding(string id) => _sounding == id;

    private bool IsPlaying(string id) => _coordinator.NowPlaying?.VideoId == id;

    // ---- Episodes ----

    /// <summary>Plays an episode; the one that is playing pauses or goes on.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAsync(EpisodeRow? row) => row is null ? Task.CompletedTask : PlayAsync(row, []);

    /// <param name="following">What the queue goes on with after it.</param>
    public Task PlayAsync(EpisodeRow row, IEnumerable<EpisodeRow> following)
    {
        if (IsPlaying(row.Id))
        {
            _coordinator.TogglePlayPause();
            return Task.CompletedTask;
        }
        return _coordinator.PlayQueueAsync([row.Track, .. following.Take(MaxFollowing).Select(r => r.Track)]);
    }

    public Task PlayFromAsync(EpisodeRow row, TimeSpan start) => IsPlaying(row.Id)
        ? _coordinator.SeekAsync(start)
        : _coordinator.PlayQueueAsync([row.Track], 0, start);

    /// <summary>The player writes the place of what it plays again and again, so a mark
    /// would not last on that one.</summary>
    public bool CanMark(string id) => !IsPlaying(id);

    public void Mark(string id, bool played, TimeSpan? length)
    {
        if (played)
            _places.MarkFinished(id, PlaceOf(id)?.Duration ?? length);
        else
            _places.MarkUnplayed(id);
    }

    [RelayCommand]
    private void AddToQueue(EpisodeRow? row) => _tracks.AddToQueueCommand.Execute(row?.Track);

    [RelayCommand]
    private void ToggleDownload(EpisodeRow? row)
    {
        if (row is not null)
            ToggleDownload(row.Id, row.Item.Episode);
    }

    private void ToggleDownload(string id, Episode episode)
    {
        switch (DownloadOf(id).Kind)
        {
            case EpisodeDownloadKind.Downloaded:
                if (!_podcasts.Downloads.Remove(id))
                    Toasts.Show(Strings.Get("podcasts.toast.removeFailed"), ToastKind.Error);
                break;
            case EpisodeDownloadKind.Downloading or EpisodeDownloadKind.Queued:
                _podcasts.Downloads.Cancel(id);
                break;
            default:
                _podcasts.Downloads.Enqueue(id, episode);
                break;
        }
    }

    [RelayCommand]
    private void Open(EpisodeRow? row)
    {
        if (row is not null)
            OpenEpisode(row.Id);
    }

    /// <summary>An episode's page; the one on screen stays.</summary>
    public void OpenEpisode(string id)
    {
        if (!_podcasts.IsEnabled)
        {
            Toasts.Show(Strings.Get("podcasts.toast.off"));
            return;
        }
        if (_navigation.Current is EpisodePageViewModel page && page.Id == id)
            return;
        var named = _coordinator.NowPlaying is { } playing && playing.VideoId == id ? playing
            : _coordinator.Queue.Items.FirstOrDefault(t => t.VideoId == id);
        _navigation.OpenPage(new EpisodePageViewModel(id, this, _podcasts.Source, named));
    }

    /// <summary>The track menu for an episode, wherever its row is; null for anything else.</summary>
    public IReadOnlyList<IReadOnlyList<MenuEntry>>? MenuFor(TrackInfo track, TrackMenuExtras extras)
    {
        var id = track.VideoId;
        if (!SpokenIds.IsPodcast(id))
            return null;
        var found = Library.FindEpisode(id);
        var on = _podcasts.IsEnabled;
        var place = PlaceOf(id);

        List<MenuEntry> play = [];
        if (extras.Play is { } own)
        {
            play.AddRange(own);
        }
        else
        {
            var isPlaying = IsPlaying(id);
            play.Add(isPlaying && _coordinator.State is PlaybackState.Playing
                ? new(Strings.Get("podcasts.menu.pause"), "Icon.Pause", new RelayCommand(_coordinator.TogglePlayPause), null)
                : new(Strings.Get("common.play"), "Icon.Play", new AsyncRelayCommand(() =>
                {
                    if (!isPlaying)
                        return _coordinator.PlayQueueAsync([track]);
                    _coordinator.TogglePlayPause();
                    return Task.CompletedTask;
                }), null));
            play.Add(new(Strings.Get("menu.playNext"), "Icon.Next", _tracks.PlayNextCommand, track));
            play.Add(new(Strings.Get("common.addToQueue"), "Icon.Add", _tracks.AddToQueueCommand, track));
        }

        var free = CanMark(id);
        List<MenuEntry> marks = [];
        if (place?.IsFinished != true)
            marks.Add(new(Strings.Get("podcasts.menu.markPlayed"), "Icon.DownloadDone",
                new RelayCommand(() => Mark(id, played: true, track.Duration)), null, free));
        if (place is { IsFinished: true } or { IsStarted: true })
            marks.Add(new(Strings.Get("podcasts.menu.markUnplayed"), "Icon.History",
                new RelayCommand(() => Mark(id, played: false, null)), null, free));
        var download = DownloadOf(id).Kind;
        if (download is not EpisodeDownloadKind.None || found?.Show.IsFollowed == true)
        {
            marks.Add(new(
                Strings.Get(download switch
                {
                    EpisodeDownloadKind.Downloaded => "podcasts.episode.removeDownload",
                    EpisodeDownloadKind.Downloading or EpisodeDownloadKind.Queued => "podcasts.episode.cancelDownload",
                    EpisodeDownloadKind.Failed => "podcasts.episode.retryDownload",
                    _ => "podcasts.episode.download",
                }),
                download is EpisodeDownloadKind.Downloaded ? "Icon.Delete" : "Icon.Download",
                new RelayCommand(() =>
                {
                    if (found is not null)
                        ToggleDownload(id, found.Episode);
                }), null, on && found is not null));
        }

        if (download is EpisodeDownloadKind.Failed)
            marks.Add(new(Strings.Get("podcasts.episode.dropDownload"), "Icon.Close", new RelayCommand(() => _podcasts.Downloads.Cancel(id)), null));

        // Not to the page it was opened on.
        List<MenuEntry> navigate = [];
        if (_navigation.Current is not EpisodePageViewModel open || open.Id != id)
            navigate.Add(new(Strings.Get("podcasts.menu.details"), "Icon.Podcasts", new RelayCommand(() => OpenEpisode(id)), null, on));
        if (_navigation.Current is not PodcastShowPageViewModel shown || !shown.Lists(id))
            navigate.Add(new(Strings.Get("podcasts.menu.goToShow"), "Icon.Library",
                new RelayCommand(() => OpenShow(found!.Show)), null, on && found is not null));
        if (found?.Episode.Homepage is { } itsPage)
            navigate.Add(new(Strings.Get("podcasts.menu.copyEpisodeLink"), "Icon.Share", new AsyncRelayCommand(() => CopyAsync(itsPage)), null));
        if (found?.Show.Podcast.Homepage is { } page)
            navigate.Add(new(Strings.Get("podcasts.menu.copyShowLink"), "Icon.Share", new AsyncRelayCommand(() => CopyAsync(page)), null));

        List<IReadOnlyList<MenuEntry>> groups = [play, marks];
        if (navigate.Count > 0)
            groups.Add(navigate);
        if (extras.Edit is { Count: > 0 } edit)
            groups.Add(edit);
        return groups;
    }

    private async Task CopyAsync(string link)
    {
        if (_tracks.CopyToClipboard is not { } copy)
            return;
        await copy(link);
        Toasts.Show(Strings.Get("podcasts.toast.linkCopied"));
    }

    // ---- Shows ----

    public void OpenShow(PodcastShow show) => OpenShow(show.Podcast.FeedUrl, show.Podcast.Title, show.Podcast.ArtworkUrl);

    /// <param name="title">What is known of it before its feed is read, with <paramref name="artworkUrl"/>.</param>
    public void OpenShow(string feedUrl, string? title = null, string? artworkUrl = null)
    {
        if (!_podcasts.IsEnabled)
            return;
        if (_navigation.Current is PodcastShowPageViewModel page && page.FeedUrl == feedUrl)
            return;
        _navigation.OpenPage(new PodcastShowPageViewModel(feedUrl, title, artworkUrl, this));
    }

    /// <summary>The menu of a followed show's card.</summary>
    public IReadOnlyList<IReadOnlyList<MenuEntry>> MenuFor(string showKey)
    {
        if (Library.Find(showKey) is not { IsFollowed: true } show)
            return [];
        List<MenuEntry> first =
        [
            new(Strings.Get("common.open"), "Icon.Podcasts", new RelayCommand(() => OpenShow(show)), null),
            new(Strings.Get("common.refresh"), "Icon.Refresh", new AsyncRelayCommand(() => Library.RefreshShowAsync(showKey)), null),
        ];
        if (show.Podcast.Homepage is { } page)
            first.Add(new(Strings.Get("podcasts.menu.copyLink"), "Icon.Share", new AsyncRelayCommand(() => CopyAsync(page)), null));
        return
        [
            first,
            [new(Strings.Get("podcasts.show.unfollow"), "Icon.Delete", new AsyncRelayCommand(() => UnfollowAsync(showKey)), null, Library.CanChange)],
        ];
    }

    /// <returns>Whether the show is followed now. A failure shows as a toast.</returns>
    public async Task<bool> FollowAsync(string feedUrl, CancellationToken ct = default)
    {
        try
        {
            var (show, isNew) = await Library.FollowAsync(feedUrl, ct);
            if (isNew)
                Toasts.Show(Strings.Format("podcasts.toast.followed", ("title", show.Podcast.Title)));
            return true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (PodcastsReadOnlyException)
        {
            Toasts.Show(Strings.Get("podcasts.readOnly"), ToastKind.Error);
        }
        catch (PodcastException ex)
        {
            Toasts.Show(Strings.Format("podcasts.toast.followFailed", ("reason", PodcastTexts.Failure(ex.Failure))), ToastKind.Error);
        }
        return false;
    }

    /// <summary>Leaves a show, with Undo; its downloads go when the toast does.</summary>
    public async Task UnfollowAsync(string showKey)
    {
        Unfollowed? left;
        try
        {
            left = await Library.UnfollowAsync(showKey);
        }
        catch (Exception ex) when (ex is PodcastException or PodcastsReadOnlyException)
        {
            Toasts.Show(Strings.Get(ex is PodcastsReadOnlyException ? "podcasts.readOnly" : "podcasts.toast.unfollowFailed"), ToastKind.Error);
            return;
        }
        if (left is null)
            return;
        var downloads = _podcasts.Downloads.CountOf(showKey);
        Toasts.Offer(
            Strings.Format(downloads > 0 ? "podcasts.toast.unfollowedDownloads" : "podcasts.toast.unfollowed",
                ("title", left.Show.Podcast.Title), ("count", downloads)),
            Strings.Get("common.undo"),
            async () =>
            {
                try
                {
                    await Library.FollowAgainAsync(left);
                }
                catch (PodcastException)
                {
                    Toasts.Show(Strings.Get("podcasts.toast.undoFailed"), ToastKind.Error);
                }
            },
            () => _ = ForgetAsync(showKey));
    }

    private async Task ForgetAsync(string showKey)
    {
        try
        {
            if (Library.Find(showKey) is { IsFollowed: true })
                return;
            await Task.Run(() => _podcasts.Downloads.RemoveAll(showKey));
            await Library.ForgetAsync(showKey);
        }
        catch (Exception ex)
        {
            AppLog.Write("podcasts", $"couldn't tidy up after a show: {ex.Message}");
        }
    }

    /// <summary>Opens a page in the browser, or says that it couldn't.</summary>
    [RelayCommand]
    public async Task OpenLinkAsync(string? url)
    {
        if (WebAddress.Clean(url) is not { } address || OpenInBrowser is null)
            return;
        if (!await OpenInBrowser(address))
            Toasts.Show(Strings.Get("podcasts.toast.linkFailed"), ToastKind.Error);
    }
}
