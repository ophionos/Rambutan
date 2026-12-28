using System.Text.Json.Serialization;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Podcasts;

namespace Rambutan.Spoken.Podcasts;

/// <summary>
/// The followed shows (<c>podcasts.json</c>) and each one's episodes as its feed last
/// listed them (<c>podcasts/&lt;key&gt;.json</c>), in the profile's folder. The first is the
/// user's own; the second only saves asking the feeds again. One caller at a time.
/// </summary>
public sealed class PodcastStore(string dataDirectory)
{
    private readonly string _feeds = Path.Combine(dataDirectory, "podcasts");
    private readonly VersionedFile<SavedSubscriptions> _file = new(
        Path.Combine(dataDirectory, "podcasts.json"), SavedSubscriptions.CurrentVersion,
        PodcastsJsonContext.Default.SavedSubscriptions, "podcasts");

    /// <summary>False when the file is a newer build's or couldn't be read or moved:
    /// the page says so, and nothing is followed or left.</summary>
    public bool CanSave => _file.CanSave;

    public IReadOnlyList<Subscription> Load() =>
        [.. (_file.Load()?.Shows ?? []).Select(ToSubscription).OfType<Subscription>().DistinctBy(s => s.Show.Key)];

    /// <summary>May throw, on a disk that refuses.</summary>
    public void Save(IReadOnlyList<Subscription> subscriptions) => _file.Save(new SavedSubscriptions
    {
        Shows = [.. subscriptions.Select(s =>
        {
            var saved = ToSaved(s.Show);
            saved.SubscribedAt = s.SubscribedAt;
            saved.RefreshedAt = s.RefreshedAt;
            saved.ETag = s.ETag;
            saved.LastModified = s.LastModified;
            return saved;
        })],
    });

    private static SavedShow ToSaved(Podcast show) => new()
    {
        FeedUrl = show.FeedUrl,
        Key = show.Key,
        Title = show.Title,
        Author = show.Author,
        ArtworkUrl = show.ArtworkUrl,
        Homepage = show.Homepage,
        Description = show.Description,
    };

    /// <summary>In the feed's order; empty when they were never kept or can't be read.</summary>
    public IReadOnlyList<Episode> LoadEpisodes(string showKey) =>
        [.. (FileOf(showKey).Load()?.Episodes ?? []).Select(ToEpisode).OfType<Episode>()];

    /// <summary>The show these episodes were kept with, for one that isn't followed; null
    /// when they are none's or an older build's.</summary>
    public Podcast? LoadShow(string showKey) =>
        ToSubscription(FileOf(showKey).Load()?.Show)?.Show is { } show && show.Key == showKey ? show : null;

    public void SaveEpisodes(Podcast show, IReadOnlyList<Episode> episodes) => FileOf(show.Key).Save(new SavedEpisodes
    {
        Show = ToSaved(show),
        Episodes = [.. episodes.Select(e => new SavedEpisode
        {
            Key = e.Key,
            Title = e.Title,
            AudioUrl = e.AudioUrl,
            PublishedAt = e.PublishedAt,
            DurationMs = (long?)e.Duration?.TotalMilliseconds,
            Description = e.Description,
            ArtworkUrl = e.ArtworkUrl,
            ChaptersUrl = e.ChaptersUrl,
            Season = e.Season,
            Number = e.Number,
            SizeBytes = e.SizeBytes,
            MediaType = e.MediaType,
            Homepage = e.Homepage,
        })],
    });

    public void DeleteEpisodes(string showKey)
    {
        try
        {
            File.Delete(PathOf(showKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("podcasts", $"couldn't delete a left show's episodes: {ex.Message}");
        }
    }

    /// <summary>The shows with kept episodes, followed or not.</summary>
    public IReadOnlyList<string> KeptShowKeys()
    {
        try
        {
            return Directory.Exists(_feeds)
                ? [.. Directory.EnumerateFiles(_feeds, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!)
                    .Where(k => k.Length > 0 && k.All(char.IsAsciiHexDigitLower))]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The list of shows couldn't be read once and was set aside: what belongs
    /// to no show in it now may belong to one the user wants back.</summary>
    public bool WasSetAside => File.Exists(Path.Combine(dataDirectory, "podcasts.json.unreadable"));

    private VersionedFile<SavedEpisodes> FileOf(string showKey) => new(
        PathOf(showKey), SavedEpisodes.CurrentVersion, PodcastsJsonContext.Default.SavedEpisodes, "podcasts");

    /// <summary>A key is hex; anything else could name a path outside the folder.</summary>
    private string PathOf(string showKey) =>
        showKey.Length > 0 && showKey.All(char.IsAsciiHexDigitLower)
            ? Path.Combine(_feeds, showKey + ".json")
            : throw new ArgumentException("Not a show's key.", nameof(showKey));

    private static Subscription? ToSubscription(SavedShow? s) =>
        s is null || Web(s.FeedUrl) is not { } url || string.IsNullOrWhiteSpace(s.Title)
            ? null
            : new Subscription(
                // The saved key wins: a feed that moved keeps the key its episodes' places have.
                new Podcast(
                    s.Key is { Length: > 0 } key && key.All(char.IsAsciiHexDigitLower) ? key : PodcastKeys.ForFeed(new Uri(url)),
                    url, s.Title, s.Author, Web(s.ArtworkUrl), Web(s.Homepage), s.Description),
                s.SubscribedAt, s.RefreshedAt, s.ETag, s.LastModified);

    private static Episode? ToEpisode(SavedEpisode? e) =>
        e is null || string.IsNullOrEmpty(e.Key) || Web(e.AudioUrl) is not { } audio
            ? null
            : new Episode(
                e.Key, e.Title ?? "", audio, e.PublishedAt,
                e.DurationMs is > 0 and < 1L << 40 ? TimeSpan.FromMilliseconds(e.DurationMs.Value) : null,
                e.Description, Web(e.ArtworkUrl), Web(e.ChaptersUrl), e.Season, e.Number, e.SizeBytes, e.MediaType, Web(e.Homepage));

    private static string? Web(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? url
            : null;
}

internal sealed class SavedSubscriptions : IVersioned
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<SavedShow?>? Shows { get; set; }
}

internal sealed class SavedShow
{
    public string? Key { get; set; }
    public string? FeedUrl { get; set; }
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? ArtworkUrl { get; set; }
    public string? Homepage { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset SubscribedAt { get; set; }
    public DateTimeOffset? RefreshedAt { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
}

internal sealed class SavedEpisodes : IVersioned
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public SavedShow? Show { get; set; }
    public List<SavedEpisode?>? Episodes { get; set; }
}

internal sealed class SavedEpisode
{
    public string? Key { get; set; }
    public string? Title { get; set; }
    public string? AudioUrl { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public long? DurationMs { get; set; }
    public string? Description { get; set; }
    public string? ArtworkUrl { get; set; }
    public string? ChaptersUrl { get; set; }
    public int? Season { get; set; }
    public int? Number { get; set; }
    public long? SizeBytes { get; set; }
    public string? MediaType { get; set; }
    public string? Homepage { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SavedSubscriptions))]
[JsonSerializable(typeof(SavedEpisodes))]
internal sealed partial class PodcastsJsonContext : JsonSerializerContext;
