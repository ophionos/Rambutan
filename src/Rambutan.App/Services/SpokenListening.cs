using System;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;
using Rambutan.Integrations;

namespace Rambutan.App.Services;

/// <summary>Keeps the listener's place in the episode or book that plays.</summary>
public sealed class SpokenListening(SpokenPlaces places) : IPlaybackListener
{
    private TrackInfo? _track;

    public void OnNowPlayingChanged(TrackInfo? track) =>
        _track = SpokenIds.IsSpoken(track?.VideoId) ? track : null;

    public void OnStateChanged(PlaybackState state)
    {
    }

    public void OnProgress(TimeSpan position, TimeSpan? duration)
    {
        if (_track is { } track)
            places.Report(track.VideoId, position, duration ?? track.Duration);
    }
}
