using System.Collections.Concurrent;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Playback;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Podcasts;

/// <summary>Why an episode can't play, for the app to put in words.</summary>
public enum EpisodeProblem { FeatureOff, Gone, NotFound, NeedsSignIn, NotAudio, ServerError }

/// <summary>Plays the podcasts' episodes: the downloaded file, else straight from the
/// show's own server.</summary>
/// <param name="words">What the user reads for a problem.</param>
/// <param name="stream">Replaces the server's address (demo mode).</param>
public sealed class PodcastSource(
    PodcastLibrary library, EpisodeDownloads downloads, PodcastFeedClient client, string userAgent,
    Func<EpisodeProblem, string> words,
    Func<string, Episode, CancellationToken, Task<ResolvedMedia>>? stream = null) : ISpokenSource
{
    // The episodes played or opened in a run; a list is a few kilobytes.
    private const int MaxChapterLists = 200;

    private readonly ConcurrentDictionary<string, Task<IReadOnlyList<Chapter>>> _chapters = new(StringComparer.Ordinal);

    public bool Owns(string id) => SpokenIds.IsPodcast(id);

    public async Task<ResolvedMedia> ResolveAsync(string id, bool fresh, CancellationToken ct)
    {
        if (!library.IsRunning)
            throw Unavailable(EpisodeProblem.FeatureOff);
        var episode = await library.FindKeptAsync(id, ct);
        // A download that doesn't open is damaged; its server may still have the episode.
        if (!fresh && downloads.PathOf(id) is { } path)
        {
            if (episode is not null)
                _ = LoadChaptersAsync(id, episode);
            return new ResolvedMedia(path, "");
        }
        if (episode is null)
            throw Unavailable(EpisodeProblem.Gone);

        // The stand-in has no server to refuse, so its address is asked each time.
        if (fresh || stream is not null)
        {
            switch (await client.CheckAudioAsync(episode.AudioUrl, ct))
            {
                case PodcastFailure.Unreachable:
                    throw new OfflineException("the episode's server can't be reached");
                case PodcastFailure.NotFound:
                    throw Unavailable(EpisodeProblem.NotFound);
                case PodcastFailure.NeedsSignIn:
                    throw Unavailable(EpisodeProblem.NeedsSignIn);
                case PodcastFailure.NotAudio:
                    throw Unavailable(EpisodeProblem.NotAudio);
                case PodcastFailure.ServerError:
                    throw Unavailable(EpisodeProblem.ServerError);
            }
        }
        _ = LoadChaptersAsync(id, episode);
        return stream is not null
            ? await stream(id, episode, ct)
            : new ResolvedMedia(episode.AudioUrl, "", Headers: new Dictionary<string, string> { ["User-Agent"] = userAgent });
    }

    private SpokenUnavailableException Unavailable(EpisodeProblem problem) => new(words(problem));

    public IReadOnlyList<Chapter> ChaptersOf(string id) =>
        _chapters.TryGetValue(id, out var chapters) && chapters.IsCompletedSuccessfully ? chapters.Result : [];

    public bool IsAvailableOffline(string id) => library.IsRunning && downloads.IsDownloaded(id);

    /// <summary>An episode's chapters, asked for once; empty when it has none or they
    /// can't be had, and then the next call asks again. Never throws.</summary>
    public async Task<IReadOnlyList<Chapter>> LoadChaptersAsync(string id, Episode episode)
    {
        if (episode.ChaptersUrl is not { } url || !library.IsRunning)
            return [];
        if (_chapters.Count >= MaxChapterLists)
            _chapters.Clear();
        var loading = _chapters.GetOrAdd(id, _ => Task.Run(() => ReadChaptersAsync(id, url)));
        try
        {
            return await loading;
        }
        catch (PodcastException ex)
        {
            AppLog.Write("podcasts", $"no chapters: {ex.Message}");
            _chapters.TryRemove(new(id, loading));
            return [];
        }
    }

    private async Task<IReadOnlyList<Chapter>> ReadChaptersAsync(string id, string url) =>
        downloads.ReadChapters(id) is { } kept
            ? ChaptersFile.Parse(kept)
            : await client.ReadChaptersAsync(url, CancellationToken.None);
}
