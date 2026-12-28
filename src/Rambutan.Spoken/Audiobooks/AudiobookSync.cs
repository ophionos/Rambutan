using System.Collections.Concurrent;
using System.Threading.Channels;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>
/// Keeps the servers up to date with what is listened to: a place every
/// <see cref="Every"/> while a book plays, at each pause and at its end, and later
/// those that couldn't be sent. It is told of the playback and answers at once; one
/// worker sends, so the places of a server go in order.
/// </summary>
/// <param name="movedElsewhere">The book that goes on here was heard further on another
/// device while it was paused: the place to go on from.</param>
public sealed class AudiobookSync : IAsyncDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(15);

    /// <summary>A pause shorter than this isn't one in which another device was used.</summary>
    private static readonly TimeSpan LongPause = TimeSpan.FromMinutes(1);

    /// <summary>What two devices may differ by and still be at the same place.</summary>
    private static readonly TimeSpan SamePlace = TimeSpan.FromSeconds(10);

    private readonly AudiobookServers _servers;
    private readonly SpokenPlaces _places;
    private readonly Func<bool> _isOn;
    private readonly TimeProvider _clock;
    private readonly Func<string, TimeSpan, Task>? _movedElsewhere;
    private readonly Channel<Func<Task>> _work = Channel.CreateUnbounded<Func<Task>>(new() { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly Lock _gate = new();

    private string? _playing;
    private bool _isPlaying;
    private ListenedTime _listened;
    private long _lastSent;
    private long? _pausedAt;
    private bool _isSending;

    // The worker's own.
    private readonly Dictionary<string, TimeSpan> _unsentTime = [];
    private readonly HashSet<string> _failing = [];
    private readonly HashSet<string> _refused = [];

    public AudiobookSync(
        AudiobookServers servers, SpokenPlaces places, Func<bool> isOn,
        Func<string, TimeSpan, Task>? movedElsewhere = null, TimeProvider? clock = null)
    {
        _servers = servers;
        _places = places;
        _isOn = isOn;
        _movedElsewhere = movedElsewhere;
        _clock = clock ?? TimeProvider.System;
        _listened = new ListenedTime(_clock);
        _worker = Task.Run(RunAsync);
    }

    /// <summary>Another track, or none, is the one that plays.</summary>
    public void OnTrack(string? id)
    {
        lock (_gate)
        {
            var book = SpokenIds.IsAudiobook(id) ? id : null;
            if (book == _playing)
                return;
            EndCurrent();
            _playing = book;
            _pausedAt = null;
            _lastSent = _clock.GetTimestamp();
            if (book is not null && _isPlaying)
                _listened.Play();
        }
    }

    public void OnPlaying(bool isPlaying)
    {
        lock (_gate)
        {
            if (_isPlaying == isPlaying)
                return;
            _isPlaying = isPlaying;
            if (_playing is not { } id)
                return;
            if (isPlaying)
            {
                _listened.Play();
                if (_pausedAt is { } since && _clock.GetElapsedTime(since) >= LongPause)
                    LookElsewhere(id);
                _pausedAt = null;
            }
            else
            {
                _listened.Pause();
                _pausedAt = _clock.GetTimestamp();
                SendCurrent();
            }
        }
    }

    /// <summary>It still plays: about once a second.</summary>
    public void OnProgress()
    {
        lock (_gate)
        {
            if (_playing is null || !_isPlaying)
                return;
            _listened.Tick();
            if (_clock.GetElapsedTime(_lastSent) >= Every)
                SendCurrent();
        }
    }

    /// <summary>Sends the places that wait: at the start, when the network is back, when
    /// the page is opened, and after the user marked a book.</summary>
    public Task SendWaitingAsync() => Post(() => WaitingAsync(null));

    /// <summary>Sends the playing book's place as its last, within <paramref name="limit"/>.
    /// What doesn't make it stays kept and is sent later.</summary>
    public async Task FinishAsync(TimeSpan limit)
    {
        Task done;
        lock (_gate)
        {
            EndCurrent();
            done = Post(() => Task.CompletedTask);
        }
        try
        {
            await done.WaitAsync(limit).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            AppLog.Write("audiobooks", "the last place wasn't sent in time; it is sent later");
        }
    }

    /// <summary>Under the lock.</summary>
    private void SendCurrent()
    {
        // While one waits for a slow server, the next finds the newest place anyway.
        if (_playing is not { } id || _isSending)
            return;
        _isSending = true;
        _lastSent = _clock.GetTimestamp();
        Post(() =>
        {
            TimeSpan listened;
            lock (_gate)
            {
                _isSending = false;
                listened = _playing == id ? _listened.Take() : TimeSpan.Zero;
            }
            return SendAsync(id, listened, isLive: true, closes: false);
        });
    }

    /// <summary>Under the lock.</summary>
    private void EndCurrent()
    {
        if (_playing is not { } id)
            return;
        _listened.Pause();
        var listened = _listened.Take();
        _playing = null;
        Post(() => SendAsync(id, listened, isLive: true, closes: true));
    }

    /// <summary>Under the lock. Goes on where another device stopped, when that was later.</summary>
    private void LookElsewhere(string id)
    {
        var here = _places.Find(id);
        Post(async () =>
        {
            if (here is null || !_isOn() || _servers.Of(id) is not var (server, bookId))
                return;
            using var limited = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limited.CancelAfter(ConnectedServer.PlaceLimit);
            if (await server.Client.PlaceAsync(bookId, limited.Token).ConfigureAwait(false) is not { IsFinished: false } there ||
                there.ChangedAt <= here.ChangedAt || (there.Position - here.Position).Duration() < SamePlace || _movedElsewhere is null)
            {
                return;
            }
            lock (_gate)
            {
                if (_playing != id)
                    return;
            }
            await _movedElsewhere(id, there.Position).ConfigureAwait(false);
        });
    }

    private Task Post(Func<Task> work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var taken = _work.Writer.TryWrite(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            finally
            {
                done.TrySetResult();
            }
        });
        if (!taken)
            done.TrySetResult();
        return done.Task;
    }

    private async Task RunAsync()
    {
        await foreach (var work in _work.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (_stop.IsCancellationRequested)
                continue;
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Write("audiobooks", $"a place wasn't sent: {ex.GetType().Name}");
            }
        }
    }

    /// <summary>On the worker.</summary>
    private async Task SendAsync(string id, TimeSpan listened, bool isLive, bool closes)
    {
        listened += _unsentTime.GetValueOrDefault(id);
        if (listened > TimeSpan.Zero)
            _unsentTime[id] = listened;
        if (!_isOn() || _servers.Of(id) is not var (server, bookId) || server.NeedsSignIn || server.IsReadOnly ||
            _places.Find(id) is not { } place || (!closes && !place.NeedsSync && listened == TimeSpan.Zero))
        {
            return;
        }
        // Opened by mistake and closed again: not something heard.
        if (place.SyncedAt is null && !place.IsStarted && !place.IsFinished && listened < SamePlace && isLive)
            return;

        try
        {
            if (server.UnconfirmedSince(bookId) is { } from)
            {
                var there = await server.Client.PlaceAsync(bookId, _stop.Token).ConfigureAwait(false);
                server.Started(bookId, from, isConfirmed: true);
                if (there is not null && there.ChangedAt > from && listened < LongPause &&
                    (there.Position - place.Position).Duration() >= SamePlace)
                {
                    await TakeAsync(there, place, closes).ConfigureAwait(false);
                    return;
                }
            }
            var later = await server.Client.SendAsync(new PlaceReport(bookId, place, listened, isLive, closes), _stop.Token).ConfigureAwait(false);
            if (later is null)
                _places.MarkSynced(id, place.ChangedAt);
            else
                _places.Merge(later.ToPlace(id));
            _unsentTime.Remove(id);
        }
        catch (AudiobookException ex)
        {
            if (_failing.Add(server.Key))
                AppLog.Write("audiobooks", $"{server.Session.Server} didn't take a place: {ex.Message}; it is kept and sent later");
            switch (ex.Problem)
            {
                case AudiobookProblem.ReadOnlyKey:
                    server.SetReadOnly(true);
                    break;
                // Gone from the server, or nothing it wants: asking again changes nothing.
                case AudiobookProblem.NotFound or AudiobookProblem.NoAudio or AudiobookProblem.BadAnswer or AudiobookProblem.Refused:
                    _refused.Add(id);
                    break;
            }
            throw;
        }
        _refused.Remove(id);
        if (_failing.Remove(server.Key))
            await WaitingAsync(server).ConfigureAwait(false);
    }

    /// <summary>The book started here from an old place, since the server's didn't come in
    /// time: a moment of listening doesn't undo what was heard on another device.</summary>
    private async Task TakeAsync(ServerPlace there, SpokenPlace here, bool closes)
    {
        bool isPlaying;
        lock (_gate)
            isPlaying = _playing == here.Id && !closes;
        if (isPlaying && !there.IsFinished && _movedElsewhere is not null)
            await _movedElsewhere(here.Id, there.Position).ConfigureAwait(false);
        else
            _places.Replace(here, there.ToPlace(here.Id));
    }

    /// <summary>On the worker.</summary>
    private async Task WaitingAsync(ConnectedServer? only)
    {
        if (!_isOn())
            return;
        string? playing;
        lock (_gate)
            playing = _playing;
        foreach (var server in only is null ? _servers.All : [only])
        {
            // Told apart by key: another account's or a server's no longer connected stay.
            var waiting = _places.Unsynced(id => id != playing && SpokenIds.IsAudiobook(id) && SpokenIds.Parts(id)?.Source == server.Key);
            foreach (var place in waiting)
            {
                if (_refused.Contains(place.Id))
                    continue;
                try
                {
                    await SendAsync(place.Id, TimeSpan.Zero, isLive: false, closes: false).ConfigureAwait(false);
                }
                catch (AudiobookException) when (_refused.Contains(place.Id))
                {
                }
                catch (AudiobookException)
                {
                    break; // The server doesn't answer; neither will it for the next.
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _work.Writer.TryComplete();
        await _stop.CancelAsync().ConfigureAwait(false);
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
    }
}
