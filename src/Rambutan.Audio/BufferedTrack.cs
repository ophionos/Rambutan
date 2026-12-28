using Rambutan.Core.Diagnostics;
using Rambutan.Core.Playback;

namespace Rambutan.Audio;

/// <summary>
/// One playable decode chain: a decode thread pumping an <see cref="FfmpegDecoder"/>
/// into a ring buffer. Constructing one and letting it fill IS the gapless preload
/// — the next track is network-fetched, decoded, and buffered before the
/// device callback ever touches it.
/// </summary>
public sealed class BufferedTrack : IDisposable
{
    private const int BufferSeconds = 10;
    private const int DecodeChunkSamples = 8192;

    private readonly FloatRingBuffer _ring =
        new(FfmpegDecoder.SampleRate * FfmpegDecoder.Channels * BufferSeconds);
    private readonly Thread? _thread;
    private readonly TimeSpan _startOffset;
    private volatile Exception? _decodeError;
    private volatile bool _decoderReady;
    private FfmpegDecoder? _decoder;

    private readonly float _gain;
    private readonly TimeSpan? _segmentsDuration;
    private double _speed = 1.0;

    // Made at the first speed other than 1, so a song never carries its buffers.
    private TimeStretcher? _stretcher;

    /// <param name="speed">How fast it plays, the pitch kept; see <see cref="Speed"/>.</param>
    /// <param name="segments">The files that make up one long recording, played one
    /// after the other on one timeline; <paramref name="url"/> is then unused.</param>
    /// <param name="headers">Extra HTTP request headers.</param>
    public BufferedTrack(
        string url, string displayName, TimeSpan? seekTo = null, float gain = 1f, double speed = 1.0,
        IReadOnlyList<MediaSegment>? segments = null, IReadOnlyDictionary<string, string>? headers = null)
    {
        DisplayName = displayName;
        _gain = gain;
        Speed = speed;
        _startOffset = seekTo ?? TimeSpan.Zero;
        if (segments is { Count: > 0 })
            _segmentsDuration = segments[^1].Start + segments[^1].Duration;
        _thread = new Thread(() => DecodeLoop(url, seekTo, segments, headers))
        {
            IsBackground = true,
            Name = $"audio-decode {displayName}",
        };
        _thread.Start();
    }

    /// <summary>
    /// A track over samples already in hand, with no decoder or thread: the
    /// samples go straight into the ring, so a test drives the mixer
    /// deterministically. <paramref name="complete"/> false leaves the track
    /// open, as a stream that has not ended yet.
    /// </summary>
    internal BufferedTrack(string displayName, ReadOnlySpan<float> samples, bool complete = true, float gain = 1f)
    {
        if (samples.Length > _ring.Capacity)
            throw new ArgumentOutOfRangeException(nameof(samples), "more samples than the ring holds");
        DisplayName = displayName;
        _gain = gain;
        _ring.Write(samples);
        if (complete)
            _ring.Complete();
    }

    public string DisplayName { get; }

    /// <summary>Non-null when the decode thread died; the track reads as ended.</summary>
    public Exception? Error => _decodeError;

