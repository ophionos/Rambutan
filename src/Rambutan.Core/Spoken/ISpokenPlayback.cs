using Rambutan.Core.Models;

namespace Rambutan.Core.Spoken;

/// <summary>What the coordinator asks about an episode or a book it plays. Called
/// under its lock, on any thread, so an answer comes from memory.</summary>
public interface ISpokenPlayback
{
    /// <summary>Where a play that names no position starts: where the listener left
    /// off, or zero for a new or finished one. Asked after the track is resolved, so a
    /// source may bring a place kept on a server up to date by then.</summary>
    TimeSpan ResumeAt(TrackInfo track);

    /// <summary>In order of their start; empty when it has none.</summary>
    IReadOnlyList<Chapter> ChaptersOf(TrackInfo track);
}
