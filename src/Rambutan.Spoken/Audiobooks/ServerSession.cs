using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Diagnostics;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>
/// The signed-in requests to one server, and the tokens' upkeep. Both servers give a
/// new refresh token at each use, and one of them ends the session when an old one is
/// used late. So all requests share one refresh, it runs to its end whoever stops
/// waiting, and the new token is saved before anything uses it. A refused refresh
/// ends the sign-in and is not tried again.
/// </summary>
/// <param name="save">Keeps the changed server; it may take a while (a keyring).</param>
/// <param name="isOn">Whether requests may go out at all.</param>
internal sealed class ServerSession(
    AudiobookServer server, AudiobookHttp http, Func<AudiobookServer, Task> save, Func<bool> isOn, TimeProvider clock)
{
    /// <summary>A token with less left is changed before it is used, so a request in
    /// flight doesn't outlive it.</summary>
    private static readonly TimeSpan Spare = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private volatile AudiobookServer _server = server;
    private Task? _refreshing;
    private TimeSpan _clockOffset;

    public AudiobookServer Server => _server;

    /// <summary>Nothing is left to sign in with; the user has to.</summary>
    public bool NeedsSignIn => _server is { ApiKey: null, AccessToken: null, RefreshToken: null };

    public event Action? NeedsSignInChanged;

    /// <summary>How far the server's clock is ahead of this one. The places are compared
    /// by time, and one of the two may be set wrong.</summary>
    public TimeSpan ClockOffset
    {
        get { lock (_gate) return _clockOffset; }
    }

    /// <summary>The user signed in again.</summary>
    public void Replace(AudiobookServer server)
    {
        lock (_gate)
            _server = server;
        NeedsSignInChanged?.Invoke();
    }

    /// <summary>Sends a signed-in request; the answer's status is the caller's to read,
    /// except a 401, which was answered with one refresh and one more try.</summary>
    /// <exception cref="AudiobookException"/>
    public async Task<ServerAnswer> SendAsync(
        HttpMethod method, string path, JsonObject? body = null, int maxBytes = AudiobookHttp.MaxAnswer,
        (string Name, string Value)? header = null, CancellationToken ct = default)
    {
        var token = await TokenAsync(Spare, ct).ConfigureAwait(false);
        var answer = await RawAsync(method, path, token, body, maxBytes, header, ct).ConfigureAwait(false);
        if (answer.Status is not HttpStatusCode.Unauthorized)
            return answer;

        if (_server.ApiKey is null)
        {
            await RefreshAsync(token, ct).ConfigureAwait(false);
            token = _server.AccessToken ?? throw new AudiobookException(AudiobookProblem.SignInAgain);
            answer = await RawAsync(method, path, token, body, maxBytes, header, ct).ConfigureAwait(false);
            if (answer.Status is not HttpStatusCode.Unauthorized)
                return answer;
        }
        await EndAsync(token).ConfigureAwait(false);
        throw new AudiobookException(AudiobookProblem.SignInAgain);
    }

    /// <summary>As <see cref="SendAsync"/>, without a credential: for what a server gives anyone.</summary>
    public Task<ServerAnswer> SendPublicAsync(
        string path, int maxBytes, (string Name, string Value)? header, CancellationToken ct) =>
        RawAsync(HttpMethod.Get, path, null, null, maxBytes, header, ct);

    /// <summary>Asks for the first byte of a file the player will open, so that one that
    /// is gone, or served from another address, is said in words here. The player
    /// would only fail to open it.</summary>
    public async Task CheckFileAsync(string path, bool isPublic, CancellationToken ct)
    {
        const int enough = 64 * 1024;
        (string, string) range = ("Range", "bytes=0-0");
        ServerAnswer answer;
        try
        {
            answer = isPublic
                ? await SendPublicAsync(path, enough, range, ct).ConfigureAwait(false)
                : await SendAsync(HttpMethod.Get, path, maxBytes: enough, header: range, ct: ct).ConfigureAwait(false);
        }
        catch (AudiobookException ex) when (ex.Problem is AudiobookProblem.BadAnswer)
        {
            return; // The whole file, from a server that knows no ranges: it is there.
        }
        AudiobookSignIn.ThrowUnlessSuccess(answer);
    }

    /// <summary>Tells the server the sign-in is over. One try, and only with what is
    /// there: a token that ran out isn't renewed to be given up.</summary>
    public async Task SignOutAsync(string path, (string Name, string Value)? header, JsonObject? body, CancellationToken ct)
    {
        ThrowIfOff();
        await http.SendAsync(
            HttpMethod.Post, ServerAddress.Append(_server.Address, path), _server.AccessToken, body, header, ct: ct).ConfigureAwait(false);
    }

    /// <summary>A token that is good for at least <paramref name="spare"/>, as far as it says.</summary>
    public async Task<string> TokenAsync(TimeSpan spare, CancellationToken ct)
    {
        var server = _server;
        if (server.ApiKey is { } key)
            return key;
        if (server.AccessToken is { } token &&
            (ExpiryOf(token) is not { } expiry || expiry - (clock.GetUtcNow() + ClockOffset) > spare))
        {
            return token;
        }
        await RefreshAsync(server.AccessToken, ct).ConfigureAwait(false);
        return _server.AccessToken ?? throw new AudiobookException(AudiobookProblem.SignInAgain);
    }

    /// <summary>Changes the tokens, unless another request has since <paramref name="failed"/>
    /// was read. Cancelling stops only the wait.</summary>
    public Task RefreshAsync(string? failed, CancellationToken ct)
    {
        Task refresh;
        lock (_gate)
        {
            if (_server.ApiKey is not null || (_server.AccessToken != failed && _server.AccessToken is not null))
                return Task.CompletedTask;
            refresh = _refreshing ??= Task.Run(RunRefreshAsync, CancellationToken.None);
        }
        return refresh.WaitAsync(ct);
    }

    private async Task RunRefreshAsync()
    {
        try
        {
            var old = _server;
            if (old.RefreshToken is not { } refreshToken)
            {
                await EndAsync(old.AccessToken).ConfigureAwait(false);
                throw new AudiobookException(AudiobookProblem.SignInAgain);
            }
            var isAudiobookshelf = old.Kind is AudiobookServerKind.Audiobookshelf;
            ThrowIfOff();
            var answer = await http.SendAsync(
                HttpMethod.Post, ServerAddress.Append(old.Address, isAudiobookshelf ? "auth/refresh" : "api/v1/auth/refresh"),
                body: isAudiobookshelf ? null : new JsonObject { ["refreshToken"] = refreshToken },
                header: isAudiobookshelf ? ("x-refresh-token", refreshToken) : null).ConfigureAwait(false);
            Observe(answer);
            if (answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest)
            {
                AppLog.Write("audiobooks", $"{old} refused to renew the sign-in ({(int)answer.Status}); it has to be made again");
                await EndAsync(old.AccessToken).ConfigureAwait(false);
                throw new AudiobookException(AudiobookProblem.SignInAgain);
            }
            AudiobookSignIn.ThrowUnlessSuccess(answer);
            var json = answer.Json();
            var tokens = isAudiobookshelf ? json.Get("user") ?? json : json;
            if (tokens.Text("accessToken") is not { } access)
                throw new AudiobookException(AudiobookProblem.BadAnswer);
            var renewed = old with { AccessToken = access, RefreshToken = tokens.Text("refreshToken") ?? refreshToken };
            await save(renewed).ConfigureAwait(false);
            AudiobookServer now;
            lock (_gate)
            {
                // Not over a sign-in the user made meanwhile.
                if (ReferenceEquals(_server, old))
                    _server = renewed;
                now = _server;
            }
            if (!ReferenceEquals(now, renewed))
                await save(now).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
                _refreshing = null;
        }
    }

    /// <summary>The sign-in is over: what is left of it is dropped and forgotten on
    /// disk too, so the next start doesn't offer it to the server again.</summary>
    private async Task EndAsync(string? token)
    {
        AudiobookServer ended;
        lock (_gate)
        {
            if ((_server.ApiKey ?? _server.AccessToken) != token || NeedsSignIn)
                return;
            ended = _server = _server with { ApiKey = null, AccessToken = null, RefreshToken = null };
        }
        await save(ended).ConfigureAwait(false);
        NeedsSignInChanged?.Invoke();
    }

    private async Task<ServerAnswer> RawAsync(
        HttpMethod method, string path, string? token, JsonObject? body, int maxBytes,
        (string Name, string Value)? header, CancellationToken ct)
    {
        ThrowIfOff();
        var answer = await http.SendAsync(
            method, ServerAddress.Append(_server.Address, path), token, body, header, maxBytes, ct: ct).ConfigureAwait(false);
        Observe(answer);
        return answer;
    }

    private void ThrowIfOff()
    {
        if (!isOn())
            throw new AudiobookException(AudiobookProblem.Off);
    }

    private void Observe(ServerAnswer answer)
    {
        if (answer.Date is not { } date)
            return;
        var offset = date - clock.GetUtcNow();
        // The header has whole seconds, and the answer took a moment.
        lock (_gate)
            _clockOffset = offset.Duration() < TimeSpan.FromSeconds(5) ? TimeSpan.Zero : offset;
    }

    /// <summary>When a token says it ends; null when it isn't one that says.</summary>
    internal static DateTimeOffset? ExpiryOf(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
            return null;
        try
        {
            var text = parts[1].Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='));
            return JsonDocument.Parse(Encoding.UTF8.GetString(bytes)).RootElement.Number("exp") is { } seconds and > 0 and < 1e11
                ? DateTimeOffset.FromUnixTimeSeconds((long)seconds)
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}
