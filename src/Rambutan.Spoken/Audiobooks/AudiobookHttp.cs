using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rambutan.Core.Audiobooks;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>The certificate a server gave isn't trusted. Thrown while connecting, so
/// it can be told apart from a server that doesn't speak TLS at all.</summary>
internal sealed class UntrustedCertificateException(SslPolicyErrors errors)
    : AuthenticationException($"the certificate isn't trusted ({errors})");

/// <summary>An answer, read whole.</summary>
internal sealed record ServerAnswer(HttpStatusCode Status, byte[] Body, DateTimeOffset? Date)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;

    /// <exception cref="AudiobookException">It isn't JSON.</exception>
    public JsonElement Json()
    {
        try
        {
            return JsonDocument.Parse(Body).RootElement;
        }
        catch (JsonException ex)
        {
            throw new AudiobookException(AudiobookProblem.BadAnswer, inner: ex);
        }
    }

    /// <summary>The code BookOrbit names an error by, or null.</summary>
    public string? ErrorCode
    {
        get
        {
            try
            {
                return JsonDocument.Parse(Body).RootElement.Text("errorCode");
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}

/// <summary>
/// The requests to the audiobook servers. It follows no redirect and sends no cookie,
/// so a credential reaches only the address it was given for; every answer is bounded
/// in time and size. Nothing here logs an address or a header.
/// </summary>
public sealed class AudiobookHttp
{
    /// <summary>A page of a large library, or an account's progress in every book.</summary>
    internal const int MaxAnswer = 32 * 1024 * 1024;
    internal const int MaxCover = 12 * 1024 * 1024;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly string _userAgent;

    /// <param name="handler">Null for the real one; it must follow no redirect.</param>
    /// <param name="version">The app's, for the User-Agent, which says nothing else.</param>
    public AudiobookHttp(string version, HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? NewHandler()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        _userAgent = $"Rambutan/{version}";
        Version = version;
    }

    public string Version { get; }

    internal static SocketsHttpHandler NewHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        SslOptions =
        {
            // The same check as without it; it only says why it failed.
            RemoteCertificateValidationCallback = (_, _, _, errors) =>
                errors is SslPolicyErrors.None ? true : throw new UntrustedCertificateException(errors),
        },
    };

    /// <summary>Sends one request and reads the answer, whatever its status.</summary>
    /// <param name="token">Sent as a bearer token.</param>
    /// <exception cref="AudiobookException">No answer, or one that can't be used: a
    /// redirect, or more than <paramref name="maxBytes"/>.</exception>
    internal async Task<ServerAnswer> SendAsync(
        HttpMethod method, Uri address, string? token = null, JsonObject? body = null,
        (string Name, string Value)? header = null, int maxBytes = MaxAnswer, TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, address);
        request.Headers.UserAgent.ParseAdd(_userAgent);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (header is { } extra)
            request.Headers.TryAddWithoutValidation(extra.Name, extra.Value);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(timeout ?? Timeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limited.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var to = response.Headers.Location is { } location ? new Uri(address, location) : null;
                throw new AudiobookException(AudiobookProblem.Redirected, to is null ? null : Without(to));
            }
            return new ServerAnswer(
                response.StatusCode, await ReadAsync(response.Content, maxBytes, limited.Token).ConfigureAwait(false), response.Headers.Date);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AudiobookException(AudiobookProblem.Unreachable, inner: ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or AuthenticationException)
        {
            for (Exception? cause = ex; cause is not null; cause = cause.InnerException)
            {
                if (cause is UntrustedCertificateException)
                    throw new AudiobookException(AudiobookProblem.Certificate, inner: ex);
            }
            throw new AudiobookException(AudiobookProblem.Unreachable, inner: ex);
        }
    }

    /// <summary>An address to show: no name, password or query.</summary>
    private static string Without(Uri address) => $"{address.Scheme}://{address.Authority}{address.AbsolutePath}".TrimEnd('/');

    private static async Task<byte[]> ReadAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength > maxBytes)
            throw new AudiobookException(AudiobookProblem.BadAnswer);
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var whole = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (whole.Length + read > maxBytes)
                throw new AudiobookException(AudiobookProblem.BadAnswer);
            whole.Write(buffer, 0, read);
        }
        return whole.ToArray();
    }
}
