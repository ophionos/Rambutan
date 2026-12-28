using System.Globalization;
using System.Collections.Concurrent;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>
/// The connected servers, for the app's lifetime. Nothing is read from the keyring and
/// nothing is sent before <see cref="LoadAsync"/>, or while <paramref name="isOn"/> says no.
/// </summary>
/// <param name="directory">Where the lists are kept: <c>audiobooks</c> in the profile's folder.</param>
public sealed class AudiobookServers(
    IAudiobookServerStore store, AudiobookHttp http, SpokenPlaces places, string directory, Func<bool> isOn, TimeProvider? clock = null)
{
    /// <summary>What a chapter or a file without a title is called, by its number.</summary>
    public Func<int, string> UntitledChapter { get; init; } = number => number.ToString(CultureInfo.InvariantCulture);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly AudiobookServerFinder _finder = new(http);
    private readonly AudiobookSignIn _signIn = new(http);
    private readonly Lock _gate = new();
    /// <summary>Held while the vault is written: one refreshed token must not undo another's.</summary>
    private readonly SemaphoreSlim _saving = new(1, 1);
    private volatile IReadOnlyList<ConnectedServer> _servers = [];
    /// <summary>What was last given to keep, by key: a session takes its new tokens only
    /// once they are kept, so it can still have the old ones when another server saves.</summary>
    private readonly ConcurrentDictionary<string, AudiobookServer> _kept = new();
    private Task? _loading;
    private string? _deviceId;

    public string Directory => directory;

    /// <summary>In the order they were connected.</summary>
    public IReadOnlyList<ConnectedServer> All => _servers;

    public bool IsLoaded { get; private set; }

    /// <summary>A server was connected, signed in again or disconnected. On any thread.</summary>
    public event Action? Changed;

    /// <summary>The sign-ins couldn't be kept: the next start asks for them again. On any thread.</summary>
    public event Action? SaveFailed;

    public ConnectedServer? Find(string? serverKey)
    {
        foreach (var server in _servers)
        {
            if (server.Key == serverKey)
                return server;
        }
        return null;
    }

    /// <summary>The server and the book of a spoken id, or null when its server isn't connected.</summary>
    public (ConnectedServer Server, string BookId)? Of(string? id) =>
        SpokenIds.IsAudiobook(id) && SpokenIds.Parts(id) is var (key, bookId) && Find(key) is { } server ? (server, bookId) : null;

    /// <summary>Reads the kept servers, once. Off the caller's thread: the keyring may take a while.</summary>
    public Task LoadAsync()
    {
        lock (_gate)
            return _loading ??= Task.Run(Load);
    }

    private void Load()
    {
        List<ConnectedServer> loaded = [.. store.Load().Select(Make)];
        lock (_gate)
        {
            // One that was connected while the keyring was being read stays.
            loaded.AddRange(_servers.Where(s => loaded.All(l => l.Key != s.Key)));
            _servers = loaded;
            IsLoaded = true;
        }
        Changed?.Invoke();
    }

    /// <exception cref="AudiobookException"/>
    public Task<FoundServer> FindAsync(string? address, CancellationToken ct)
    {
        ThrowIfOff();
        return _finder.FindAsync(address, ct);
    }

    /// <exception cref="AudiobookException"/>
    public async Task<ConnectedServer> ConnectWithPasswordAsync(FoundServer found, string username, string password, CancellationToken ct)
    {
        ThrowIfOff();
        return await AddAsync(await _signIn.WithPasswordAsync(found, username, password, ct).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <exception cref="AudiobookException"/>
    public async Task<ConnectedServer> ConnectWithKeyAsync(FoundServer found, string key, CancellationToken ct)
    {
        ThrowIfOff();
        return await AddAsync(await _signIn.WithKeyAsync(found, key, ct).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>Forgets the server, its list and its covers, and tells it the sign-in is
    /// over when it answers. The listening places stay.</summary>
    public async Task DisconnectAsync(ConnectedServer server)
    {
        lock (_gate)
            _servers = [.. _servers.Where(s => s != server)];
        Changed?.Invoke();
        _kept.TryRemove(server.Key, out _);
        await SaveAsync().ConfigureAwait(false);
        try
        {
            File.Delete(BookListStore.PathOf(directory, server.Key));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("audiobooks", $"couldn't delete the list of {server.Session.Server}: {ex.Message}");
        }
        try
        {
            using var limited = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await server.Client.SignOutAsync(limited.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AudiobookException or OperationCanceledException)
        {
            AppLog.Write("audiobooks", $"couldn't end the session at {server.Session.Server}: {ex.Message}");
        }
    }

    private async Task<ConnectedServer> AddAsync(AudiobookServer signedIn)
    {
        await LoadAsync().ConfigureAwait(false);
        ConnectedServer server;
        lock (_gate)
        {
            if (Find(signedIn.Key) is { } known)
            {
                server = known;
            }
            else
            {
                server = Make(signedIn);
                _servers = [.. _servers, server];
            }
        }
        server.SetReadOnly(false);
        server.Session.Replace(signedIn);
        await SaveAsync(signedIn).ConfigureAwait(false);
        Changed?.Invoke();
        return server;
    }

    private ConnectedServer Make(AudiobookServer server)
    {
        var session = new ServerSession(server, http, SaveAsync, isOn, _clock);
        IAudiobookClient client = server.Kind is AudiobookServerKind.Audiobookshelf
            ? new AudiobookshelfClient(session, _deviceId ??= DeviceIdStore.Load(directory), http.Version, _clock)
            : new BookOrbitClient(session, _clock);
        return new ConnectedServer(session, client, new BookListStore(directory, server.Key), places, UntitledChapter);
    }

    private Task SaveAsync(AudiobookServer changed)
    {
        _kept[changed.Key] = changed;
        return SaveAsync();
    }

    private async Task SaveAsync()
    {
        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            var kept = _servers.Select(s => _kept.GetValueOrDefault(s.Key) ?? s.Session.Server).ToList();
            if (!await Task.Run(() => store.Save(kept)).ConfigureAwait(false))
            {
                AppLog.Write("audiobooks", "couldn't keep the servers' sign-ins; the next start will ask for them");
                SaveFailed?.Invoke();
            }
        }
        finally
        {
            _saving.Release();
        }
    }

    private void ThrowIfOff()
    {
        if (!isOn())
            throw new AudiobookException(AudiobookProblem.Off);
    }
}
