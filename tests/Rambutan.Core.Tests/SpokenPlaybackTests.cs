using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Queue;
using Rambutan.Core.Settings;
using Rambutan.Core.Spoken;

namespace Rambutan.Core.Tests;

public class SpokenPlaybackTests
{
    private const string Book = "audiobook:srv:b1";
    private const string Episode = "podcast:feed:e1";

    private readonly FakeStreamSource _streams = new();
    private readonly FakeAudioPlayer _player = new();
    private readonly QueueModel _queue = new();
    private readonly PlaybackSettings _settings = new();
    private readonly Places _places = new();
    private readonly List<PlaybackNoticeKind> _notices = [];

    private sealed class Places : ISpokenPlayback
    {
        public Dictionary<string, TimeSpan> At { get; } = [];
        public List<Chapter> Chapters { get; } = [];
        public TimeSpan ResumeAt(TrackInfo track) => At.GetValueOrDefault(track.VideoId);
        public IReadOnlyList<Chapter> ChaptersOf(TrackInfo track) => Chapters;
    }

    private sealed class Radio : IRadioSource
    {
        public int Asked;

        public Task<IReadOnlyList<TrackInfo>> GetRadioAsync(string videoId, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult<IReadOnlyList<TrackInfo>>([TestTracks.Track("radio")]);
        }
    }

    private PlaybackCoordinator Create(IRadioSource? radio = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var coordinator = new PlaybackCoordinator(_streams, _player, _queue, _settings, radio, delay) { Spoken = _places };
        coordinator.Notification += n => _notices.Add(n.Kind);
        return coordinator;
    }

    private static TrackInfo[] Tracks(params string[] ids) => [.. ids.Select(id => TestTracks.Track(id))];

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public async Task ABook_GoesOnWhereItWasLeft_AndASongBegins()
    {
        _places.At[Book] = S(42);
        _places.At["t1"] = S(42);
        using var coordinator = Create();

        await coordinator.PlayQueueAsync(Tracks(Book));
        Assert.Equal(S(42), _player.Current!.StartAt);

        await coordinator.PlayQueueAsync(Tracks("t1"));
        Assert.Equal(TimeSpan.Zero, _player.Current!.StartAt);
    }

    [Fact]
    public async Task ANamedStart_WinsOverThePlaceItWasLeft_EvenTheVeryBeginning()
    {
        _places.At[Book] = S(42);
        using var coordinator = Create();

        await coordinator.PlayQueueAsync(Tracks(Book), 0, TimeSpan.Zero);

        Assert.Equal(TimeSpan.Zero, _player.Current!.StartAt);
    }

    [Fact]
    public async Task ASpokenSuccessor_IsNotArmed_AndStartsAtItsPlaceWhenItsTurnComes()
    {
        _places.At[Episode] = S(30);
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks("t1", Episode));

        _player.Raise(new PlaybackEndedEvent(_player.Current!.Key));
        await TestTracks.WaitUntilAsync(() => coordinator.NowPlaying?.VideoId == Episode);

