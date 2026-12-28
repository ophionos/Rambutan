using Rambutan.Core.Models;
using Rambutan.Core.Spoken;

namespace Rambutan.Core.Playback;

public enum SleepMode
{
    Off,
    /// <summary>At a time.</summary>
    Time,
    EndOfTrack,
    /// <summary>At the end of the chapter that plays; without chapters, of the track.</summary>
    EndOfChapter,
}

/// <summary>
/// Pauses playback after a while, or once the current track or chapter ends. It
/// turns itself off when it has, and it isn't kept between runs. Its members may be
/// used from any thread; <see cref="Changed"/> is raised on whichever caused it.
/// </summary>
public sealed class SleepTimer : IDisposable
{
    /// <summary>How long the sound takes to go down at the end of the time.</summary>
    public static readonly TimeSpan Fade = TimeSpan.FromSeconds(8);

    /// <summary>A longer step over the chapter's end was a seek, not its end.</summary>
    private static readonly TimeSpan SeekSlack = TimeSpan.FromSeconds(4);

    private readonly PlaybackCoordinator _coordinator;
    private readonly TimeProvider _clock;
    private readonly ITimer _timer;
    private readonly Lock _gate = new();
    private SleepMode _mode;
    private DateTimeOffset _until;
    private CancellationTokenSource? _fading;
    private TimeSpan? _chapterEnd;
    private TimeSpan _lastPosition;

    public SleepTimer(PlaybackCoordinator coordinator, TimeProvider? clock = null)
    {
        _coordinator = coordinator;
        _clock = clock ?? TimeProvider.System;
        _timer = _clock.CreateTimer(_ => _ = OnTimeAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        coordinator.StoppedAfterCurrent += OnStoppedAfterCurrent;
        coordinator.ProgressChanged += OnProgress;
        coordinator.NowPlayingChanged += OnNowPlayingChanged;
    }

    public event Action? Changed;

    public SleepMode Mode
    {
        get { lock (_gate) return _mode; }
    }

    /// <summary>What is left of the time; null in the other modes.</summary>
    public TimeSpan? Remaining
    {
        get
        {
            lock (_gate)
            {
                if (_mode != SleepMode.Time)
                    return null;
                var left = _until - _clock.GetUtcNow();
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }
    }

    public void SleepAfter(TimeSpan time)
    {
        lock (_gate)
        {
            Clear();
            _mode = SleepMode.Time;
            _until = _clock.GetUtcNow() + time;
            _timer.Change(time, Timeout.InfiniteTimeSpan);
        }
        _coordinator.StopAfterCurrent = false;
        Changed?.Invoke();
    }

    public void SleepAtEndOfTrack()
    {
        lock (_gate)
        {
            Clear();
            _mode = SleepMode.EndOfTrack;
        }
        _coordinator.StopAfterCurrent = true;
        Changed?.Invoke();
    }

    public void SleepAtEndOfChapter()
    {
        lock (_gate)
        {
            Clear();
            _mode = SleepMode.EndOfChapter;
        }
        // In the last chapter the track ends first.
        _coordinator.StopAfterCurrent = true;
        Changed?.Invoke();
    }

    public void Off()
    {
        lock (_gate)
        {
            if (_mode == SleepMode.Off)
                return;
            Clear();
        }
        _coordinator.StopAfterCurrent = false;
        Changed?.Invoke();
    }

    /// <summary>Under the lock. Ends a fade that is under way, too.</summary>
    private void Clear()
    {
        _mode = SleepMode.Off;
        _chapterEnd = null;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _fading?.Cancel();
        _fading = null;
    }

    private async Task OnTimeAsync()
    {
        CancellationTokenSource fading;
        lock (_gate)
        {
            if (_mode != SleepMode.Time || _fading is not null)
                return;
            _fading = fading = new CancellationTokenSource();
        }

        await _coordinator.FadeOutAndPauseAsync(Fade, fading.Token);

        lock (_gate)
        {
            if (!ReferenceEquals(_fading, fading))
                return;
            Clear();
        }
        Changed?.Invoke();
    }

    private void OnStoppedAfterCurrent()
    {
        lock (_gate)
            Clear();
        Changed?.Invoke();
    }

    private void OnNowPlayingChanged(TrackInfo? track)
    {
        lock (_gate)
            _chapterEnd = null;
    }

    private void OnProgress(PlaybackProgress progress)
    {
        lock (_gate)
        {
            if (_mode != SleepMode.EndOfChapter)
                return;
        }

        if (_coordinator.NowPlaying is not { } track)
            return;
        var chapters = _coordinator.Spoken?.ChaptersOf(track) ?? [];
        var next = Chapters.Next(chapters, progress.Position);
        lock (_gate)
        {
            if (_mode != SleepMode.EndOfChapter)
                return;
            var ended = _chapterEnd is { } end && progress.Position >= end && progress.Position - _lastPosition < SeekSlack;
            _lastPosition = progress.Position;
            if (!ended)
            {
                _chapterEnd = next;
                return;
            }
            Clear();
        }
        _coordinator.Pause();
        _coordinator.StopAfterCurrent = false;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _coordinator.StoppedAfterCurrent -= OnStoppedAfterCurrent;
        _coordinator.ProgressChanged -= OnProgress;
        _coordinator.NowPlayingChanged -= OnNowPlayingChanged;
        _timer.Dispose();
    }
}
