using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Converters;
using Rambutan.App.Localization;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Models;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.ViewModels;

public sealed record EpisodeChapter(TimeSpan Start, string Title)
{
    public string Time => DurationFormat.Clock(Start);
    public string AccessibleName => Strings.Format("podcasts.episode.chapterName", ("title", Title), ("time", Time));
}

/// <summary>An episode's page: its notes and chapters; made for each visit. The show
/// may not be followed, or known at all for one left in the queue.</summary>
public sealed partial class EpisodePageViewModel : ViewModelBase, IShownPage
{
    private const int MaxLinks = 40;

    private readonly PodcastActionsViewModel _actions;
    private readonly PodcastSource _source;
    private readonly TrackInfo? _named;
    private CancellationTokenSource? _loading;
    private bool _isLoaded;

    /// <param name="named">The queue's own record of it.</param>
    public EpisodePageViewModel(string id, PodcastActionsViewModel actions, PodcastSource source, TrackInfo? named)
    {
        Id = id;
        _actions = actions;
        _source = source;
        _named = named;
        actions.WhenChanged(this, static (vm, ids) =>
        {
            if (ids is null || ids.Contains(vm.Id))
                vm.OnChanged();
        });
        Strings.WhenChanged(this, static vm => vm.OnChanged());
    }

    public PodcastActionsViewModel Actions => _actions;
    public string Id { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShow), nameof(PlayLabel), nameof(ShowTitle), nameof(MarkLabel))]
    private EpisodeRow? _row;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isGone;
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private bool _hasNoNotes;
    [ObservableProperty] private IReadOnlyList<NotesLink> _links = [];
    [ObservableProperty] private IReadOnlyList<EpisodeChapter> _chapters = [];
    [ObservableProperty] private string? _number;

    public string? ShowTitle => Row?.Item.Show.Podcast.Title;
    public bool HasShow => Row?.Item.Show.Podcast.FeedUrl.Length > 0;
    public string PlayLabel => Row is { IsSounding: true } ? Row.PlayTip
        : Strings.Get(Row?.IsStarted == true ? "podcasts.show.continue" : "common.play");
    public string MarkLabel => Strings.Get(Row?.IsFinished == true ? "podcasts.menu.markUnplayed" : "podcasts.menu.markPlayed");

    public void Shown()
    {
        if (!_isLoaded)
            _ = LoadAsync();
        else
            OnChanged();
    }

    public void Hidden() => _loading?.Cancel();

    private async Task LoadAsync()
    {
        var loading = _loading = new CancellationTokenSource();
        IsLoading = true;
        IsGone = false;
        try
        {
            var episode = await _actions.Library.FindKeptAsync(Id, loading.Token);
            if (episode is null)
            {
                IsGone = true;
                return;
            }
            Row = new EpisodeRow(_actions.Library.FindEpisode(Id) ?? Unknown(episode), _actions, namesShow: true);
            Number = (episode.Season, episode.Number) switch
            {
                ({ } season, { } number) => Strings.Format("podcasts.episode.seasonNumber", ("season", season), ("number", number)),
                (null, { } number) => Strings.Format("podcasts.episode.number", ("number", number)),
                _ => null,
            };
            Notes = await _actions.Library.NotesAsync(Id, loading.Token);
            HasNoNotes = Notes is null;
            Links = [.. NotesText.Links(Notes).DistinctBy(l => l.Url).Take(MaxLinks)];
            IsLoading = false;
            // The page is there; its server may take a while over the chapters.
            var chapters = await _source.LoadChaptersAsync(Id, episode).WaitAsync(loading.Token);
            Chapters = [.. chapters.Select(c => new EpisodeChapter(c.Start, c.Title))];
            _isLoaded = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Write("podcasts", $"an episode's page didn't load: {ex.Message}");
            IsGone = Row is null;
            HasNoNotes = Notes is null;
        }
        finally
        {
            if (_loading == loading)
                IsLoading = false;
        }
    }

    // The queue names the show, which is all that is left of it.
    private ShowEpisode Unknown(Episode episode) => new(
        new PodcastShow(new Podcast(SpokenIds.Parts(Id)?.Source ?? "", "", _named?.ArtistDisplay ?? "",
            ArtworkUrl: _named?.ThumbnailUrl), [episode]), episode);

    private void OnChanged()
    {
        if (Row is not { } row)
            return;
        if (_actions.Library.FindEpisode(Id) is { } found)
            row.Take(found);
        else
            row.Refresh();
        OnPropertyChanged(nameof(PlayLabel));
        OnPropertyChanged(nameof(MarkLabel));
        ToggleMarkCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void OpenShow()
    {
        if (Row is { } row && HasShow)
            _actions.OpenShow(row.Item.Show);
    }

    private bool CanMark() => _actions.CanMark(Id);

    [RelayCommand(CanExecute = nameof(CanMark))]
    private void ToggleMark()
    {
        if (Row is { } row)
            _actions.Mark(Id, played: !row.IsFinished, row.Item.Episode.Duration);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayChapterAsync(EpisodeChapter? chapter) =>
        chapter is not null && Row is { } row ? _actions.PlayFromAsync(row, chapter.Start) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenLinkAsync(string? url) => _actions.OpenLinkAsync(url);
}
