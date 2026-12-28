using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Rambutan.App.Controls;
using Rambutan.App.Converters;
using Rambutan.App.Localization;
using Rambutan.Core.Models;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.ViewModels;

/// <summary>An episode in any list: what it is, how far the listener got, and its
/// download. <see cref="Refresh"/> reads the last two again.</summary>
public sealed partial class EpisodeRow : ObservableObject, IHasAccessibleName
{
    private readonly PodcastActionsViewModel _actions;
    private readonly bool _namesShow;

    [ObservableProperty] private string _meta = "";
    [ObservableProperty] private bool _isStarted;
    [ObservableProperty] private bool _isFinished;
    [ObservableProperty] private bool _isNew;

    /// <summary>It is heard now, and Play pauses it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayTip))]
    private bool _isSounding;

    /// <summary>0 to 100 of the episode heard.</summary>
    [ObservableProperty] private double _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloaded), nameof(IsDownloading), nameof(CanDownload), nameof(DownloadTip),
        nameof(DownloadFailure), nameof(DownloadSweep))]
    private EpisodeDownload _download;

    /// <param name="namesShow">A list of several shows' episodes.</param>
    public EpisodeRow(ShowEpisode item, PodcastActionsViewModel actions, bool namesShow = false)
    {
        Item = item;
        _actions = actions;
        _namesShow = namesShow;
        Track = item.Episode.ToTrack(item.Show.Podcast) with { Title = TitleOf(item) };
        Refresh();
    }

    public PodcastActionsViewModel Actions => _actions;
    public ShowEpisode Item { get; private set; }
    public string Id => Track.VideoId;
    public TrackInfo Track { get; }
    public string Title => Track.Title;
    public string? ShowTitle => _namesShow ? Item.Show.Podcast.Title : null;
    public string? ArtworkUrl => ArtworkConverter.For(Track);

    public bool IsDownloaded => Download.Kind is EpisodeDownloadKind.Downloaded;
    public bool IsDownloading => Download.Kind is EpisodeDownloadKind.Downloading or EpisodeDownloadKind.Queued;

    /// <summary>Its show is followed; a download of any other would belong to nothing.</summary>
    public bool CanDownload => _actions.CanDownload(this);

    public string PlayTip => Strings.Get(IsSounding ? "podcasts.menu.pause" : "common.play");

    /// <summary>What a press of the download button does now.</summary>
    public string DownloadTip => Strings.Get(Download.Kind switch
    {
        EpisodeDownloadKind.Downloaded => "podcasts.episode.removeDownload",
        EpisodeDownloadKind.Downloading or EpisodeDownloadKind.Queued => "podcasts.episode.cancelDownload",
        EpisodeDownloadKind.Failed => "podcasts.episode.retryDownload",
        _ => "podcasts.episode.download",
    });

    public string? DownloadFailure => Download.Failure is { } failure
        ? Strings.Format("podcasts.episode.downloadFailed", ("reason", PodcastTexts.Failure(failure))) : null;

    /// <summary>The ring's angle; a waiting one shows the start of it.</summary>
    public double DownloadSweep => Math.Max(8, 360 * (Download.Fraction ?? 0));

    public string AccessibleName => PodcastTexts.Join(
    [
        Title, ShowTitle, IsNew ? Strings.Get("podcasts.episode.new") : null, Meta,
        IsDownloaded ? Strings.Get("podcasts.episode.downloaded") : null, DownloadFailure,
    ]).Replace(" • ", ", ", StringComparison.Ordinal);

    /// <summary>Takes a refreshed feed's version of the same episode, whose dates and
    /// length may have changed.</summary>
    public void Take(ShowEpisode item)
    {
        Item = item;
        Refresh();
    }

    public void Refresh()
    {
        var place = _actions.PlaceOf(Id);
        IsStarted = place?.IsStarted == true;
        IsFinished = place?.IsFinished == true;
        IsSounding = _actions.IsSounding(Id);
        Progress = IsStarted ? place!.Fraction * 100 : 0;
        IsNew = _actions.IsNew(Item);
        Download = _actions.DownloadOf(Id);
        var length = place?.Duration ?? Item.Episode.Duration;
        Meta = PodcastTexts.Join(
        [
            Item.Episode.PublishedAt is { } at ? PodcastTexts.Date(at, _actions.Now) : null,
            IsFinished ? Strings.Get("podcasts.episode.played")
                : IsStarted && place!.Remaining is { } left ? Strings.Format("podcasts.episode.left", ("time", DurationFormat.Total(left)))
                : PodcastTexts.Length(length),
            Download.Kind switch
            {
                EpisodeDownloadKind.Queued => Strings.Get("podcasts.episode.waiting"),
                EpisodeDownloadKind.Downloading when Download.Fraction is { } done =>
                    Strings.Format("podcasts.episode.downloading", ("percent", (int)(done * 100))),
                EpisodeDownloadKind.Downloading => Strings.Get("podcasts.episode.downloadingUnknown"),
                _ => null,
            },
        ]);
        OnPropertyChanged(nameof(AccessibleName));
    }

    private static string TitleOf(ShowEpisode item) =>
        item.Episode.Title.Length > 0 ? item.Episode.Title : Strings.Get("podcasts.episode.untitled");
}
