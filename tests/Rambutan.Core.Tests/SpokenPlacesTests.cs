using Rambutan.Core.Spoken;

namespace Rambutan.Core.Tests;

public class SpokenPlacesTests
{
    private const string Id = "podcast:a:b";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly Store _store = new();
    private readonly Clock _clock = new();

    private SpokenPlaces Create() => new(_store, clock: _clock);

    private static TimeSpan Min(double minutes) => TimeSpan.FromMinutes(minutes);

    [Fact]
    public void A_place_is_where_it_was_left()
    {
        using var places = Create();
        places.Report(Id, Min(12), Min(60));

        Assert.Equal(Min(12), places.Find(Id)!.ResumeAt);
        Assert.Equal(0.2, places.Find(Id)!.Fraction, 3);
        Assert.Equal(Min(48), places.Find(Id)!.Remaining);
    }

    [Theory]
    [InlineData(3599, 3600, true)]
    [InlineData(3575, 3600, true)]
    [InlineData(3500, 3600, false)]
    [InlineData(80, 100, false)] // a short one ends in its last twentieth
    [InlineData(96, 100, true)]
    [InlineData(8.5, 10, true)]
    public void It_is_finished_near_its_end(double position, double length, bool finished) =>
        Assert.Equal(finished, SpokenPlace.IsAtEnd(TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(length)));

    [Fact]
    public void Nothing_ends_without_a_length() => Assert.False(SpokenPlace.IsAtEnd(Min(500), null));

    [Fact]
    public void A_finished_one_starts_over_and_playing_it_again_unfinishes_it()
    {
        using var places = Create();
        places.Report(Id, Min(60), Min(60));
        Assert.True(places.Find(Id)!.IsFinished);
        Assert.Equal(TimeSpan.Zero, places.Find(Id)!.ResumeAt);

        places.Report(Id, Min(1), null);
        Assert.False(places.Find(Id)!.IsFinished);
        Assert.Equal(Min(60), places.Find(Id)!.Duration);
    }

    [Fact]
    public void The_first_seconds_are_no_place()
    {
        using var places = Create();
        places.Report(Id, TimeSpan.FromSeconds(9), Min(60));

        Assert.Equal(TimeSpan.Zero, places.Find(Id)!.ResumeAt);
        Assert.Empty(places.InProgress(_ => true));
    }

    [Fact]
    public void A_later_place_from_the_server_wins_and_an_earlier_one_does_not()
    {
        using var places = Create();
        places.Report(Id, Min(10), Min(60));

        places.Merge(new SpokenPlace(Id, Min(5), null, false, Now - Min(1)));
        Assert.Equal(Min(10), places.Find(Id)!.Position);
        Assert.True(places.Find(Id)!.NeedsSync);

        places.Merge(new SpokenPlace(Id, Min(20), null, false, Now + Min(1)));
        Assert.Equal(Min(20), places.Find(Id)!.Position);
        Assert.Equal(Min(60), places.Find(Id)!.Duration);
        Assert.False(places.Find(Id)!.NeedsSync);
    }

    [Fact]
    public void A_move_after_what_was_sent_still_waits()
    {
        using var places = Create();
        places.Report(Id, Min(10), Min(60));
        var sent = places.Find(Id)!.ChangedAt;
        _clock.Advance(Min(1));
        places.Report(Id, Min(11), Min(60));
        places.MarkSynced(Id, sent);

        Assert.Single(places.Unsynced(_ => true));
        places.MarkSynced(Id, places.Find(Id)!.ChangedAt);
        Assert.Empty(places.Unsynced(_ => true));
        // An answer that comes late doesn't take it back.
        places.MarkSynced(Id, sent);
        Assert.Empty(places.Unsynced(_ => true));
    }

    [Fact]
    public void Constant_changes_are_still_saved()
    {
        using var places = Create();
        for (var second = 0; second < 40; second++)
        {
            places.Report(Id, TimeSpan.FromSeconds(second), Min(60));
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(2, _store.Saves);
    }

    [Fact]
    public void A_save_that_failed_is_tried_again()
    {
        using var places = Create();
        _store.Fails = true;
        places.Report(Id, Min(10), Min(60));
        places.Flush();
        _store.Fails = false;
        places.Flush();

        Assert.Equal(Min(10), Assert.Single(_store.Saved).Position);
    }

    [Fact]
    public void Those_in_progress_come_last_heard_first()
    {
        using var places = Create();
        places.Report("podcast:a:1", Min(1), Min(60));
        _clock.Advance(Min(1));
        places.Report("podcast:a:2", Min(1), Min(60));
        places.MarkFinished("podcast:a:3");
        places.Report("audiobook:a:4", Min(1), Min(60));

        Assert.Equal(["podcast:a:2", "podcast:a:1"], places.InProgress(SpokenIds.IsPodcast).Select(p => p.Id));
    }

    private sealed class Store : ISpokenPlaceStore
    {
        public int Saves { get; private set; }
        public bool Fails { get; set; }
        public IReadOnlyList<SpokenPlace> Saved { get; private set; } = [];

        public IReadOnlyList<SpokenPlace> Load() => Saved;

        public void Save(IReadOnlyList<SpokenPlace> places)
        {
            if (Fails)
                throw new IOException("full");
            Saves++;
            Saved = places;
        }
    }

    private sealed class Clock : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = Now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.ToList())
                timer.Tick(_now);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, callback);
            _timers.Add(timer);
            return timer;
        }

        private sealed class Timer(Clock clock, TimerCallback callback) : ITimer
        {
            private DateTimeOffset? _due;

            public void Tick(DateTimeOffset now)
            {
                if (_due is not { } due || due > now)
                    return;
                _due = null;
                callback(null);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                return true;
            }

            public void Dispose() => _due = null;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
