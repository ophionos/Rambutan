using Rambutan.Core.Models;
using Rambutan.Core.Playback;

namespace Rambutan.Core.Spoken;

/// <summary>A place episodes or books come from: the podcasts, the audiobook servers.</summary>
public interface ISpokenSource
{
    bool Owns(string id);

    /// <summary>What to open for the id. A source whose server keeps the listener's
    /// place brings <see cref="SpokenPlaces"/> up to date before it returns.</summary>
    /// <param name="fresh">What it gave last time didn't open or stopped being served.</param>
    /// <exception cref="SpokenUnavailableException">It can't play now.</exception>
    Task<ResolvedMedia> ResolveAsync(string id, bool fresh, CancellationToken ct);

    /// <summary>In order of their start; empty when it has none or they aren't known
    /// yet. From memory, on any thread.</summary>
    IReadOnlyList<Chapter> ChaptersOf(string id);

    /// <summary>Whether it plays without a network. Cheap, on any thread.</summary>
    bool IsAvailableOffline(string id);
}

/// <summary>An episode or a book that can't play, and why, in words for the user.</summary>
public sealed class SpokenUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Every <see cref="ISpokenSource"/>, and what the coordinator asks about what they play.</summary>
public sealed class SpokenSources(IReadOnlyList<ISpokenSource> sources, SpokenPlaces places) : ISpokenPlayback
{
    public ISpokenSource? For(string id)
    {
        foreach (var source in sources)
        {
            if (source.Owns(id))
                return source;
        }
        return null;
    }

    public TimeSpan ResumeAt(TrackInfo track) => places.Find(track.VideoId)?.ResumeAt ?? TimeSpan.Zero;

    public IReadOnlyList<Chapter> ChaptersOf(TrackInfo track) => For(track.VideoId)?.ChaptersOf(track.VideoId) ?? [];
}
