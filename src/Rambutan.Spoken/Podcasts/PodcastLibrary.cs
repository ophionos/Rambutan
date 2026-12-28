using Rambutan.Core.Diagnostics;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Podcasts;

/// <summary>A show with its episodes, as they are kept now.</summary>
/// <param name="Episodes">In the feed's order. A followed show's come without their
/// notes, which <see cref="PodcastLibrary.NotesAsync"/> reads: a hundred shows' would
/// take the memory of the whole app.</param>
/// <param name="FollowedSince">Null when it isn't followed.</param>
/// <param name="Failure">Why the last refresh failed; null when it didn't.</param>
public sealed record PodcastShow(
    Podcast Podcast, IReadOnlyList<Episode> Episodes, DateTimeOffset? FollowedSince = null,
    DateTimeOffset? RefreshedAt = null, PodcastFailure? Failure = null)
{
    public bool IsFollowed => FollowedSince is not null;
}

public sealed record ShowEpisode(PodcastShow Show, Episode Episode)
{
    public string Id => Episode.IdIn(Show.Podcast);
}

public sealed record ImportFailure(OpmlFeed Feed, PodcastFailure Failure);

/// <param name="Followed">How many are new.</param>
/// <param name="Already">How many were followed before.</param>
public sealed record ImportResult(int Followed, int Already, IReadOnlyList<ImportFailure> Failed);

/// <summary>What undoes an unfollow (<see cref="PodcastLibrary.FollowAgainAsync"/>).</summary>
public sealed record Unfollowed(PodcastShow Show, int Index, string? ETag, string? LastModified);

/// <summary>The list of followed shows can't be changed: its file is a newer build's,
/// or couldn't be read and was left.</summary>
public sealed class PodcastsReadOnlyException() : Exception("The followed shows can't be changed.");

