using Rambutan.Core.Models;
using Rambutan.Core.Spoken;

namespace Rambutan.Core.Podcasts;

/// <summary>A show, as its feed describes it.</summary>
/// <param name="Key">Made from <paramref name="FeedUrl"/>, so the same feed always has
/// the same one; part of its episodes' ids.</param>
/// <param name="FeedUrl">http or https. It may hold a private feed's secret, so it is
/// never logged or shown to another service.</param>
/// <param name="Description">Plain text: the feed's HTML is taken out.</param>
public sealed record Podcast(
    string Key, string FeedUrl, string Title, string? Author = null, string? ArtworkUrl = null,
    string? Homepage = null, string? Description = null);

/// <param name="Key">Made from the feed's guid for it, else its audio's address.</param>
/// <param name="AudioUrl">http or https; may hold a private feed's secret, as the feed's may.</param>
/// <param name="ChaptersUrl">The Podcasting 2.0 chapters file, when the feed names one.</param>
/// <param name="Homepage">The episode's own web page, when the feed names one.</param>
/// <param name="Number">Its number in the feed, when it says one.</param>
public sealed record Episode(
    string Key, string Title, string AudioUrl, DateTimeOffset? PublishedAt = null, TimeSpan? Duration = null,
    string? Description = null, string? ArtworkUrl = null, string? ChaptersUrl = null, int? Season = null,
    int? Number = null, long? SizeBytes = null, string? MediaType = null,
    string? Homepage = null)
{
    public string IdIn(Podcast show) => SpokenIds.Podcast(show.Key, Key);

    /// <summary>As the queue holds it: the show is its artist.</summary>
    public TrackInfo ToTrack(Podcast show) => new()
    {
        VideoId = IdIn(show),
        Title = Title,
        Artists = [new ArtistRef(show.Title, null)],
        Duration = Duration,
        ThumbnailUrl = ArtworkUrl ?? show.ArtworkUrl,
    };
}

/// <summary>A show the user follows.</summary>
/// <param name="ETag">What the feed's server gave to ask "changed since?" with, as <paramref name="LastModified"/>.</param>
public sealed record Subscription(
    Podcast Show, DateTimeOffset SubscribedAt, DateTimeOffset? RefreshedAt = null, string? ETag = null,
    string? LastModified = null);
