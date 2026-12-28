using System.Net;
using System.Text.Json;
using Rambutan.Core.Audiobooks;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>A server that answered at the address the user typed.</summary>
/// <param name="Address">Where it answered, which may have more path than was typed.</param>
/// <param name="Version">Null when it only says it once signed in.</param>
/// <param name="TakesPassword">Whether it has a sign-in by name and password of its own.</param>
public sealed record FoundServer(AudiobookServerKind Kind, Uri Address, string? Version, bool TakesPassword)
{
    public bool IsEncrypted => Address.Scheme == Uri.UriSchemeHttps;
}

/// <summary>Finds which server answers at an address, with public requests only.</summary>
internal sealed class AudiobookServerFinder(AudiobookHttp http)
{
    private const int MaxAnswer = 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    /// <exception cref="AudiobookException">None does; the problem says why.</exception>
    public async Task<FoundServer> FindAsync(string? typed, CancellationToken ct)
    {
        var candidates = ServerAddress.Candidates(typed);
        if (candidates.Count == 0)
            throw new AudiobookException(AudiobookProblem.NotAnAddress);

        AudiobookException? unreachable = null, redirected = null;
        var answered = false;
        var silent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            // What doesn't answer at one path doesn't at the next.
            var place = $"{candidate.Scheme}://{candidate.Authority}";
            if (silent.Contains(place))
                continue;
            try
            {
                if (await ProbeAsync(candidate, ct).ConfigureAwait(false) is { } found)
                    return found;
                answered = true;
            }
            catch (AudiobookException ex) when (ex.Problem is AudiobookProblem.Unreachable)
            {
                unreachable ??= ex;
                silent.Add(place);
            }
            catch (AudiobookException ex) when (ex.Problem is AudiobookProblem.Redirected)
            {
                redirected ??= ex;
            }
        }
        // A certificate that isn't trusted ends the search above: going on over http
        // would send the password in the open without having asked.
        throw redirected
            ?? (answered ? new AudiobookException(AudiobookProblem.NotAServer)
                : unreachable ?? new AudiobookException(AudiobookProblem.Unreachable));
    }

    private async Task<FoundServer?> ProbeAsync(Uri address, CancellationToken ct)
    {
        if (await GetAsync(address, "status", ct).ConfigureAwait(false) is var (abs, status) && IsAudiobookshelf(status))
        {
            var version = status.Text("serverVersion");
            Require(version, AudiobookshelfClient.MinVersion);
            // Before the setup is done it has no one to sign in as; that reads as a wrong password.
            var methods = status.Texts("authMethods");
            return new FoundServer(AudiobookServerKind.Audiobookshelf, abs, version, methods.Count == 0 || methods.Contains("local"));
        }

        var identity = await GetAsync(address, "api/v1/server-identity", ct).ConfigureAwait(false);
        // Before 3.5.0 only its sign-in options tell it apart.
        if (identity is var (named, product) && product.Text("product") == "bookorbit")
            address = named;
        else if (identity is not null)
            return null;
        if (await GetAsync(address, "api/v1/auth/login-options", ct).ConfigureAwait(false) is var (bo, options) &&
            options.Get("passwordLoginEnabled") is { ValueKind: JsonValueKind.True or JsonValueKind.False } password)
        {
            return new FoundServer(AudiobookServerKind.BookOrbit, bo, null, password.ValueKind is JsonValueKind.True);
        }
        return null;
    }

    private static bool IsAudiobookshelf(JsonElement status) =>
        status.Text("app") == "audiobookshelf" ||
        // Old ones don't name themselves; they are recognized to be called too old.
        (status.Get("app") is null && status.Get("isInit") is not null && status.Get("authMethods") is not null);

    /// <summary>The answer and the address it came from; null when it isn't JSON.
    /// Follows a redirect only within the host, and never from https to http.</summary>
    private async Task<(Uri Address, JsonElement Json)?> GetAsync(Uri address, string path, CancellationToken ct)
    {
        for (var hop = 0; ; hop++)
        {
            try
            {
                var answer = await http.SendAsync(
                    HttpMethod.Get, ServerAddress.Append(address, path), maxBytes: MaxAnswer, timeout: Timeout, ct: ct).ConfigureAwait(false);
                return answer.Status is HttpStatusCode.OK && answer.Json() is { ValueKind: JsonValueKind.Object } json ? (address, json) : null;
            }
            catch (AudiobookException ex) when (ex.Problem is AudiobookProblem.BadAnswer)
            {
                return null;
            }
            catch (AudiobookException ex) when (ex.Problem is AudiobookProblem.Redirected && ex.Detail is { } detail)
            {
                var to = new Uri(detail);
                if (!to.Host.Equals(address.Host, StringComparison.OrdinalIgnoreCase))
                    throw;
                if (hop == 3 || (address.Scheme == Uri.UriSchemeHttps && to.Scheme != Uri.UriSchemeHttps) ||
                    !detail.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                address = new Uri(detail[..^(path.Length + 1)]);
            }
        }
    }

    internal static void Require(string? version, Version min)
    {
        if (ParseVersion(version) is not { } has || has < min)
            throw new AudiobookException(AudiobookProblem.TooOld, min.ToString(3));
    }

    /// <summary>"v2.26.0-beta" is 2.26.0.</summary>
    internal static Version? ParseVersion(string? text)
    {
        var digits = text?.Trim().TrimStart('v', 'V') ?? "";
        var end = digits.TakeWhile(c => char.IsAsciiDigit(c) || c == '.').Count();
        return Version.TryParse(digits[..end].TrimEnd('.'), out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }
}