    /// <summary>How fast the track plays, its pitch kept: 1 is as recorded. May
    /// change while it plays; it takes effect at once.</summary>
    public double Speed
    {
        get => Volatile.Read(ref _speed);
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, TimeStretcher.MinSpeed, TimeStretcher.MaxSpeed) : 1.0;
            // Not in Read: the device callback must not allocate.
            if (clamped != 1.0 && Volatile.Read(ref _stretcher) is null)
                Volatile.Write(ref _stretcher, new TimeStretcher());
            Volatile.Write(ref _speed, clamped);
        }
    }

    /// <summary>Playback position in the recording's own time: samples handed to the
    /// device (at the speed they were recorded), plus the seek offset.</summary>
    public TimeSpan Position => _startOffset + TimeSpan.FromSeconds(
        Math.Max(0, _ring.TotalRead - (Volatile.Read(ref _stretcher)?.HeldSamples ?? 0))
        / (double)(FfmpegDecoder.SampleRate * FfmpegDecoder.Channels));

    public TimeSpan? Duration => _segmentsDuration ?? (_decoderReady ? _decoder?.Duration : null);
    public string? CodecName => _decoderReady ? _decoder?.CodecName : null;
    public int BufferedSamples => _ring.Count;
    public bool Ended => _ring.IsCompleted && (Volatile.Read(ref _stretcher)?.IsEmpty ?? true);

    /// <summary>
    /// Non-blocking read for the device callback. Returns samples written; never
    /// throws (a decode fault must not take down the audio thread — check
    /// <see cref="Error"/> from a control thread instead). Applies the track's
    /// normalization gain, so every mixer path — solo, gapless handover,
    /// crossfade — reads level-matched samples.
    /// </summary>
    public int Read(Span<float> destination)
    {
        var speed = Speed;
        var read = 0;
        if (Volatile.Read(ref _stretcher) is { } stretcher && (speed != 1.0 || !stretcher.IsEmpty))
            read = stretcher.Read(_ring, destination, speed);
        if (speed == 1.0 && read < destination.Length)
            read += _ring.Read(destination[read..]);
        if (_gain != 1f)
        {
            for (var i = 0; i < read; i++)
                destination[i] *= _gain;
        }

        return read;
    }

    /// <summary>Waits until at least <paramref name="ahead"/> of audio is buffered (or the decoder has finished).</summary>
    public async Task PrebufferAsync(TimeSpan ahead, CancellationToken ct = default)
    {
        var target = Math.Min(
            (int)(ahead.TotalSeconds * FfmpegDecoder.SampleRate * FfmpegDecoder.Channels),
            _ring.Capacity);

        // IsClosed, not IsCompleted: a track shorter than the target is all in
        // the ring once decoded, and IsCompleted waits for the ring to drain.
        while (_ring.Count < target && !_ring.IsClosed)
        {
            ThrowIfFaulted();
            await Task.Delay(25, ct);
        }

        // A decoder that dies instantly completes the ring before the loop runs
        // once, so the fault must be re-checked on the way out — otherwise this
        // reports success and the caller plays a silent, already-ended track.
        ThrowIfFaulted();
    }

    private void ThrowIfFaulted()
    {
        if (_decodeError is { } error)
        {
            // Preserve the open-vs-decode distinction across the thread boundary —
            // the coordinator retries open failures with a freshly resolved URL.
            throw error is StreamOpenException
                ? new StreamOpenException($"prebuffer of '{DisplayName}' failed: {error.Message}", error)
                : new FfmpegException($"prebuffer of '{DisplayName}' failed: {error.Message}");
        }
    }

    private void DecodeLoop(
        string url, TimeSpan? seekTo, IReadOnlyList<MediaSegment>? segments,
        IReadOnlyDictionary<string, string>? headers)
    {
        try
        {
            if (segments is not { Count: > 0 })
            {
                Decode(url, seekTo, headers);
                return;
            }

            var start = seekTo ?? TimeSpan.Zero;
            var first = MediaSegment.IndexAt(segments, start);
            var written = 0L;
            for (var i = first; i < segments.Count && !_ring.IsClosed; i++)
            {
                var segment = segments[i];
                written += Decode(segment.Url, i == first ? start - segment.Start : null, headers);
                if (i + 1 < segments.Count)
                    written += PadTo(segments[i + 1].Start - start, written, segment);
            }
        }
        catch (Exception ex)
        {
            _decodeError = ex;
        }
        finally
        {
            _ring.Complete();
        }
    }

    /// <summary>
    /// Silence for a file that ended a little before the timeline says it does.
    /// Without it each file's rounding would add up, and by the end of a book of a
    /// hundred files the position would be seconds off the chapters.
    /// </summary>
    private long PadTo(TimeSpan boundary, long written, MediaSegment segment)
    {
        const int perSecond = FfmpegDecoder.SampleRate * FfmpegDecoder.Channels;
        var missing = (long)(boundary.TotalSeconds * FfmpegDecoder.SampleRate) * FfmpegDecoder.Channels - written;
        // A seek or another track closes the ring mid-file; that file didn't end early.
        if (missing <= 0 || _ring.IsClosed)
            return 0;
        if (missing > 2 * perSecond)
            AppLog.Write("audio", $"a file of '{DisplayName}' ended {missing / perSecond} s before its listed {segment.Duration}");
        var padding = Math.Min(missing, 2 * perSecond);
        Span<float> silence = stackalloc float[DecodeChunkSamples];
        silence.Clear();
        for (var left = padding; left > 0 && !_ring.IsClosed; left -= silence.Length)
            _ring.Write(silence[..(int)Math.Min(left, silence.Length)]);
        return padding;
    }

    /// <returns>The samples written to the ring.</returns>
    private long Decode(string url, TimeSpan? seekTo, IReadOnlyDictionary<string, string>? headers)
    {
        FfmpegDecoder decoder;
        try
        {
            decoder = new FfmpegDecoder(url, seekTo, headers);
        }
        catch (Exception ex)
        {
            throw new StreamOpenException(ex.Message, ex);
        }

        using var _ = decoder;
        _decoder = decoder;
        _decoderReady = true;

        var written = 0L;
        Span<float> chunk = stackalloc float[DecodeChunkSamples];
        while (true)
        {
            var read = decoder.Read(chunk);
            if (read == 0)
                return written;
            _ring.Write(chunk[..read]);
            written += read;

            // A closed ring drops writes instead of blocking, so without this
            // check an abandoned track would keep downloading to the very end.
            if (_ring.IsClosed)
                return written;
        }
    }

    public void Dispose()
    {
        // Unblocks the writer; the background decode thread exits on its own.
        _ring.Complete();
    }
}
