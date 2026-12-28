using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Rambutan.Core.IO;
using Rambutan.Core.Podcasts;

namespace Rambutan.Spoken.Podcasts;

/// <summary>An answer, after its redirects.</summary>
/// <param name="MovedTo">Where the address has moved for good, when each redirect up
/// to there was a permanent one.</param>
internal sealed record WebAnswer(HttpResponseMessage Response, Uri Address, Uri? MovedTo) : IDisposable
{
    public void Dispose() => Response.Dispose();
}

/// <summary>
/// Requests to the shows' servers. It follows redirects itself, to know a permanent
/// one, and never writes an address anywhere: a private feed's holds its secret, so a
/// log line or an exception names the host only.
/// </summary>
/// <param name="http">One that doesn't follow redirects (<see cref="CreateClient"/>).</param>
/// <param name="timeout">For the headers to arrive, over all the redirects.</param>
public sealed class PodcastWeb(HttpClient http, string userAgent, TimeSpan? timeout = null)
{
    public const int MaxRedirects = 8;

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(30);

    public string UserAgent => userAgent;

    public static HttpClient CreateClient(HttpMessageHandler? handler = null) =>
        new(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

    /// <summary>GETs an address up to its headers; any status comes back.</summary>
    /// <exception cref="PodcastException">No answer came, or it redirects without end or somewhere that isn't the web, or from the internet into the user's network.</exception>
    internal async Task<WebAnswer> GetAsync(string url, Action<HttpRequestMessage>? prepare, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var address = new Uri(url);
        Uri? movedTo = null;
        var isPermanent = true;
        // A sign-in inside the address (a private feed's) goes to that host alone.
        var first = address;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            if (first.UserInfo.Length > 0 && address.Host == first.Host &&
                (address.Scheme == first.Scheme || address.Scheme == Uri.UriSchemeHttps))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(first.UserInfo))));
            }
            prepare?.Invoke(request);
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new PodcastException(PodcastFailure.Unreachable, $"{address.Host} didn't answer in time", ex);
            }
            catch (HttpRequestException ex)
            {
                // Its message names the host and port at most, but an inner one may say more.
                throw new PodcastException(PodcastFailure.Unreachable, $"couldn't reach {address.Host} ({ex.HttpRequestError})");
            }
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                || response.Headers.Location is not { } location)
            {
                return new(response, address, movedTo);
            }

            var permanent = response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.PermanentRedirect;
            response.Dispose();
            if (hop >= MaxRedirects || !Uri.TryCreate(address, location, out var next) || !WebAddress.IsWeb(next) || !WebAddress.MayLeadTo(address, next))
                throw new PodcastException(PodcastFailure.ServerError, $"{address.Host} redirects nowhere");
            isPermanent &= permanent;
            // Not for good back to plain http: what was private on the way stays so next time.
            if (isPermanent && !(address.Scheme == Uri.UriSchemeHttps && next.Scheme == Uri.UriSchemeHttp))
                movedTo = next;
            else
                isPermanent = false;
            address = next;
        }
    }

    /// <summary>The body, or why there is none.</summary>
    /// <exception cref="PodcastException"/>
    internal async Task<byte[]> ReadAsync(WebAnswer answer, long maxBytes, CancellationToken ct)
    {
        ThrowForStatus(answer);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // A slow server may take a while over a long feed, but not forever.
        limit.CancelAfter(_timeout * 4);
        try
        {
            if (answer.Response.Content.Headers.ContentLength > maxBytes)
                throw new InputTooLargeException(maxBytes);
            await using var stream = await answer.Response.Content.ReadAsStreamAsync(limit.Token);
            return await BoundedRead.ReadAllAsync(stream, maxBytes, limit.Token);
        }
        catch (InputTooLargeException ex)
        {
            throw new PodcastException(PodcastFailure.TooLarge, $"{answer.Address.Host} sent more than {maxBytes} bytes", ex);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException ||
            (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new PodcastException(PodcastFailure.Unreachable, $"{answer.Address.Host} stopped answering");
        }
    }

    /// <exception cref="PodcastException">Unless it is a success.</exception>
    internal static void ThrowForStatus(WebAnswer answer)
    {
        if (!answer.Response.IsSuccessStatusCode)
            throw new PodcastException(FailureOf(answer.Response.StatusCode), $"{answer.Address.Host} answered {(int)answer.Response.StatusCode}");
    }

    internal static PodcastFailure FailureOf(HttpStatusCode status) => status switch
    {
        HttpStatusCode.NotFound or HttpStatusCode.Gone => PodcastFailure.NotFound,
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.PaymentRequired => PodcastFailure.NeedsSignIn,
        _ => PodcastFailure.ServerError,
    };
}
