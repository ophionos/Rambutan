using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Web;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Models;
using Rambutan.Core.Settings;

namespace Rambutan.Streams;

public sealed record ResolvedStream
{
    public required string VideoId { get; init; }
    public required string Url { get; init; }
    public required string Itag { get; init; }
    public required string AudioCodec { get; init; }
    public double? AverageBitrateKbps { get; init; }
    public double? LoudnessDb { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }

    /// <summary>When googlevideo starts serving the URL: some clients' URLs answer
    /// 403 from the first byte for the seconds an ad would take. Null when at once.</summary>
    public DateTimeOffset? AvailableAtUtc { get; init; }

    public AudioQuality Quality { get; init; }

    public bool IsUsable(TimeSpan margin) =>
        DateTimeOffset.UtcNow + margin < ExpiresAtUtc;
}

/// <summary>
/// Resolves videoId → googlevideo audio URL via yt-dlp under the user's quality
/// preference, Opus preferred with AAC fallback, with expiry-aware
/// caching of resolved URLs.
/// <para>
/// yt-dlp has two ways to a URL. Without a JavaScript runtime it answers sooner, but
/// googlevideo cuts some of those URLs off after their first megabyte (about one in
/// four when measured). With one (<see cref="DenoManager"/>) none were cut off, but
/// the run takes longer and the URL is served only from
/// <see cref="ResolvedStream.AvailableAtUtc"/>. So a play goes without first and
/// takes the runtime when it must resolve again; the next track and a download,
/// which have time, take it from the start.
/// </para>
/// </summary>
public sealed partial class StreamResolver
{
    /// <summary>yt-dlp's format selector for a quality tier: Opus first, then AAC
    /// (mp4a), then whatever audio is offered.</summary>
    internal static string FormatSelector(AudioQuality quality) => quality switch
    {
        AudioQuality.DataSaver => "worstaudio[acodec^=opus]/worstaudio[acodec^=mp4a]/worstaudio",
        _ => "bestaudio[acodec^=opus]/bestaudio[acodec^=mp4a]/bestaudio",
    };

    // Googlevideo URLs live ~6h; refresh well before the edge stops serving ranges.
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(10);

    /// <summary>The longest wait for a resolved URL that a play accepts: past it, a
    /// run without the runtime usually answers sooner.</summary>
    internal static readonly TimeSpan MaxPlayWait = TimeSpan.FromSeconds(4);

    // Measured waits end within 20 s. A longer one is a clock that moved: try the URL.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    private readonly YtDlpManager? _ytDlp;
    private readonly DenoManager? _deno;
    private readonly Func<string, AudioQuality, bool, CancellationToken, Task<ResolvedStream>> _resolve;
    private readonly Func<AudioQuality> _quality;
    private readonly ConcurrentDictionary<string, ResolvedStream> _cache = new();
    private readonly Dictionary<(string VideoId, bool WithRuntime), SharedRun> _pending = [];
    private readonly object _sync = new();

    /// <param name="quality">The live preference, read at each resolution.</param>
    /// <param name="deno">Null, or not installed yet: every run goes without a runtime.</param>
    public StreamResolver(YtDlpManager ytDlp, Func<AudioQuality>? quality = null, DenoManager? deno = null)
    {
        _ytDlp = ytDlp;
        _deno = deno;
        _resolve = ResolveCoreAsync;
        _quality = quality ?? (() => AudioQuality.High);
    }

    /// <summary>For tests: resolution without yt-dlp.</summary>
    internal StreamResolver(
        Func<string, AudioQuality, CancellationToken, Task<ResolvedStream>> resolve,
        Func<AudioQuality>? quality = null)
        : this((id, tier, _, ct) => resolve(id, tier, ct), quality)
    {
    }

    /// <summary>For tests: resolution without yt-dlp, told whether the run is to use
    /// the JavaScript runtime.</summary>
    internal StreamResolver(
        Func<string, AudioQuality, bool, CancellationToken, Task<ResolvedStream>> resolve,
        Func<AudioQuality>? quality = null)
    {
        _resolve = resolve;
        _quality = quality ?? (() => AudioQuality.High);
    }

