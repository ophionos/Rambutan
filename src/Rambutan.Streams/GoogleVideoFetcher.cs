using Rambutan.Core.Diagnostics;
using Rambutan.Core.Downloads;
using Rambutan.Core.Models;

namespace Rambutan.Streams;

/// <summary>
/// Fetches a download: a copy of the cached file when the audio cache already
/// holds the track at the current quality, else a ranged-chunk download of a
/// googlevideo URL resolved as the next track's is, since a download has time.
/// </summary>
public sealed class GoogleVideoFetcher : IAudioFetcher, IDisposable
{
    private readonly StreamResolver _resolver;
    private readonly AudioDiskCache? _cache;
    private readonly HttpClient _http;
    private readonly RangedFetcher _fetcher;

    public GoogleVideoFetcher(StreamResolver resolver, AudioDiskCache? cache = null)
        : this(resolver, cache, new HttpClient())
    {
    }

    /// <summary>For tests: downloads through <paramref name="http"/>.</summary>
    internal GoogleVideoFetcher(StreamResolver resolver, AudioDiskCache? cache, HttpClient http)
    {
        _resolver = resolver;
        _cache = cache;
        _http = http;
        _fetcher = new RangedFetcher(http);
    }

    public async Task<FetchedAudio> FetchAsync(
        TrackInfo track, Stream target, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var videoId = track.VideoId;
        var quality = _resolver.Quality;
        if (_cache?.TryGet(videoId, quality) is { } cached && await TryCopyAsync(cached.Path, target, progress, ct))
            return new FetchedAudio(cached.AudioCodec, Itag: null, quality, cached.LoudnessDb);

        var stream = await _resolver.ResolveNextAsync(videoId, ct);
        if (!await TryDownloadAsync(stream.Url, target, progress, ct))
        {
            // The URL may be one a play resolved earlier, which googlevideo can cut
            // off after its first megabyte. Another URL can be another encoding, so
            // the file starts over.
            AppLog.Write("downloads", $"the URL of {videoId} stopped before the end; resolving again");
            target.SetLength(0);
            target.Position = 0;
            stream = await _resolver.ResolveAsync(videoId, bypassCache: true, ct);
            if (!await TryDownloadAsync(stream.Url, target, progress, ct))
                throw new IOException("the server stopped sending the audio before the end");
        }

        return new FetchedAudio(stream.AudioCodec, stream.Itag, stream.Quality, stream.LoudnessDb);
    }

    /// <summary>False when the server stopped before the end.</summary>
    private async Task<bool> TryDownloadAsync(
        string url, Stream target, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var total = await _fetcher.FetchAsync(
            url, target, (written, length) => progress.Report(new DownloadProgress(written, length)), ct);
        return total is not null && target.Length == total;
    }

    /// <summary>False when the cached file went away or couldn't be read; the
    /// caller downloads instead.</summary>
    private static async Task<bool> TryCopyAsync(
        string path, Stream target, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        try
        {
            // Shared read: the file may be playing.
            await using var source = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            await source.CopyToAsync(target, ct);
            progress.Report(new DownloadProgress(target.Length, target.Length));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            target.SetLength(0);
            return false;
        }
    }

    public void Dispose() => _http.Dispose();
}
