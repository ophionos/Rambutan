namespace Rambutan.Core.Spoken;

public interface ISpokenPlaceStore
{
    /// <summary>The kept places; empty when there are none or they can't be read.</summary>
    IReadOnlyList<SpokenPlace> Load();

    /// <summary>May throw; the places stay in memory and are saved again later.</summary>
    void Save(IReadOnlyList<SpokenPlace> places);
}

/// <summary>
/// Where the listener is in every episode and book, by its id. Used from any thread;
/// <see cref="Changed"/> is raised on whichever moved a place, outside the lock.
/// </summary>
public sealed class SpokenPlaces : IDisposable
{
    /// <summary>How much listening a crash may lose.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(15);

    private readonly ISpokenPlaceStore _store;
    private readonly Action<string>? _log;
    private readonly TimeProvider _clock;
    private readonly ITimer _saving;
    private readonly Lock _gate = new();
    /// <summary>Held while the file is written, so an older list never lands on a newer.</summary>
    private readonly Lock _writing = new();
    private readonly Dictionary<string, SpokenPlace> _places = new(StringComparer.Ordinal);
    private bool _dirty;
    private bool _scheduled;

    public SpokenPlaces(ISpokenPlaceStore store, Action<string>? log = null, TimeProvider? clock = null)
    {
        _store = store;
        _log = log;
        _clock = clock ?? TimeProvider.System;
        foreach (var place in store.Load())
            _places[place.Id] = place;
        _saving = _clock.CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The id whose place changed.</summary>
    public event Action<string>? Changed;

    public SpokenPlace? Find(string id)
    {
        lock (_gate)
            return _places.GetValueOrDefault(id);
    }

    /// <summary>Those of one source's that its server doesn't have yet.</summary>
    public IReadOnlyList<SpokenPlace> Unsynced(Func<string, bool> isSources)
    {
        lock (_gate)
            return [.. _places.Values.Where(p => p.NeedsSync && isSources(p.Id))];
    }

    /// <summary>The ones begun and not finished, the last heard first.</summary>
    public IReadOnlyList<SpokenPlace> InProgress(Func<string, bool> isSources)
    {
        lock (_gate)
            return [.. _places.Values.Where(p => p.IsStarted && isSources(p.Id)).OrderByDescending(p => p.ChangedAt)];
    }

    /// <summary>It plays, or was sought to, at <paramref name="position"/>.</summary>
    public void Report(string id, TimeSpan position, TimeSpan? duration) =>
        Set(id, old => new SpokenPlace(
            id, position, duration ?? old?.Duration, SpokenPlace.IsAtEnd(position, duration ?? old?.Duration), _clock.GetUtcNow()));

    public void MarkFinished(string id, TimeSpan? duration = null) =>
        Set(id, old => new SpokenPlace(
            id, duration ?? old?.Duration ?? TimeSpan.Zero, duration ?? old?.Duration, true, _clock.GetUtcNow()));

    public void MarkUnplayed(string id) =>
        Set(id, old => new SpokenPlace(id, TimeSpan.Zero, old?.Duration, false, _clock.GetUtcNow()));

    /// <summary>Takes a place its server has, when that is the later one. The place
    /// kept here stays when it is, and still waits to be sent.</summary>
    public void Merge(SpokenPlace fromServer)
    {
        lock (_gate)
        {
            var old = _places.GetValueOrDefault(fromServer.Id);
            if (old is not null && old.ChangedAt > fromServer.ChangedAt)
                return;
            var taken = fromServer with
            {
                SyncedAt = fromServer.ChangedAt, Duration = fromServer.Duration ?? old?.Duration, Unsent = old?.Unsent ?? TimeSpan.Zero,
            };
            if (taken == old)
                return;
            _places[fromServer.Id] = taken;
            ScheduleSave();
        }
        Changed?.Invoke(fromServer.Id);
    }

    /// <summary>Takes a server's place over <paramref name="here"/>, though that one is the
    /// later, unless it moved since.</summary>
    public void Replace(SpokenPlace here, SpokenPlace fromServer)
    {
        lock (_gate)
        {
            if (_places.GetValueOrDefault(here.Id) is not { } now || now.ChangedAt != here.ChangedAt)
                return;
            _places[here.Id] = fromServer with
            {
                SyncedAt = fromServer.ChangedAt, Duration = fromServer.Duration ?? here.Duration, Unsent = now.Unsent,
            };
            ScheduleSave();
        }
        Changed?.Invoke(here.Id);
    }

    /// <summary>Its server has the place as it was at <paramref name="changedAt"/>; a
    /// move since then still waits.</summary>
    public void MarkSynced(string id, DateTimeOffset changedAt)
    {
        lock (_gate)
        {
            if (_places.GetValueOrDefault(id) is not { } place || place.SyncedAt >= changedAt)
                return;
            _places[id] = place with { SyncedAt = changedAt };
            ScheduleSave();
        }
    }

    /// <summary>How much listening its server still has to be told of; kept with the place.</summary>
    public void SetUnsent(string id, TimeSpan listened)
    {
        lock (_gate)
        {
            if (_places.GetValueOrDefault(id) is not { } place || place.Unsent == listened)
                return;
            _places[id] = place with { Unsent = listened };
            ScheduleSave();
        }
    }

    /// <summary>Writes what changed now. Blocks on the disk.</summary>
    public void Flush()
    {
        lock (_writing)
        {
            SpokenPlace[] places;
            lock (_gate)
            {
                _scheduled = false;
                if (!_dirty)
                    return;
                _dirty = false;
                places = [.. _places.Values];
            }

            try
            {
                _store.Save(places);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"couldn't save the listening places: {ex.Message}");
                lock (_gate)
                    _dirty = true;
            }
        }
    }

    private void Set(string id, Func<SpokenPlace?, SpokenPlace> change)
    {
        lock (_gate)
        {
            var old = _places.GetValueOrDefault(id);
            _places[id] = change(old) with { SyncedAt = old?.SyncedAt, Unsent = old?.Unsent ?? TimeSpan.Zero };
            ScheduleSave();
        }
        Changed?.Invoke(id);
    }

    /// <summary>Under the lock. The first change sets the time, so constant changes
    /// (a playing book) don't put the save off forever.</summary>
    private void ScheduleSave()
    {
        _dirty = true;
        if (_scheduled)
            return;
        _scheduled = true;
        _saving.Change(SaveDelay, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _saving.Dispose();
        Flush();
    }
}