        Assert.DoesNotContain(_player.Log, l => l.StartsWith("preload:podcast"));
        Assert.Equal(S(30), _player.Current!.StartAt);
    }

    [Fact]
    public async Task Speed_AppliesToSpeechOnly()
    {
        using var coordinator = Create();
        coordinator.SpokenSpeed = 1.5;

        await coordinator.PlayQueueAsync(Tracks("t1"));
        Assert.Equal(1.0, _player.Current!.Speed);
        coordinator.SpokenSpeed = 1.75;
        Assert.DoesNotContain(_player.Log, l => l.StartsWith("speed:"));

        await coordinator.PlayQueueAsync(Tracks(Book));
        Assert.Equal(1.75, _player.Current!.Speed);
        coordinator.SpokenSpeed = 2;
        Assert.Contains($"speed:{_player.Current.Key}=2", _player.Log);
    }

    [Theory]
    [InlineData(double.NaN, 1)]
    [InlineData(9, 3)]
    [InlineData(0.1, 0.5)]
    [InlineData(1.23, 1.25)]
    public void Speed_IsKeptInRange(double asked, double expected) =>
        Assert.Equal(expected, PlaybackSettings.ClampSpeed(asked), 5);

    [Fact]
    public async Task NextAndPrevious_MoveByChapter_ThenToTheNextInTheQueue()
    {
        _places.Chapters.AddRange([new(S(0), "One"), new(S(40), "Two"), new(S(70), "Three")]);
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks(Book, "t2"));
        _player.RaiseProgress(S(10));

        await coordinator.NextAsync();
        Assert.Contains("seek:40", _player.Log);
        await coordinator.NextAsync();
        Assert.Contains("seek:70", _player.Log);
        await coordinator.PreviousAsync();
        Assert.Equal("seek:40", _player.Log[^1]);
        await coordinator.NextAsync();
        await coordinator.NextAsync();

        Assert.Equal("t2", coordinator.NowPlaying!.VideoId);
    }

    [Fact]
    public async Task Previous_WithoutChapters_GoesALittleBack()
    {
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks(Episode));
        _player.RaiseProgress(S(60));

        await coordinator.PreviousAsync();

        Assert.Equal("seek:45", _player.Log[^1]);
    }

    [Fact]
    public async Task SpeechNeverCrossfades()
    {
        _settings.CrossfadeEnabled = true;
        _settings.CrossfadeSeconds = 8;
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks(Episode, "t2"));
        await TestTracks.WaitUntilAsync(() => _player.Next is not null);

        _player.RaiseProgress(S(95));
        await coordinator.NextAsync();

        Assert.DoesNotContain(_player.Log, l => l.StartsWith("crossfade"));
        Assert.Equal("t2", coordinator.NowPlaying!.VideoId);
    }

    [Fact]
    public async Task TheQueueEndsAfterSpeech_WithoutRadioOrANotice()
    {
        var radio = new Radio();
        using var coordinator = Create(radio);
        await coordinator.PlayQueueAsync(Tracks(Episode));
        _player.RaiseProgress(S(20));

        _player.Raise(new PlaybackEndedEvent(_player.Current!.Key));
        await TestTracks.WaitUntilAsync(() => coordinator.State == PlaybackState.Stopped);

        Assert.Equal(0, radio.Asked);
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task WithNoOutput_PlaybackStopsOnTheTrack_AndSaysSoOnce()
    {
        _player.NoOutput = true;
        using var coordinator = Create();

        await coordinator.PlayQueueAsync(Tracks("t1", "t2", "t3"));

        Assert.Equal(PlaybackState.Stopped, coordinator.State);
        Assert.Equal(0, _queue.CurrentIndex);
        Assert.Equal([PlaybackNoticeKind.OutputUnavailable], _notices);

        _player.NoOutput = false;
        coordinator.TogglePlayPause();
        await TestTracks.WaitUntilAsync(() => coordinator.NowPlaying?.VideoId == "t1");
    }

    [Fact]
    public async Task ASeekOnAnExpiredUrl_ResolvesAgain_AndLandsThere_StillPaused()
    {
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks("t1"));
        coordinator.Pause();
        var first = _player.Current!.Key;
        _player.FailSeekOpen = true;

        await coordinator.SeekAsync(S(50));

        Assert.NotEqual(first, _player.Current!.Key);
        Assert.Equal(S(50), _player.Current.StartAt);
        Assert.Equal(PlaybackState.Paused, coordinator.State);
        Assert.Equal("pause", _player.Log[^1]);
    }

    [Fact]
    public async Task ARecoveredBook_ThatPlayedOn_RecoversAgain_ButNotTwiceInARow()
    {
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks(Book, "t2"));

        foreach (var at in new[] { 10.0, 60.0 })
        {
            _player.RaiseProgress(S(at));
            var key = _player.Current!.Key;
            _player.Raise(new PlayerFaultedEvent(key, "401"));
            await TestTracks.WaitUntilAsync(() => _player.Current!.Key != key);
            Assert.Equal(Book, coordinator.NowPlaying!.VideoId);
            Assert.Equal(S(at), _player.Current!.StartAt);
        }

        _player.Raise(new PlayerFaultedEvent(_player.Current!.Key, "401"));
        await TestTracks.WaitUntilAsync(() => coordinator.NowPlaying?.VideoId == "t2");
    }

    // ---- Stopping after the current track, and the sleep timer ----

    [Fact]
    public async Task StopAfterCurrent_StopsWithTheQueueOnTheNextTrack()
    {
        using var coordinator = Create(new Radio());
        await coordinator.PlayQueueAsync(Tracks("t1", "t2"));
        await TestTracks.WaitUntilAsync(() => _player.Next is not null);

        coordinator.StopAfterCurrent = true;
        Assert.Null(_player.Next);
        _player.Raise(new PlaybackEndedEvent(_player.Current!.Key));
        await TestTracks.WaitUntilAsync(() => coordinator.State == PlaybackState.Stopped);

        Assert.Equal(1, _queue.CurrentIndex);
        Assert.False(coordinator.StopAfterCurrent);
    }

    [Fact]
    public async Task StopAfterCurrent_TakenBack_ArmsTheNextTrackAgain()
    {
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks("t1", "t2"));
        await TestTracks.WaitUntilAsync(() => _player.Next is not null);
        coordinator.StopAfterCurrent = true;

        coordinator.StopAfterCurrent = false;

        await TestTracks.WaitUntilAsync(() => _player.Next is not null);
    }

    [Fact]
    public async Task StopAfterCurrent_LosingToTheHandover_PausesTheTrackThatStarted()
    {
        using var coordinator = Create();
        await coordinator.PlayQueueAsync(Tracks("t1", "t2"));
        await TestTracks.WaitUntilAsync(() => _player.Next is not null);
        var armed = _player.Next!.Key;

        coordinator.StopAfterCurrent = true;
        _player.Raise(new TrackPromotedEvent(armed));

        Assert.Equal("t2", coordinator.NowPlaying!.VideoId);
        Assert.Equal(PlaybackState.Paused, coordinator.State);
        Assert.False(coordinator.StopAfterCurrent);
    }

    [Fact]
    public async Task TheFade_TurnsDown_Pauses_AndPutsTheVolumeBack()
    {
        _settings.Volume = 0.8;
        var heard = new List<double>();
        using var coordinator = Create(delay: (_, _) => { heard.Add(_player.Volume); return Task.CompletedTask; });
        await coordinator.PlayQueueAsync(Tracks("t1"));
        heard.Clear();

        Assert.True(await coordinator.FadeOutAndPauseAsync(S(1)));

        Assert.Equal(heard.OrderDescending(), heard);
        Assert.True(heard[^1] < 0.05);
        Assert.Equal(0.8, _player.Volume);
        Assert.Equal(0.8, coordinator.Volume);
        Assert.Equal(PlaybackState.Paused, coordinator.State);
    }

    [Fact]
    public async Task ACommandDuringTheFade_KeepsPlaying_AtFullVolume()
    {
        PlaybackCoordinator? playing = null;
        var steps = 0;
        using var coordinator = Create(delay: async (_, _) =>
        {
            if (++steps == 3)
                await playing!.NextAsync();
        });
        playing = coordinator;
        await coordinator.PlayQueueAsync(Tracks("t1", "t2"));

        Assert.False(await coordinator.FadeOutAndPauseAsync(S(1)));

        Assert.Equal(1.0, _player.Volume);
        Assert.Equal(PlaybackState.Playing, coordinator.State);
    }

    [Fact]
    public async Task SleepAfter_PausesWhenTheTimeIsUp_AndTurnsItselfOff()
    {
        var clock = new ManualTime();
        using var coordinator = Create(delay: (_, _) => Task.CompletedTask);
        using var sleep = new SleepTimer(coordinator, clock);
        await coordinator.PlayQueueAsync(Tracks("t1"));

        sleep.SleepAfter(TimeSpan.FromMinutes(15));
        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(TimeSpan.FromMinutes(1), sleep.Remaining);
        Assert.Equal(PlaybackState.Playing, coordinator.State);
        clock.Advance(TimeSpan.FromMinutes(1));

        await TestTracks.WaitUntilAsync(() => sleep.Mode == SleepMode.Off);
        Assert.Equal(PlaybackState.Paused, coordinator.State);
    }

    [Fact]
    public async Task SleepTurnedOff_LeavesPlaybackAlone()
    {
        var clock = new ManualTime();
        using var coordinator = Create(delay: (_, _) => Task.CompletedTask);
        using var sleep = new SleepTimer(coordinator, clock);
        await coordinator.PlayQueueAsync(Tracks("t1"));
        sleep.SleepAfter(TimeSpan.FromMinutes(15));

        sleep.Off();
        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(PlaybackState.Playing, coordinator.State);
        Assert.Null(sleep.Remaining);
    }

    [Fact]
    public async Task SleepAtTheChaptersEnd_PausesThere_ButNotWhenASeekLeavesIt()
    {
        _places.Chapters.AddRange([new(S(0), "One"), new(S(40), "Two"), new(S(70), "Three")]);
        using var coordinator = Create();
        using var sleep = new SleepTimer(coordinator);
        await coordinator.PlayQueueAsync(Tracks(Book));
        sleep.SleepAtEndOfChapter();
        _player.RaiseProgress(S(20));

        await coordinator.NextAsync();
        _player.RaiseProgress(S(40.5));
        Assert.Equal(PlaybackState.Playing, coordinator.State);

        _player.RaiseProgress(S(69.5));
        _player.RaiseProgress(S(70.1));
        Assert.Equal(PlaybackState.Paused, coordinator.State);
        Assert.Equal(SleepMode.Off, sleep.Mode);
        Assert.False(coordinator.StopAfterCurrent);
    }

    [Theory]
    [InlineData("podcast:feed:guid:with:colons", "feed", "guid:with:colons")]
    [InlineData("audiobook:abc:li_1", "abc", "li_1")]
    public void TheIdsParts(string id, string source, string item) =>
        Assert.Equal((source, item), SpokenIds.Parts(id));

    [Theory]
    [InlineData("dQw4w9WgXcQ")]
    [InlineData("local:3")]
    [InlineData("podcast:")]
    [InlineData("podcast:feed:")]
    [InlineData("audiobook::x")]
    [InlineData(null)]
    public void NotASpokenId_HasNoParts(string? id) => Assert.Null(SpokenIds.Parts(id));

    [Fact]
    public void ASpokenId_IsNeverAYouTubeId() =>
        Assert.False(YouTubeIds.IsVideoId(SpokenIds.Podcast("a", "b")) || YouTubeIds.IsVideoId(SpokenIds.Audiobook("a", "b")));

    [Fact]
    public void TheSegmentOfAPosition()
    {
        MediaSegment[] files = [new("a", S(0), S(10)), new("b", S(10), S(10)), new("c", S(20), S(5))];
        Assert.Equal(0, MediaSegment.IndexAt(files, S(-1)));
        Assert.Equal(1, MediaSegment.IndexAt(files, S(10)));
        Assert.Equal(2, MediaSegment.IndexAt(files, S(99)));
    }

    /// <summary>A clock whose timers fire as it is moved.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        private readonly List<ManualTimer> _timers = [];

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.ToArray())
                timer.FireIfDue(_now);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        private sealed class ManualTimer(ManualTime time, Action fire) : ITimer
        {
            private DateTimeOffset? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime;
                return true;
            }

            public void FireIfDue(DateTimeOffset now)
            {
                if (_due is not { } due || due > now)
                    return;
                _due = null;
                fire();
            }

            public void Dispose() => _due = null;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
