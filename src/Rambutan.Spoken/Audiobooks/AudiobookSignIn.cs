using System.Net;
using System.Text.Json.Nodes;
using Rambutan.Core.Audiobooks;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>
/// Signs in to a found server and gives what is kept of it. Each call is one attempt:
/// a wrong password is never tried again, since both servers lock out who guesses.
/// </summary>
internal sealed class AudiobookSignIn(AudiobookHttp http)
{
    /// <param name="password">Goes into the one request and nowhere else.</param>
    public Task<AudiobookServer> WithPasswordAsync(FoundServer server, string username, string password, CancellationToken ct) =>
        server.Kind is AudiobookServerKind.Audiobookshelf
            ? AudiobookshelfPasswordAsync(server, username, password, ct)
            : BookOrbitPasswordAsync(server, username, password, ct);

    public async Task<AudiobookServer> WithKeyAsync(FoundServer server, string key, CancellationToken ct)
    {
        key = key.Trim();
        // A key with a line break or a space in it can't be sent as a header.
        if (key.Length == 0 || key.Any(c => c is <= ' ' or > '~'))
            throw new AudiobookException(AudiobookProblem.KeyRefused);
        var path = server.Kind is AudiobookServerKind.Audiobookshelf ? "api/me" : "api/v1/auth/me";
        var answer = await http.SendAsync(HttpMethod.Get, ServerAddress.Append(server.Address, path), key, ct: ct).ConfigureAwait(false);
        if (answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new AudiobookException(AudiobookProblem.KeyRefused);
        ThrowUnlessSuccess(answer);
        var name = answer.Json().Text("username") ?? throw new AudiobookException(AudiobookProblem.BadAnswer);
        if (server.Kind is AudiobookServerKind.BookOrbit)
            await CheckBookOrbitVersionAsync(server.Address, key, ct).ConfigureAwait(false);
        return new AudiobookServer(server.Kind, server.Address, name) { ApiKey = key };
    }

    private async Task<AudiobookServer> AudiobookshelfPasswordAsync(
        FoundServer server, string username, string password, CancellationToken ct)
    {
        var answer = await http.SendAsync(
            HttpMethod.Post, ServerAddress.Append(server.Address, "login"),
            body: new JsonObject { ["username"] = username, ["password"] = password },
            // Else the refresh token comes only as a cookie.
            header: ("x-return-tokens", "true"), ct: ct).ConfigureAwait(false);
        switch (answer.Status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest:
                throw new AudiobookException(AudiobookProblem.WrongPassword);
            case HttpStatusCode.TooManyRequests:
                throw new AudiobookException(AudiobookProblem.TooManyAttempts);
        }
        ThrowUnlessSuccess(answer);
        var json = answer.Json();
        if (json.Get("serverSettings")?.Text("version") is { } version)
            AudiobookServerFinder.Require(version, AudiobookshelfClient.MinVersion);
        if (json.Get("user") is not { } user || user.Text("accessToken") is not { } access || user.Text("refreshToken") is not { } refresh)
            throw new AudiobookException(AudiobookProblem.TooOld, AudiobookshelfClient.MinVersion.ToString(3));
        return new AudiobookServer(server.Kind, server.Address, user.Text("username") ?? username)
        {
            AccessToken = access,
            RefreshToken = refresh,
        };
    }

    private async Task<AudiobookServer> BookOrbitPasswordAsync(
        FoundServer server, string username, string password, CancellationToken ct)
    {
        var answer = await http.SendAsync(
            HttpMethod.Post, ServerAddress.Append(server.Address, "api/v1/auth/login"),
            body: new JsonObject
            {
                ["username"] = username,
                ["password"] = password,
                ["clientKind"] = "native",
                // Shown in the account's list of sessions; the computer isn't named.
                ["deviceLabel"] = "Rambutan",
            }, ct: ct).ConfigureAwait(false);
        switch (answer.Status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                throw new AudiobookException(answer.ErrorCode switch
                {
                    "account_locked" => AudiobookProblem.AccountLocked,
                    "password_auth_disabled" => AudiobookProblem.PasswordSignInOff,
                    _ => AudiobookProblem.WrongPassword,
                });
            case HttpStatusCode.TooManyRequests:
                throw new AudiobookException(AudiobookProblem.TooManyAttempts);
            // It refuses a field it doesn't know, as one before clientKind does.
            case HttpStatusCode.BadRequest:
                throw new AudiobookException(AudiobookProblem.TooOld, BookOrbitClient.MinVersion.ToString(3));
        }
        ThrowUnlessSuccess(answer);
        var json = answer.Json();
        if (json.Text("accessToken") is not { } access || json.Text("refreshToken") is not { } refresh)
            throw new AudiobookException(AudiobookProblem.TooOld, BookOrbitClient.MinVersion.ToString(3));
        if (json.Get("user")?.Is("isDefaultPassword") == true)
            throw new AudiobookException(AudiobookProblem.DefaultPassword);
        await CheckBookOrbitVersionAsync(server.Address, access, ct).ConfigureAwait(false);
        return new AudiobookServer(server.Kind, server.Address, json.Get("user")?.Text("username") ?? username)
        {
            AccessToken = access,
            RefreshToken = refresh,
        };
    }

    /// <summary>It says its version only once signed in. One that doesn't is let through:
    /// the sign-in it just took is itself of a version that will do.</summary>
    private async Task CheckBookOrbitVersionAsync(Uri address, string token, CancellationToken ct)
    {
        var answer = await http.SendAsync(HttpMethod.Get, ServerAddress.Append(address, "api/v1/app-info"), token, ct: ct).ConfigureAwait(false);
        if (answer.IsSuccess && AudiobookServerFinder.ParseVersion(answer.Json().Text("version")) is { } version &&
            // A build from source says 0.0.0.
            version.Major > 0 && version < BookOrbitClient.MinVersion)
        {
            throw new AudiobookException(AudiobookProblem.TooOld, BookOrbitClient.MinVersion.ToString(3));
        }
    }

    internal static void ThrowUnlessSuccess(ServerAnswer answer)
    {
        if (answer.IsSuccess)
            return;
        throw new AudiobookException(answer.Status switch
        {
            HttpStatusCode.Unauthorized => AudiobookProblem.SignInAgain,
            HttpStatusCode.Forbidden => answer.ErrorCode == "API_KEY_READ_ONLY" ? AudiobookProblem.ReadOnlyKey : AudiobookProblem.Refused,
            HttpStatusCode.NotFound => AudiobookProblem.NotFound,
            HttpStatusCode.TooManyRequests => AudiobookProblem.TooManyAttempts,
            >= HttpStatusCode.InternalServerError => AudiobookProblem.ServerError,
            _ => AudiobookProblem.BadAnswer,
        });
    }
}