    /// <summary>
    /// One yt-dlp run shared by everyone asking for the same video. It is cancelled
    /// only when every caller waiting on it has given up: a hover warm-up abandoned
    /// after the user clicked play must not kill the run the play is waiting on.
    /// </summary>
    private sealed class SharedRun(CancellationTokenSource cts)
    {
        public CancellationTokenSource Cts { get; } = cts;
        public Task<ResolvedStream> Task { get; set; } = null!;
        public int Waiters { get; set; }
    }

    private static readonly HttpClient Http = new();

    /// <summary>For tests: whether googlevideo cuts a URL off after its start.</summary>
    internal Func<string, CancellationToken, Task<bool>> CutOffCheck { get; init; } =
        (url, ct) => CutOffProbe.IsCutOffAsync(Http, url, ct);

    /// <summary>For tests: waits until a URL is served.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public AudioQuality Quality => _quality();

    /// <summary>True when a URL for this video, under the current quality preference,
    /// is cached and a play would take it (warming skips it).</summary>
    public bool IsResolved(string videoId) => TryGetCached(videoId, _quality(), MaxPlayWait) is not null;

    private ResolvedStream? TryGetCached(string videoId, AudioQuality quality, TimeSpan maxWait) =>
        _cache.TryGetValue(videoId, out var cached) && cached.Quality == quality &&
        cached.IsUsable(ExpiryMargin) && WaitFor(cached) <= maxWait
            ? cached
            : null;

    private static TimeSpan WaitFor(ResolvedStream stream) =>
        stream.AvailableAtUtc is { } at && at - DateTimeOffset.UtcNow is { Ticks: > 0 } wait
            ? (wait < MaxWait ? wait : MaxWait)
            : TimeSpan.Zero;

    /// <summary>
    /// Resolves for a play somebody waits for: without the runtime, unless
    /// <paramref name="bypassCache"/> says the URL that gave didn't play. When the
    /// runtime's URL is then served only after a long wait, a second run without it
    /// goes on beside the wait. Returns once googlevideo serves the URL.
    /// </summary>
    public Task<ResolvedStream> ResolveAsync(
        string videoId, bool bypassCache = false, CancellationToken ct = default) =>
        ResolveServedAsync(videoId, bypassCache, withRuntime: bypassCache, MaxPlayWait, ct);

    /// <summary>Resolves for a play still to come or a download, which have time for the runtime.
    /// Returns once googlevideo serves the URL.</summary>
    public Task<ResolvedStream> ResolveNextAsync(string videoId, CancellationToken ct = default) =>
        ResolveServedAsync(videoId, bypassCache: false, withRuntime: true, MaxWait, ct);

    // The wait is each caller's own and comes after the URL is cached: one that
    // gives up during it leaves the URL to the next.
    private async Task<ResolvedStream> ResolveServedAsync(
        string videoId, bool bypassCache, bool withRuntime, TimeSpan maxCachedWait, CancellationToken ct)
    {
        var stream = await ResolveUrlAsync(videoId, bypassCache, withRuntime, maxCachedWait, ct);
        if (WaitFor(stream) is not { Ticks: > 0 } wait)
            return stream;
        if (bypassCache && wait > MaxPlayWait)
            return await ServedFirstAsync(stream, wait, ct);
        await Delay(wait, ct);
        return stream;
    }

    /// <summary>The first to be ready: <paramref name="waiting"/> once its wait ends,
    /// or a new URL without the runtime that googlevideo serves whole.</summary>
    private async Task<ResolvedStream> ServedFirstAsync(
        ResolvedStream waiting, TimeSpan wait, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var served = Delay(wait, cts.Token);
        var again = TryWithoutRuntimeAsync(waiting.VideoId, waiting.Quality, cts.Token);
        try
        {
            if (await Task.WhenAny(served, again) == again && await again is { } stream)
            {
                _cache[stream.VideoId] = stream;
                return stream;
            }
            await served;
            return waiting;
        }
        finally
        {
            cts.Cancel();
        }
    }

