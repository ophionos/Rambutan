using System.Net;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Podcasts;

/// <param name="Feed">Null when it hasn't changed since the validators asked with.</param>
/// <param name="MovedTo">The feed's new address, when its server says it moved for good.</param>
public sealed record FeedAnswer(ParsedFeed? Feed, string? MovedTo, string? ETag, string? LastModified);

/// <summary>Reads feeds and their chapters files from the shows' own servers.</summary>
public sealed class PodcastFeedClient(PodcastWeb web)
{
    /// <summary>The longest feeds, of daily shows with full notes, are near 20 MB.</summary>
    public const long MaxFeedBytes = 32L * 1024 * 1024;

    private const int MaxValidator = 512;

    /// <param name="etag">With <paramref name="lastModified"/>, what the last answer gave to ask "changed since?" with.</param>
    /// <exception cref="PodcastException"/>
    public async Task<FeedAnswer> ReadAsync(string url, string? etag, string? lastModified, CancellationToken ct)
    {
        using var answer = await web.GetAsync(url, request =>
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.9, */*;q=0.5");
            if (etag is not null)
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            if (lastModified is not null)
                request.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
        }, ct);
        var movedTo = answer.MovedTo?.AbsoluteUri;
        if (answer.Response.StatusCode == HttpStatusCode.NotModified && (etag ?? lastModified) is not null)
            return new(null, movedTo, etag, lastModified);

        var bytes = await web.ReadAsync(answer, MaxFeedBytes, ct);
        var charset = answer.Response.Content.Headers.ContentType?.CharSet;
        // The key comes from the address that lasts, not from where a temporary redirect led today.
        var lasting = answer.MovedTo ?? new Uri(url);
        var feed = await Task.Run(() => FeedParser.Parse(bytes, lasting, charset), ct);
        return new(feed, movedTo, Header(answer, "ETag"), Header(answer, "Last-Modified"));
    }

    /// <summary>The raw file, for a downloaded episode to keep.</summary>
    /// <exception cref="PodcastException"/>
    public async Task<byte[]> ReadChaptersFileAsync(string url, CancellationToken ct)
    {
        using var answer = await web.GetAsync(url, null, ct);
        return await web.ReadAsync(answer, ChaptersFile.MaxBytes, ct);
    }

    /// <exception cref="PodcastException"/>
    public async Task<IReadOnlyList<Chapter>> ReadChaptersAsync(string url, CancellationToken ct) =>
        ChaptersFile.Parse(await ReadChaptersFileAsync(url, ct));

    /// <summary>Asks for an episode's first bytes, to say why it doesn't open.</summary>
    /// <returns>Null when its server serves it.</returns>
    public async Task<PodcastFailure?> CheckAudioAsync(string url, CancellationToken ct)
    {
        try
        {
            using var answer = await web.GetAsync(url, r => r.Headers.TryAddWithoutValidation("Range", "bytes=0-1"), ct);
            if (!answer.Response.IsSuccessStatusCode)
                return PodcastWeb.FailureOf(answer.Response.StatusCode);
            return IsPage(answer.Response) ? PodcastFailure.NotAudio : null;
        }
        catch (PodcastException ex)
        {
            return ex.Failure;
        }
    }

    /// <summary>A page in place of the audio: a hotel's sign-in, a host's "not found".</summary>
    internal static bool IsPage(HttpResponseMessage response) =>
        response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml";

    private static string? Header(WebAnswer answer, string name)
    {
        var response = answer.Response;
        if (!response.Headers.TryGetValues(name, out var values) && !response.Content.Headers.TryGetValues(name, out values))
            return null;
        return values.FirstOrDefault() is { Length: > 0 and <= MaxValidator } value ? value : null;
    }
}