/// <summary>
/// The followed shows and their episodes: one for the app's lifetime. It asks nothing
/// of anyone until it is started, and nothing after <see cref="Stop"/>. Used from any
/// thread; what changes the files runs off the caller's.
/// </summary>
/// <param name="isWanted">Whether an episode (its id) stays though its feed dropped it: it is downloaded.</param>
/// <param name="queued">The ids in the queue; their shows' episodes stay though they aren't followed.</param>
public sealed class PodcastLibrary(
    PodcastStore store, PodcastFeedClient client, SpokenPlaces places,
    Func<string, bool>? isWanted = null, Func<IEnumerable<string>>? queued = null, TimeProvider? clock = null) : IDisposable
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromHours(1);

    private const int Parallelism = 4;

    /// <summary>The shows opened but not followed that stay in memory.</summary>
    private const int MaxPreviews = 10;

    // A show that failed isn't asked again at each visit to the page.
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    // The hourly timer finds shows refreshed by its last tick just under an hour old.
    private static readonly TimeSpan TimerSlack = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _files = new(1, 1);
    private List<Entry> _shows = [];
    private readonly List<PodcastShow> _previews = [];
    /// <summary>The shows not followed of which an episode is begun: it stays in <see cref="InProgress"/>.</summary>
    private readonly List<PodcastShow> _begun = [];
    private Task? _loading;
    private bool _isRead;
    private CancellationTokenSource? _running;
    private ITimer? _timer;
    private Task? _refreshing;

    private sealed record Entry(PodcastShow Show, string? ETag, string? LastModified, DateTimeOffset? TriedAt = null);

    /// <summary>The shows, their episodes or a refresh's state changed. Any thread.</summary>
    public event Action? Changed;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _running is not null;
        }
    }

    /// <summary>False once the list turned out to be one this build must leave as it is.</summary>
    public bool CanChange => store.CanSave;

    /// <summary>Whether a show missing from the list was really left, so what is kept of
    /// it can go: the list was read, and is all there was.</summary>
    public bool ListIsWhole
    {
        get
        {
            lock (_gate)
            {
                if (!_isRead)
                    return false;
            }
            return store.CanSave && !store.WasSetAside;
        }
    }

    /// <summary>In the order they were followed.</summary>
    public IReadOnlyList<PodcastShow> Shows
    {
        get
        {
            lock (_gate)
                return [.. _shows.Select(s => s.Show)];
        }
    }

    public bool IsRefreshing
    {
        get
        {
            lock (_gate)
                return _refreshing is not null;
        }
    }

    /// <summary>Reads the kept shows (once) and refreshes each hour from then on.</summary>
    /// <returns>Completes when the shows are read. Never throws.</returns>
    public Task StartAsync()
    {
        lock (_gate)
        {
            if (_running is null)
            {
                _running = new CancellationTokenSource();
                _timer = _clock.CreateTimer(_ => _ = RefreshOldAsync(RefreshEvery - TimerSlack), null, RefreshEvery, RefreshEvery);
            }
            return _loading ??= Task.Run(Load);
        }
    }

    /// <summary>Ends every request, and starts none until the next start.</summary>
    public void Stop()
    {
        CancellationTokenSource? running;
        lock (_gate)
        {
            (running, _running) = (_running, null);
            _timer?.Dispose();
            _timer = null;
            _previews.ForEach(KeepBegun);
            _previews.Clear();
        }
        running?.Cancel();
        running?.Dispose();
    }

    /// <summary>Completes when the kept shows are read; at once where nothing started.</summary>
    public Task Loaded
    {
        get
        {
            lock (_gate)
                return _loading ?? Task.CompletedTask;
        }
    }

    private void Load()
    {
        _files.Wait();
        try
        {
            var shows = store.Load().Select(s => new Entry(
                new PodcastShow(s.Show, Light(store.LoadEpisodes(s.Show.Key)), s.SubscribedAt, s.RefreshedAt),
                s.ETag, s.LastModified)).ToList();
            lock (_gate)
            {
                _shows = shows;
                _isRead = true;
            }
            SortOutLeftovers([.. shows.Select(s => s.Show.Podcast.Key)]);
        }
        catch (Exception ex)
        {
            AppLog.Write("podcasts", $"couldn't load the shows: {ex.Message}");
        }
        finally
        {
            _files.Release();
        }
        Changed?.Invoke();
    }

    // Shows that were only looked at, or unfollowed as the app closed, but for those with
    // an episode begun.
    private void SortOutLeftovers(HashSet<string> followed)
    {
        var inQueue = QueuedShows();
        foreach (var key in store.KeptShowKeys())
        {
            if (followed.Contains(key))
                continue;
            if (IsBegun(key))
            {
                if (store.LoadShow(key) is { } podcast)
                {
                    var show = new PodcastShow(podcast, Light(store.LoadEpisodes(key)));
                    lock (_gate)
                        KeepBegun(show);
                }
            }
            else if (ListIsWhole && !inQueue.Contains(key))
                store.DeleteEpisodes(key);
        }
    }

    private bool IsBegun(string showKey) =>
        places.InProgress(id => SpokenIds.IsPodcast(id) && SpokenIds.Parts(id)?.Source == showKey).Count > 0;

    /// <summary>Under the lock.</summary>
    private void KeepBegun(PodcastShow show)
    {
        _begun.RemoveAll(s => s.Podcast.Key == show.Podcast.Key);
        if (IsBegun(show.Podcast.Key))
            _begun.Add(show with { Episodes = Light(show.Episodes), FollowedSince = null, Failure = null });
    }

    private HashSet<string> QueuedShows() =>
        [.. (queued?.Invoke() ?? []).Where(SpokenIds.IsPodcast).Select(id => SpokenIds.Parts(id)?.Source).OfType<string>()];

    private static IReadOnlyList<Episode> Light(IReadOnlyList<Episode> episodes) =>
        [.. episodes.Select(e => e with { Description = null })];

    // ---- Finding ----

    /// <summary>A followed show, one opened in this run or one with an episode begun; null for none.</summary>
    public PodcastShow? Find(string showKey)
    {
        lock (_gate)
            return _shows.Find(s => s.Show.Podcast.Key == showKey)?.Show ?? _previews.Find(p => p.Podcast.Key == showKey) ??
                _begun.Find(p => p.Podcast.Key == showKey);
    }

    public ShowEpisode? FindEpisode(string id) =>
        SpokenIds.IsPodcast(id) && SpokenIds.Parts(id) is { } parts && Find(parts.Source) is { } show &&
        show.Episodes.FirstOrDefault(e => e.Key == parts.Item) is { } episode
            ? new(show, episode)
            : null;

    /// <summary>As <see cref="FindEpisode"/>, or as it is kept for the queue though its
    /// show isn't followed and wasn't opened in this run. Null when it is gone.</summary>
    public async Task<Episode?> FindKeptAsync(string id, CancellationToken ct)
    {
        await Loaded.WaitAsync(ct);
        if (FindEpisode(id) is { } found)
            return found.Episode;
        if (!SpokenIds.IsPodcast(id) || SpokenIds.Parts(id) is not { } parts || !IsKey(parts.Source))
            return null;
        return (await ReadFilesAsync(() => store.LoadEpisodes(parts.Source), ct)).FirstOrDefault(e => e.Key == parts.Item);
    }

    /// <summary>An episode's notes, as plain text; null when it has none.</summary>
    public async Task<string?> NotesAsync(string id, CancellationToken ct)
    {
        if (FindEpisode(id)?.Episode.Description is { } notes)
            return notes;
        return SpokenIds.Parts(id) is { } parts && IsKey(parts.Source)
            ? (await ReadFilesAsync(() => store.LoadEpisodes(parts.Source), ct)).FirstOrDefault(e => e.Key == parts.Item)?.Description
            : null;
    }

    private static bool IsKey(string text) => text.Length > 0 && text.All(char.IsAsciiHexDigitLower);

    /// <summary>The newest episodes of every followed show, the newest first.</summary>
    public IReadOnlyList<ShowEpisode> Latest(int count)
    {
        // One dated in the future by mistake would hold the top until then.
        var now = _clock.GetUtcNow();
        return [.. Shows.SelectMany(s => s.Episodes.Where(e => e.PublishedAt is not null)
                .OrderByDescending(e => e.PublishedAt).Take(count).Select(e => new ShowEpisode(s, e)))
            .OrderByDescending(e => e.Episode.PublishedAt > now ? now : e.Episode.PublishedAt).Take(count)];
    }

    /// <summary>The episodes begun and not finished, the last heard first.</summary>
    public IReadOnlyList<ShowEpisode> InProgress() =>
        [.. places.InProgress(SpokenIds.IsPodcast).Select(p => FindEpisode(p.Id)).OfType<ShowEpisode>()];

    /// <summary>It came out since its show was followed, and was never played or marked.</summary>
    public bool IsNew(ShowEpisode episode) =>
        episode.Show.FollowedSince is { } since && episode.Episode.PublishedAt > since && places.Find(episode.Id) is null;

    public int NewCount(PodcastShow show) =>
        show.FollowedSince is null ? 0 : show.Episodes.Count(e => IsNew(new(show, e)));

    // ---- Following ----

    /// <summary>Reads a show's feed without following it. A followed one comes as it is kept.</summary>
    /// <exception cref="PodcastException"/>
    public async Task<PodcastShow> OpenAsync(string feedUrl, CancellationToken ct)
    {
        await Loaded.WaitAsync(ct);
        if (FindByFeed(feedUrl) is { } followed)
            return followed;
        using var link = Link(ct);
        var answer = await client.ReadAsync(feedUrl, null, null, link.Token);
        var feed = answer.Feed!;
        var old = Find(feed.Show.Key);
        if (old is { IsFollowed: true })
            return old;
        var show = new PodcastShow(feed.Show, old is null ? feed.Episodes : await MergeAsync(old, feed, link.Token));
        lock (_gate)
        {
            _previews.RemoveAll(p => p.Podcast.Key == feed.Show.Key);
            _previews.Add(show);
            if (_previews.Count > MaxPreviews)
            {
                KeepBegun(_previews[0]);
                _previews.RemoveAt(0);
            }
        }
        // An episode of it may go to the queue, which outlives this run.
        await SaveEpisodesAsync(feed.Show, show.Episodes);
        return show;
    }

    public PodcastShow? FindByFeed(string feedUrl)
    {
        if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri))
            return null;
        var key = PodcastKeys.ForFeed(uri);
        // A feed that moved kept its key, so its new address makes another one.
        return Shows.FirstOrDefault(s => s.Podcast.Key == key || PodcastKeys.ForFeed(new Uri(s.Podcast.FeedUrl)) == key);
    }

    /// <summary>Follows a show, reading its feed; one already followed stays as it is.</summary>
    /// <exception cref="PodcastException"/>
    /// <exception cref="PodcastsReadOnlyException"/>
    public async Task<(PodcastShow Show, bool IsNew)> FollowAsync(string feedUrl, CancellationToken ct)
    {
        await Loaded.WaitAsync(ct);
        if (!CanChange)
            throw new PodcastsReadOnlyException();
        if (FindByFeed(feedUrl) is { } already)
            return (already, false);

        using var link = Link(ct);
        var answer = await client.ReadAsync(feedUrl, null, null, link.Token);
        var feed = answer.Feed!;
        var now = _clock.GetUtcNow();
        var show = new PodcastShow(feed.Show, Light(feed.Episodes), now, now);
        await SaveEpisodesAsync(feed.Show, feed.Episodes);
        lock (_gate)
        {
            if (_shows.Find(s => s.Show.Podcast.Key == feed.Show.Key) is { } other)
                return (other.Show, false);
            _shows = [.. _shows, new Entry(show, answer.ETag, answer.LastModified)];
        }
        await SaveOrUndoAsync(() => _shows = [.. _shows.Where(s => s.Show.Podcast.Key != feed.Show.Key)]);
        Changed?.Invoke();
        return (show, true);
    }

    /// <summary>Leaves a show. Its episodes stay until <see cref="ForgetAsync"/>, so what
    /// is queued still plays and Undo needs no request. Null when it isn't followed.</summary>
    /// <exception cref="PodcastsReadOnlyException"/>
    public async Task<Unfollowed?> UnfollowAsync(string showKey)
    {
        await Loaded;
        if (!CanChange)
            throw new PodcastsReadOnlyException();
        Unfollowed left;
        lock (_gate)
        {
            var index = _shows.FindIndex(s => s.Show.Podcast.Key == showKey);
            if (index < 0)
                return null;
            var entry = _shows[index];
            left = new(entry.Show, index, entry.ETag, entry.LastModified);
            _shows = [.. _shows.Where(s => s != entry)];
            _previews.RemoveAll(p => p.Podcast.Key == showKey);
            _previews.Add(entry.Show with { FollowedSince = null, Failure = null });
        }
        await SaveOrUndoAsync(() => Insert(left));
        Changed?.Invoke();
        return left;
    }

    /// <summary>Undoes <see cref="UnfollowAsync"/>.</summary>
    public async Task FollowAgainAsync(Unfollowed left)
    {
        lock (_gate)
        {
            if (_shows.Any(s => s.Show.Podcast.Key == left.Show.Podcast.Key))
                return;
            Insert(left);
        }
        await SaveOrUndoAsync(() => _shows = [.. _shows.Where(s => s.Show.Podcast.Key != left.Show.Podcast.Key)]);
        Changed?.Invoke();
    }

    private void Insert(Unfollowed left)
    {
        var shows = _shows.ToList();
        shows.Insert(Math.Min(left.Index, shows.Count), new Entry(left.Show, left.ETag, left.LastModified));
        _shows = shows;
    }

    /// <summary>Deletes a left show's kept episodes, unless it is followed again, in the
    /// queue or one of them is begun.</summary>
    public async Task ForgetAsync(string showKey)
    {
        await ReadFilesAsync(() =>
        {
            if (Find(showKey) is { IsFollowed: true })
                return false;
            if (IsBegun(showKey))
            {
                // An older build kept the episodes without their show.
                if (store.LoadShow(showKey) is null && Find(showKey) is { } show &&
                    store.LoadEpisodes(showKey) is { Count: > 0 } episodes)
                {
                    store.SaveEpisodes(show.Podcast, episodes);
                }
            }
            else if (!QueuedShows().Contains(showKey))
                store.DeleteEpisodes(showKey);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>Follows every feed of a list that isn't followed yet, several at once.
    /// One that fails doesn't stop the others.</summary>
    /// <param name="progress">How many are done; any thread.</param>
    /// <exception cref="PodcastsReadOnlyException"/>
    public async Task<ImportResult> ImportAsync(IReadOnlyList<OpmlFeed> feeds, Action<int>? progress, CancellationToken ct)
    {
        int followed = 0, already = 0, done = 0;
        var failed = new List<(int Index, ImportFailure Failure)>();
        await Parallel.ForEachAsync(feeds.Index(), new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
            async (feed, token) =>
            {
                try
                {
                    var (_, isNew) = await FollowAsync(feed.Item.Url, token);
                    Interlocked.Increment(ref isNew ? ref followed : ref already);
                }
                catch (PodcastException ex)
                {
                    AppLog.Write("podcasts", $"a show of the imported list wasn't followed: {ex.Message}");
                    lock (failed)
                        failed.Add((feed.Index, new(feed.Item, ex.Failure)));
                }
                progress?.Invoke(Interlocked.Increment(ref done));
            });
        return new(followed, already, [.. failed.OrderBy(f => f.Index).Select(f => f.Failure)]);
    }

    public byte[] Export(string title) => Opml.Write(Shows.Select(s => s.Podcast), title, _clock.GetUtcNow());

    // ---- Refreshing ----

    /// <summary>Asks the feeds not asked for an hour, for the page that opens.</summary>
    public Task RefreshOldAsync() => RefreshOldAsync(RefreshEvery);

    private Task RefreshOldAsync(TimeSpan age)
    {
        var now = _clock.GetUtcNow();
        return RefreshAsync(e =>
            !(e.Show.RefreshedAt is { } at && now - at < age && at <= now) &&
            !(e.TriedAt is { } tried && now - tried < RetryAfter));
    }

    public Task RefreshAllAsync() => RefreshAsync(_ => true);

    public Task RefreshShowAsync(string showKey) => RefreshAsync(e => e.Show.Podcast.Key == showKey);

    /// <summary>Never throws: each show keeps why it failed. One asked for while
    /// another runs waits for that one, then asks what it still wants.</summary>
    private async Task RefreshAsync(Func<Entry, bool> which)
    {
        await Loaded;
        while (true)
        {
            Task? running;
            TaskCompletionSource? mine = null;
            CancellationToken ct = default;
            List<Entry> due = [];
            var started = _clock.GetUtcNow();
            lock (_gate)
            {
                if (_running is null)
                    return;
                running = _refreshing;
                if (running is null)
                {
                    due = [.. _shows.Where(which)];
                    if (due.Count == 0)
                        return;
                    mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _refreshing = mine.Task;
                    ct = _running.Token;
                }
            }
            if (running is not null)
            {
                await running;
                // What that one asked is fresh enough for this one too.
                var asked = which;
                which = e => asked(e) && !(e.TriedAt >= started - TimeSpan.FromSeconds(30));
                continue;
            }

            Changed?.Invoke();
            try
            {
                await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
                    async (entry, token) =>
                    {
                        await RefreshOneAsync(entry, token);
                        Changed?.Invoke();
                    });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLog.Write("podcasts", $"a refresh failed: {ex.Message}");
            }
            try
            {
                await SaveShowsAsync();
            }
            catch (Exception ex)
            {
                // The next refresh asks the feeds again, which is all this file saves here.
                AppLog.Write("podcasts", $"couldn't save the refreshed shows: {ex.Message}");
            }
            lock (_gate)
                _refreshing = null;
            mine!.SetResult();
            Changed?.Invoke();
            return;
        }
    }

    private async Task RefreshOneAsync(Entry entry, CancellationToken ct)
    {
        var old = entry.Show;
        var key = old.Podcast.Key;
        try
        {
            // Without its kept episodes, "not changed" would leave the show empty.
            var hasOld = old.Episodes.Count > 0;
            var answer = await client.ReadAsync(old.Podcast.FeedUrl, hasOld ? entry.ETag : null, hasOld ? entry.LastModified : null, ct);
            var feedUrl = answer.MovedTo ?? old.Podcast.FeedUrl;
            var now = _clock.GetUtcNow();
            if (answer.Feed is not { } feed)
            {
                Update(key, e => e with
                {
                    Show = e.Show with { Podcast = e.Show.Podcast with { FeedUrl = feedUrl }, RefreshedAt = now, Failure = null },
                    TriedAt = now,
                });
                return;
            }

            var episodes = await MergeAsync(old, feed, ct);
            await SaveEpisodesAsync(feed.Show with { Key = key, FeedUrl = feedUrl }, episodes);
            Update(key, e => new Entry(
                e.Show with
                {
                    // The key stays, whatever the address: the places are kept under it.
                    Podcast = feed.Show with { Key = key, FeedUrl = feedUrl },
                    Episodes = Light(episodes),
                    RefreshedAt = now,
                    Failure = null,
                },
                feed.IsWhole ? answer.ETag : null, feed.IsWhole ? answer.LastModified : null, now));
        }
        catch (PodcastException ex)
        {
            AppLog.Write("podcasts", $"a refresh failed: {ex.Message}");
            Fail(ex.Failure);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("podcasts", $"couldn't keep a show's episodes: {ex.Message}");
            Fail(PodcastFailure.Disk);
        }

        void Fail(PodcastFailure failure) =>
            Update(key, e => e with { Show = e.Show with { Failure = failure }, TriedAt = _clock.GetUtcNow() });
    }

    /// <summary>What the feed lists now, then what it dropped (long feeds drop their
    /// oldest) that the user has begun or downloaded.</summary>
    private async Task<IReadOnlyList<Episode>> MergeAsync(PodcastShow old, ParsedFeed feed, CancellationToken ct)
    {
        var listed = feed.Episodes.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        var kept = old.Episodes.Where(e => !listed.Contains(e.Key) &&
            (!feed.IsWhole || isWanted?.Invoke(e.IdIn(old.Podcast)) == true || places.Find(e.IdIn(old.Podcast))?.IsStarted == true))
            .Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        if (kept.Count == 0)
            return feed.Episodes;
        // From the file, which has their notes.
        var full = await ReadFilesAsync(() => store.LoadEpisodes(old.Podcast.Key), ct);
        return [.. feed.Episodes, .. full.Where(e => kept.Contains(e.Key))];
    }

    /// <summary>A show left while it was asked stays left.</summary>
    private void Update(string showKey, Func<Entry, Entry> change)
    {
        lock (_gate)
            _shows = [.. _shows.Select(s => s.Show.Podcast.Key == showKey ? change(s) : s)];
    }

    // ---- Files ----

    private CancellationTokenSource Link(CancellationToken ct)
    {
        lock (_gate)
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _running?.Token ?? new CancellationToken(canceled: true));
    }

    private async Task<T> ReadFilesAsync<T>(Func<T> read, CancellationToken ct)
    {
        await _files.WaitAsync(ct);
        try
        {
            return await Task.Run(read, CancellationToken.None);
        }
        finally
        {
            _files.Release();
        }
    }

    private Task SaveEpisodesAsync(Podcast show, IReadOnlyList<Episode> episodes) => ReadFilesAsync(() =>
    {
        store.SaveEpisodes(show, episodes);
        return true;
    }, CancellationToken.None);

    private Task SaveShowsAsync() => ReadFilesAsync(() =>
    {
        // Read under the files' lock, so an older list never lands on a newer.
        List<Entry> shows;
        lock (_gate)
            shows = _shows;
        store.Save([.. shows.Select(s => new Subscription(
            s.Show.Podcast, s.Show.FollowedSince ?? default, s.Show.RefreshedAt, s.ETag, s.LastModified))]);
        return true;
    }, CancellationToken.None);

    private async Task SaveOrUndoAsync(Action undo)
    {
        try
        {
            await SaveShowsAsync();
        }
        catch (Exception ex)
        {
            lock (_gate)
                undo();
            AppLog.Write("podcasts", $"couldn't save the followed shows: {ex.Message}");
            throw new PodcastException(PodcastFailure.Disk, "the followed shows couldn't be saved", ex);
        }
    }

    public void Dispose() => Stop();
}
