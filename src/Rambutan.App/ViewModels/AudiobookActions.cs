using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.ViewModels;

/// <summary>What can be done with a book, from its card and from its page.</summary>
public sealed class AudiobookActions(
    AudiobookFeature feature, PlaybackCoordinator coordinator, ToastHostViewModel toasts, Func<string, Task<bool>> openInBrowser)
{
    public AudiobookFeature Feature => feature;

    public PlaybackCoordinator Coordinator => coordinator;

    /// <summary>Opens the page of a book, by its server's key and its id there. Set by the navigation.</summary>
    public Action<string, string>? OpenPage { get; set; }

    /// <summary>Whether the book is the one loaded, playing or paused.</summary>
    public bool IsLoaded(string id) => coordinator.NowPlaying?.VideoId == id;

    /// <summary>Plays the book where it was left; the loaded one goes on, or pauses.</summary>
    public Task PlayAsync(string id, TrackInfo track)
    {
        if (!IsLoaded(id))
            return coordinator.PlayQueueAsync([track]);
        coordinator.TogglePlayPause();
        return Task.CompletedTask;
    }

    public async Task PlayFromAsync(string id, TrackInfo track, TimeSpan position)
    {
        if (!IsLoaded(id))
        {
            await coordinator.PlayQueueAsync([track], 0, position);
            return;
        }
        await coordinator.SeekAsync(position);
        coordinator.Resume();
    }

    public void PlayNext(TrackInfo track)
    {
        coordinator.Queue.EnqueueNext(track);
        toasts.Show(Strings.Format("toast.track.playingNext", ("title", track.Title)));
    }

    public void AddToQueue(TrackInfo track)
    {
        coordinator.Queue.Enqueue(track);
        toasts.Show(Strings.Format("toast.track.addedToQueue", ("title", track.Title)));
    }

    /// <summary>Marks a book heard, or forgets the place in it. One that plays stops
    /// first: it would only be moved on again.</summary>
    public async Task MarkAsync(string id, TimeSpan? duration, bool finished)
    {
        await StopAsync(id);
        if (finished)
            feature.Places.MarkFinished(id, duration);
        else
            feature.Places.MarkUnplayed(id);
        _ = feature.ResumeAsync();
    }

    private async Task StopAsync(string id)
    {
        if (!IsLoaded(id))
            return;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(TrackInfo? track)
        {
            if (track?.VideoId != id)
                stopped.TrySetResult();
        }
        coordinator.NowPlayingChanged += OnChanged;
        try
        {
            coordinator.Stop();
            if (IsLoaded(id))
                await Task.WhenAny(stopped.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            coordinator.NowPlayingChanged -= OnChanged;
        }
    }

    public async Task OpenOnServerAsync(ConnectedServer server, string bookId)
    {
        if (!await openInBrowser(server.PageOf(bookId).AbsoluteUri))
            toasts.Show(Strings.Get("audiobooks.browserFailed"), ToastKind.Error);
    }

    /// <summary>A card's menu, by groups.</summary>
    public IReadOnlyList<IReadOnlyList<MenuEntry>> MenuFor(BookCardViewModel card)
    {
        var (id, track, place) = (card.Id, card.Track, feature.Places.Find(card.Id));
        var marks = new List<MenuEntry>();
        if (place is { IsStarted: true } or { IsFinished: true })
            marks.Add(Entry("audiobooks.startOver", "Icon.Refresh", () => _ = PlayFromAsync(id, track, TimeSpan.Zero)));
        marks.Add(place is { IsFinished: true }
            ? Entry("audiobooks.markNotFinished", "Icon.History", () => _ = MarkAsync(id, track.Duration, finished: false))
            : Entry("audiobooks.markFinished", "Icon.DownloadDone", () => _ = MarkAsync(id, track.Duration, finished: true)));
        return
        [
            [
                Entry(place is { IsStarted: true } ? "audiobooks.resume" : "common.play", "Icon.Play", () => _ = coordinator.PlayQueueAsync([track])),
                Entry("menu.playNext", "Icon.Queue", () => PlayNext(track)),
                Entry("common.addToQueue", "Icon.Add", () => AddToQueue(track)),
            ],
            marks,
            [Entry("audiobooks.openOnServer", "Icon.Share", () => _ = OpenOnServerAsync(card.Server, card.Book.Id))],
        ];
    }

    private static MenuEntry Entry(string key, string icon, Action run) =>
        new(Strings.Get(key), icon, new RelayCommand(run), null);
}
