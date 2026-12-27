using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken;

/// <summary>
/// <see cref="IStreamSource"/> decorator that answers a spoken id from its
/// <see cref="ISpokenSource"/>; every other id goes to <c>inner</c>. A spoken id
/// never reaches <c>inner</c>, whatever happens: the id must not go to YouTube.
/// </summary>
/// <param name="decoderReady">Completes when libav can decode. It doesn't wait for
/// yt-dlp, which speech never needs.</param>
public sealed class SpokenFirstSource(
    IStreamSource inner, SpokenSources sources, Func<CancellationToken, Task> decoderReady)
    : IStreamSource, IStreamWarmer, IOfflineAvailability
{
    /// <exception cref="SpokenUnavailableException">A spoken id that can't play.</exception>
    public async Task<ResolvedMedia> ResolveAsync(string videoId, bool bypassCache = false, CancellationToken ct = default)
    {
        if (!SpokenIds.IsSpoken(videoId))
            return await inner.ResolveAsync(videoId, bypassCache, ct);

        var source = sources.For(videoId) ?? throw new SpokenUnavailableException("Its source is no longer set up.");
        await decoderReady(ct);
        return await source.ResolveAsync(videoId, bypassCache, ct);
    }

    public Task<ResolvedMedia> ResolveNextAsync(string videoId, CancellationToken ct = default) =>
        SpokenIds.IsSpoken(videoId) ? ResolveAsync(videoId, bypassCache: false, ct) : inner.ResolveNextAsync(videoId, ct);

    public bool IsWarm(string videoId) =>
        SpokenIds.IsSpoken(videoId) || inner is not IStreamWarmer warmer || warmer.IsWarm(videoId);

    public Task WarmAsync(string videoId, CancellationToken ct) =>
        !SpokenIds.IsSpoken(videoId) && inner is IStreamWarmer warmer ? warmer.WarmAsync(videoId, ct) : Task.CompletedTask;

    public bool IsAvailableOffline(string videoId) =>
        SpokenIds.IsSpoken(videoId)
            ? sources.For(videoId)?.IsAvailableOffline(videoId) == true
            : inner is IOfflineAvailability offline && offline.IsAvailableOffline(videoId);
}
