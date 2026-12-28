using System.Text.Json;
using System.Text.Json.Serialization;
using Rambutan.Core.Podcasts;

namespace Rambutan.Spoken.Podcasts;

/// <summary>A show the directory knows.</summary>
public sealed record DirectoryShow(string Title, string? Author, string FeedUrl, string? ArtworkUrl, int? EpisodeCount);

/// <summary>Apple's podcast directory, asked only when the user searches or pastes an
/// Apple Podcasts link.</summary>
public sealed class PodcastDirectory(PodcastWeb web)
{
    private const string Host = "https://itunes.apple.com";
    private static readonly Uri Address = new(Host);
    private const long MaxBytes = 4L * 1024 * 1024;

    /// <summary>Those with a feed; a show only Apple has none for others.</summary>
    /// <exception cref="PodcastException"/>
    public Task<IReadOnlyList<DirectoryShow>> SearchAsync(string term, CancellationToken ct) =>
        AskAsync($"{Host}/search?media=podcast&entity=podcast&limit=50&term={Uri.EscapeDataString(term)}", ct);

    /// <param name="id">The number in its Apple Podcasts link.</param>
    /// <returns>Null when Apple doesn't know it or it has no feed.</returns>
    /// <exception cref="PodcastException"/>
    public async Task<DirectoryShow?> LookUpAsync(string id, CancellationToken ct) =>
        (await AskAsync($"{Host}/lookup?entity=podcast&id={Uri.EscapeDataString(id)}", ct)).FirstOrDefault();

    private async Task<IReadOnlyList<DirectoryShow>> AskAsync(string url, CancellationToken ct)
    {
        using var answer = await web.GetAsync(url, null, ct);
        var bytes = await web.ReadAsync(answer, MaxBytes, ct);
        DirectoryAnswer? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(bytes, DirectoryJsonContext.Default.DirectoryAnswer);
        }
        catch (JsonException ex)
        {
            throw new PodcastException(PodcastFailure.ServerError, "the directory's answer isn't one this build reads", ex);
        }
        return
        [
            .. (parsed?.Results ?? [])
                .Select(r => r is null || WebAddress.Clean(r.FeedUrl, Address) is not { } feed || NotesText.OneLine(r.CollectionName) is not { } title
                    ? null
                    : new DirectoryShow(title, NotesText.OneLine(r.ArtistName), feed,
                        WebAddress.Clean(r.ArtworkUrl600, Address) ?? WebAddress.Clean(r.ArtworkUrl100, Address), r.TrackCount is > 0 ? r.TrackCount : null))
                .OfType<DirectoryShow>().DistinctBy(s => s.FeedUrl),
        ];
    }
}

internal sealed class DirectoryAnswer
{
    public List<DirectoryResult?>? Results { get; set; }
}

internal sealed class DirectoryResult
{
    public string? CollectionName { get; set; }
    public string? ArtistName { get; set; }
    public string? FeedUrl { get; set; }
    public string? ArtworkUrl600 { get; set; }
    public string? ArtworkUrl100 { get; set; }
    public int? TrackCount { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DirectoryAnswer))]
internal sealed partial class DirectoryJsonContext : JsonSerializerContext;
