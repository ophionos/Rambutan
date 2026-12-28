using System.Collections.Concurrent;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>Plays the connected servers' books.</summary>
/// <param name="describe">A problem in words for the user, naming the server when there is one.</param>
public sealed class AudiobookSource(
    AudiobookServers servers, SpokenPlaces places, Func<bool> isOn, Func<AudiobookException, ConnectedServer?, string> describe) : ISpokenSource
{
    /// <summary>The books that opened, with the token their addresses were given with.</summary>
    private readonly ConcurrentDictionary<string, string?> _opened = new();

    public bool Owns(string id) => SpokenIds.IsAudiobook(id);

    public async Task<ResolvedMedia> ResolveAsync(string id, bool fresh, CancellationToken ct)
    {
        // Only a book that played before can have lost its server on the way.
        var hadOpened = _opened.TryGetValue(id, out var token) && fresh;
        if (!fresh)
            _opened.TryRemove(id, out _);
        ConnectedServer? server = null;
        try
        {
            if (!isOn())
                throw new AudiobookException(AudiobookProblem.Off);
            await servers.LoadAsync().WaitAsync(ct).ConfigureAwait(false);
            if (servers.Of(id) is not var (found, bookId))
                throw new AudiobookException(AudiobookProblem.NotConnected);
            server = found;

            var from = places.Find(id)?.ChangedAt;
            var place = server.PlaceAsync(bookId, ct);
            var opened = await server.Client.OpenAsync(bookId, fresh ? token : null, ct).ConfigureAwait(false);
            server.Remember(bookId, opened.Chapters, opened.Files);
            var isConfirmed = await place.ConfigureAwait(false);
            // Mid-book the place kept here is what was just heard, and nothing to start from.
            if (!fresh)
                server.Started(bookId, from, isConfirmed);
            // The server's place without its time: good only where nothing else is known.
            if (opened.Place is { } start && start > TimeSpan.Zero && places.Find(id) is null)
                places.Merge(new SpokenPlace(id, start, opened.Duration, false, DateTimeOffset.UnixEpoch));
            _opened[id] = opened.Token;
            return new ResolvedMedia(opened.Segments[0].Url, "", null, opened.Segments, opened.Headers);
        }
        catch (AudiobookException ex) when (ex.Problem is AudiobookProblem.Unreachable && hadOpened)
        {
            // The network or the server went away mid-book; playback waits for it.
            throw new OfflineException(describe(ex, server), ex);
        }
        catch (AudiobookException ex)
        {
            throw new SpokenUnavailableException(describe(ex, server), ex);
        }
    }

    public IReadOnlyList<Chapter> ChaptersOf(string id) =>
        servers.Of(id) is var (server, bookId) ? server.ChaptersOf(bookId) : [];

    public bool IsAvailableOffline(string id) => false;
}