    /// <summary>Null when the run failed, was cancelled, or gave a URL that is cut
    /// off. Never throws.</summary>
    private async Task<ResolvedStream?> TryWithoutRuntimeAsync(
        string videoId, AudioQuality quality, CancellationToken ct)
    {
        try
        {
            var stream = await _resolve(videoId, quality, false, ct);
            return await CutOffCheck(stream.Url, ct) ? null : stream;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            AppLog.Write("streams", $"second run of {videoId} without the runtime failed: {ex.Message}");
            return null;
        }
    }

    private async Task<ResolvedStream> ResolveUrlAsync(
        string videoId, bool bypassCache, bool withRuntime, TimeSpan maxCachedWait, CancellationToken ct)
    {
        // yt-dlp gets the id inside a music.youtube.com URL.
        YouTubeIds.Require(videoId);
        var quality = _quality();
        if (bypassCache)
            return await ResolveAndCacheAsync(videoId, quality, withRuntime, ct);

        if (TryGetCached(videoId, quality, maxCachedWait) is { } cached)
            return cached;

        // Coalesce concurrent resolves of the same video into one yt-dlp run; a play
        // doesn't join the slower run with the runtime.
        var key = (videoId, withRuntime);
        SharedRun run;
        lock (_sync)
        {
            if (!_pending.TryGetValue(key, out run!) || run.Cts.IsCancellationRequested)
            {
                run = new SharedRun(new CancellationTokenSource());
                run.Task = ResolveAndCacheAsync(videoId, quality, withRuntime, run.Cts.Token);
                _pending[key] = run;
                var started = run;
                _ = run.Task.ContinueWith(t =>
                {
                    // Observed here: a run every caller abandoned may still fault.
                    _ = t.Exception;
                    lock (_sync)
                    {
                        if (_pending.TryGetValue(key, out var current) && current == started)
                            _pending.Remove(key);
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            run.Waiters++;
        }

        try
        {
            return await run.Task.WaitAsync(ct);
        }
        finally
        {
            lock (_sync)
            {
                if (--run.Waiters == 0 && !run.Task.IsCompleted)
                    run.Cts.Cancel();
            }
        }
    }

    private async Task<ResolvedStream> ResolveAndCacheAsync(
        string videoId, AudioQuality quality, bool withRuntime, CancellationToken ct)
    {
        var resolved = await _resolve(videoId, quality, withRuntime, ct);
        _cache[videoId] = resolved;
        EvictExpired();
        return resolved;
    }

    /// <param name="runtime">Deno's path. Null turns every runtime off: yt-dlp would
    /// otherwise use a Deno it finds on the PATH, and with it the slower way.</param>
    internal static IReadOnlyList<string> Arguments(string videoId, AudioQuality quality, string? runtime) =>
    [
        "--no-playlist", "--no-warnings", "--quiet",
        "--no-js-runtimes", .. (runtime is null ? (string[])[] : ["--js-runtimes", $"deno:{runtime}"]),
        "-f", FormatSelector(quality),
        "--print", "%(url)s\t%(format_id)s\t%(acodec)s\t%(abr)s\t%(available_at)s",
        "--write-pages",
        $"https://music.youtube.com/watch?v={videoId}",
    ];

    /// <summary>Reads the line <see cref="Arguments"/> asks for; yt-dlp prints NA for
    /// a field it doesn't have.</summary>
    /// <exception cref="StreamResolutionException">It isn't such a line.</exception>
    internal static ResolvedStream ParseOutput(
        string videoId, AudioQuality quality, string output, double? loudnessDb)
    {
        var fields = output.Trim().Split('\t');
        if (fields.Length < 3 || !Uri.IsWellFormedUriString(fields[0], UriKind.Absolute))
            throw new StreamResolutionException(videoId, $"unexpected yt-dlp output: {output}");

        return new ResolvedStream
        {
            VideoId = videoId,
            Url = fields[0],
            Itag = fields[1],
            AudioCodec = fields[2],
            AverageBitrateKbps = Number(3),
            LoudnessDb = loudnessDb,
            ExpiresAtUtc = ParseExpiry(fields[0]),
            AvailableAtUtc = Number(4) is { } at and > 0 and < 1e11
                ? DateTimeOffset.UnixEpoch.AddSeconds(at)
                : null,
            Quality = quality,
        };

        double? Number(int index) =>
            fields.Length > index &&
            double.TryParse(fields[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }

    private async Task<ResolvedStream> ResolveCoreAsync(
        string videoId, AudioQuality quality, bool withRuntime, CancellationToken ct)
    {
        var binary = await _ytDlp!.EnsureAsync(ct);

        // yt-dlp's info dict has no loudness field, but the raw player response
        // it fetches anyway does — --write-pages dumps it, and parsing that keeps
        // loudness inside the yt-dlp boundary (raw InnerTube player calls are
        // login/signature-gated; yt-dlp absorbs those countermeasures).
        // The dumps land in the process working directory: in simulate mode
        // --paths is unreliable (a drive-letter colon breaks its key:value
        // parse), so the run gets a private cwd instead.
        var pagesDir = Path.Combine(
            Path.GetTempPath(), "rambutan-pages", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pagesDir);

        try
        {
            var runtime = withRuntime ? _deno?.InstalledPath : null;
            var started = Stopwatch.GetTimestamp();
            var result = await ProcessRunner.RunAsync(
                binary, Arguments(videoId, quality, runtime), ct, workingDirectory: pagesDir);
            var took = Stopwatch.GetElapsedTime(started).TotalSeconds;

            if (result.ExitCode != 0)
                throw new StreamResolutionException(videoId, result.StdErr.Trim());

            var stream = ParseOutput(videoId, quality, result.StdOut, TryReadLoudness(pagesDir));
            AppLog.Write("streams", string.Create(CultureInfo.InvariantCulture,
                $"resolved {videoId} in {took:0.0} s {(runtime is null ? "without" : "with")} Deno, served in {WaitFor(stream).TotalSeconds:0.0} s"));
            return stream;
        }
        finally
        {
            try
            {
                Directory.Delete(pagesDir, recursive: true);
            }
            catch
            {
                // Leftover dumps in the OS temp dir are harmless.
            }
        }
    }

    /// <summary>
    /// Harvests loudnessDb from the player-response page dump. Best-effort by
    /// design: --write-pages is a debug feature, so any change in its naming or
    /// shape degrades to "no normalization", never to a failed resolve.
    /// </summary>
    private static double? TryReadLoudness(string pagesDir)
    {
        const long maxDumpBytes = 8 << 20;
        try
        {
            foreach (var file in Directory.EnumerateFiles(pagesDir, "*youtubei_v1_player*"))
            {
                if (new FileInfo(file).Length > maxDumpBytes)
                    continue;
                if (ParseLoudnessDb(File.ReadAllText(file)) is { } loudness)
                    return loudness;
            }
        }
        catch
        {
        }

        return null;
    }

    /// <summary>Extracts playerConfig.audioConfig.loudnessDb from a raw player response.</summary>
    internal static double? ParseLoudnessDb(string playerResponse) =>
        LoudnessRegex().Match(playerResponse) is { Success: true } match &&
        double.TryParse(
            match.Groups[1].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var db)
            ? db
            : null;

    [GeneratedRegex("\"loudnessDb\"\\s*:\\s*(-?[0-9]+(?:\\.[0-9]+)?)")]
    private static partial Regex LoudnessRegex();

    /// <summary>Long sessions accumulate one entry per played video; drop the dead ones.</summary>
    private void EvictExpired()
    {
        foreach (var entry in _cache)
            if (!entry.Value.IsUsable(TimeSpan.Zero))
                _cache.TryRemove(entry);
    }

    /// <summary>Googlevideo URLs carry their lifetime in the `expire` query parameter.</summary>
    private static DateTimeOffset ParseExpiry(string url)
    {
        var expire = HttpUtility.ParseQueryString(new Uri(url).Query)["expire"];
        return long.TryParse(expire, out var unix)
            ? DateTimeOffset.FromUnixTimeSeconds(unix)
            // Unknown scheme: assume a conservative validity window.
            : DateTimeOffset.UtcNow + TimeSpan.FromMinutes(30);
    }
}

public sealed class StreamResolutionException(string videoId, string detail)
    : Exception($"Failed to resolve stream for '{videoId}': {detail}");
