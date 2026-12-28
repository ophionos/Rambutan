using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Podcasts;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.ViewModels;

public enum EpisodeFilter { All, Unplayed, Downloaded }

/// <summary>A show's page, followed or not; made for each visit. A feed that isn't
/// followed is read when the page opens.</summary>
public sealed partial class PodcastShowPageViewModel : ViewModelBase, IShownPage
{
    private readonly PodcastActionsViewModel _actions;
    private PodcastShow? _show;
    private Dictionary<string, EpisodeRow> _all = [];
    private CancellationTokenSource? _loading;

    public PodcastShowPageViewModel(string feedUrl, string? title, string? artworkUrl, PodcastActionsViewModel actions)
    {
        FeedUrl = feedUrl;
        _actions = actions;
        Title = title ?? "";
        ArtworkUrl = artworkUrl;
        actions.WhenChanged(this, static (vm, ids) => vm.OnChanged(ids));
        Strings.WhenChanged(this, static vm => vm.OnLanguageChanged());
    }

    public PodcastActionsViewModel Actions => _actions;

    /// <summary>The address it was opened with.</summary>
    public string FeedUrl { get; }

    [ObservableProperty] private string _title;
    [ObservableProperty] private string? _author;
    [ObservableProperty] private string? _artworkUrl;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortDescription))]
    private string? _description;

    [ObservableProperty] private string? _summary;
    [ObservableProperty] private bool _isDescriptionOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNoEpisodes), nameof(IsLoaded))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded))]
    private LoadError? _loadError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FollowTip), nameof(FollowLabel))]
    private bool _isFollowed;

    [ObservableProperty] private bool _isFollowBusy;

    /// <summary>Why the kept episodes may not be the newest.</summary>
    [ObservableProperty] private string? _refreshFailure;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNoEpisodes))]
    private IReadOnlyList<EpisodeRow> _rows = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private EpisodeFilter _filter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortText))]
    private bool _isOldestFirst;

    /// <summary>What Play plays: the episode begun last, else the first in the order not heard.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayLabel), nameof(PlayTip))]
    private EpisodeRow? _next;

    public IReadOnlyList<EpisodeFilter> Filters { get; } = [EpisodeFilter.All, EpisodeFilter.Unplayed, EpisodeFilter.Downloaded];

    public bool IsLoaded => !IsLoading && LoadError is null && _show is not null;
    public bool ShowsNoEpisodes => IsLoaded && Rows.Count == 0;
    /// <summary>In one paragraph, so no blank line takes the place of words.</summary>
    public string? ShortDescription => Description is null ? null : string.Join(' ', Description.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Whether the episode is one of this show's.</summary>
    public bool Lists(string id) => _all.ContainsKey(id);

    public bool HasHomepage => _show?.Podcast.Homepage is not null;
    public string FollowTip => Strings.Get(IsFollowed ? "podcasts.show.unfollow" : "podcasts.show.follow");
    public string FollowLabel => Strings.Get(IsFollowed ? "podcasts.show.following" : "podcasts.show.follow");
    public string SortText => Strings.Get(IsOldestFirst ? "podcasts.show.oldestFirst" : "podcasts.show.newestFirst");
    public string PlayLabel => Next is { IsSounding: true } ? Next.PlayTip
        : Strings.Get(Next?.IsStarted == true ? "podcasts.show.continue" : "common.play");
    public string PlayTip => Next is { IsSounding: false } next ? Strings.Format("common.playNamed", ("value", next.Title)) : PlayLabel;
    public string EmptyText => Strings.Get(Filter switch
    {
        EpisodeFilter.Unplayed => "podcasts.show.noneUnplayed",
        EpisodeFilter.Downloaded => "podcasts.show.noneDownloaded",
        _ => "podcasts.show.noEpisodes",
    });

    public void Shown()
    {
        if (_show is null)
            _ = LoadAsync();
        else
            Take(Find() ?? _show);
    }

    public void Hidden() => _loading?.Cancel();

    private PodcastShow? Find() => _show is { } show ? _actions.Library.Find(show.Podcast.Key) : _actions.Library.FindByFeed(FeedUrl);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LoadAsync()
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        LoadError = null;
        IsLoading = true;
        try
        {
            var show = await _actions.Library.OpenAsync(FeedUrl, loading.Token);
            if (_loading != loading)
                return;
            _show = show;
            IsLoading = false;
            Take(show);
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(HasHomepage));
            OnPropertyChanged(nameof(ShowsNoEpisodes));
        }
        catch (OperationCanceledException)
        {
        }
        catch (PodcastException ex)
        {
            AppLog.Write("podcasts", $"a show didn't open: {ex.Message}");
            if (_loading == loading)
                LoadError = PodcastTexts.Error("podcasts.show.loadFailed", ex, LoadCommand);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            if (_loading == loading)
                LoadError = PodcastTexts.Error("podcasts.show.loadFailed", new PodcastException(PodcastFailure.Disk, ex.Message), LoadCommand);
        }
        finally
        {
            if (_loading == loading)
                IsLoading = false;
        }
    }

    private void OnChanged(IReadOnlySet<string>? ids)
    {
        if (_show is null)
            return;
        if (ids is null)
        {
            Take(Find() ?? _show with { FollowedSince = null });
            return;
        }
        var changed = false;
        foreach (var id in ids)
        {
            if (_all.TryGetValue(id, out var row))
            {
                row.Refresh();
                changed = true;
            }
        }
        if (changed)
            Summarize();
    }

    private void OnLanguageChanged()
    {
        foreach (var row in _all.Values)
            row.Refresh();
        Summarize();
        OnPropertyChanged(nameof(FollowTip));
        OnPropertyChanged(nameof(FollowLabel));
        OnPropertyChanged(nameof(SortText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(PlayLabel));
    }

    private void Take(PodcastShow show)
    {
        var isSame = ReferenceEquals(show.Episodes, _show?.Episodes) && _all.Count > 0;
        _show = show;
        Title = show.Podcast.Title;
        Author = show.Podcast.Author;
        ArtworkUrl = show.Podcast.ArtworkUrl;
        Description = show.Podcast.Description;
        IsFollowed = show.IsFollowed;
        RefreshFailure = show.Failure is not { } failure ? null
            : show.RefreshedAt is { } at
                ? Strings.Format("podcasts.show.refreshFailedSince", ("reason", PodcastTexts.Failure(failure)), ("date", PodcastTexts.Date(at, _actions.Now)))
                : PodcastTexts.Failure(failure);

        var known = _all;
        _all = [];
        foreach (var item in show.Episodes.Select(e => new ShowEpisode(show, e)))
        {
            if (known.TryGetValue(item.Id, out var row) && (row.Item.Episode.Title == item.Episode.Title))
                row.Take(item);
            else
                row = new EpisodeRow(item, _actions);
            _all.TryAdd(item.Id, row);
        }
        if (isSame)
            Summarize();
        else
            List();
    }

    partial void OnFilterChanged(EpisodeFilter value) => List();

    partial void OnIsOldestFirstChanged(bool value) => List();

    /// <summary>Lists what the filter keeps now. A row marked later stays until the
    /// list is made again, so nothing moves away under the pointer.</summary>
    private void List()
    {
        var rows = InOrder().Where(r => Filter switch
        {
            EpisodeFilter.Unplayed => !r.IsFinished,
            EpisodeFilter.Downloaded => r.IsDownloaded || r.IsDownloading,
            _ => true,
        }).ToList();
        Rows = rows.SequenceEqual(Rows) ? Rows : rows;
        Summarize();
        OnPropertyChanged(nameof(EmptyText));
    }

    // Undated episodes keep the feed's order, which is newest first.
    private IEnumerable<EpisodeRow> InOrder()
    {
        var newest = _all.Values.OrderByDescending(r => r.Item.Episode.PublishedAt ?? DateTimeOffset.MinValue);
        return IsOldestFirst ? newest.Reverse() : newest;
    }

    private void Summarize()
    {
        var fresh = _all.Values.Count(r => r.IsNew);
        Summary = PodcastTexts.Join(
        [
            Strings.Format("podcasts.show.episodes", ("count", _all.Count)),
            fresh > 0 ? Strings.Format("podcasts.card.new", ("count", fresh)) : null,
        ]);
        Next = _all.Values.Where(r => r.IsStarted).OrderByDescending(r => _actions.PlaceOf(r.Id)?.ChangedAt).FirstOrDefault()
            ?? InOrder().FirstOrDefault(r => !r.IsFinished);
        OnPropertyChanged(nameof(PlayLabel));
        OnPropertyChanged(nameof(PlayTip));
        PlayNextCommand.NotifyCanExecuteChanged();
    }

    private bool HasNext => Next is not null;

    [RelayCommand(CanExecute = nameof(HasNext))]
    private Task PlayNextAsync() => PlayAsync(Next);

    /// <summary>Oldest first is how a serial is heard, so there the next ones follow.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayAsync(EpisodeRow? row) => row is null ? Task.CompletedTask
        : _actions.PlayAsync(row, IsOldestFirst ? InOrder().SkipWhile(r => r != row).Skip(1).Where(r => !r.IsFinished) : []);

    [RelayCommand]
    private void ToggleSort() => IsOldestFirst = !IsOldestFirst;

    [RelayCommand]
    private void ToggleDescription() => IsDescriptionOpen = !IsDescriptionOpen;

    [RelayCommand]
    private async Task ToggleFollowAsync()
    {
        if (_show is not { } show)
            return;
        IsFollowBusy = true;
        try
        {
            if (IsFollowed)
                await _actions.UnfollowAsync(show.Podcast.Key);
            else if (await _actions.FollowAsync(show.Podcast.FeedUrl))
                Take(Find() ?? show);
        }
        finally
        {
            IsFollowBusy = false;
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => _show is { IsFollowed: true } show ? _actions.Library.RefreshShowAsync(show.Podcast.Key) : LoadAsync();

    [RelayCommand]
    private Task OpenHomepageAsync() => _actions.OpenLinkAsync(_show?.Podcast.Homepage);
}
