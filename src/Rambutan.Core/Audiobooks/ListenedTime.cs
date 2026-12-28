namespace Rambutan.Core.Audiobooks;

/// <summary>
/// How long a book really was listened to: the time that passed while it played, so
/// neither a seek nor a speed changes it. Not thread-safe; its owner holds a lock.
/// </summary>
public sealed class ListenedTime(TimeProvider clock)
{
    /// <summary>Progress comes about once a second while it plays; a longer gap is a
    /// computer that slept, not listening.</summary>
    private static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(5);

    private long? _since;
    private TimeSpan _pending;

    public TimeSpan Pending => _pending;

    public void Play() => _since ??= clock.GetTimestamp();

    /// <summary>It still plays: called about once a second.</summary>
    public void Tick()
    {
        if (_since is not { } since)
            return;
        var now = clock.GetTimestamp();
        var passed = clock.GetElapsedTime(since, now);
        _pending += passed > LongestGap ? LongestGap : passed;
        _since = now;
    }

    public void Pause()
    {
        Tick();
        _since = null;
    }

    /// <summary>What was heard since the last call, for a report that is a delta.</summary>
    public TimeSpan Take()
    {
        Tick();
        var taken = _pending;
        _pending = TimeSpan.Zero;
        return taken;
    }
}
