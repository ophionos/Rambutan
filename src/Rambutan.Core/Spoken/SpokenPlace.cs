namespace Rambutan.Core.Spoken;

/// <summary>Where the listener is in an episode or a book.</summary>
/// <param name="Id">Its <see cref="SpokenIds">spoken id</see>.</param>
/// <param name="Duration">Null while nothing has said how long it is.</param>
/// <param name="ChangedAt">When the listener last moved it, here or on another device:
/// of two places, the one changed later is the right one.</param>
public sealed record SpokenPlace(
    string Id, TimeSpan Position, TimeSpan? Duration, bool IsFinished, DateTimeOffset ChangedAt)
{
    /// <summary>A place this near the start is no place yet.</summary>
    private static readonly TimeSpan StartedFrom = TimeSpan.FromSeconds(10);

    /// <summary>What is left when it counts as finished: credits and goodbyes.</summary>
    private static readonly TimeSpan FinishedWithin = TimeSpan.FromSeconds(30);

    /// <summary>The <see cref="ChangedAt"/> its server last had; null when it was never
    /// sent, or belongs to none.</summary>
    public DateTimeOffset? SyncedAt { get; init; }

    /// <summary>Listening its server wasn't told of yet.</summary>
    public TimeSpan Unsent { get; init; }

    public bool IsStarted => !IsFinished && Position >= StartedFrom;

    public bool NeedsSync => SyncedAt is not { } synced || ChangedAt > synced;

    /// <summary>Where a play starts: a finished one starts over.</summary>
    public TimeSpan ResumeAt => IsStarted ? Position : TimeSpan.Zero;

    /// <summary>How much of it was heard, 0 to 1; 0 when its length isn't known.</summary>
    public double Fraction =>
        IsFinished ? 1
        : Duration is { } length && length > TimeSpan.Zero ? Math.Clamp(Position / length, 0, 1)
        : 0;

    /// <summary>What is left to hear; null when finished or its length isn't known.</summary>
    public TimeSpan? Remaining =>
        IsFinished || Duration is not { } length ? null : length > Position ? length - Position : TimeSpan.Zero;

    /// <summary>Whether stopping at <paramref name="position"/> is having heard it all.
    /// A short one is finished only in its last twentieth.</summary>
    public static bool IsAtEnd(TimeSpan position, TimeSpan? duration)
    {
        if (duration is not { } length || length <= TimeSpan.Zero)
            return false;
        var within = length / 20;
        within = within > FinishedWithin ? FinishedWithin
            : within < TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(2)
            : within;
        return length - position <= within;
    }
}
