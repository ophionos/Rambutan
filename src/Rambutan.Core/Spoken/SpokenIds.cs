namespace Rambutan.Core.Spoken;

/// <summary>
/// The ids of podcast episodes and audiobooks in the queue. Neither has the form of a
/// YouTube id, so <see cref="Models.YouTubeIds"/> keeps both from ever being sent there.
/// </summary>
/// <remarks>The queue's file holds them, so their form never changes.</remarks>
public static class SpokenIds
{
    private const string PodcastPrefix = "podcast:";
    private const string AudiobookPrefix = "audiobook:";

    public static bool IsPodcast(string? id) => id?.StartsWith(PodcastPrefix, StringComparison.Ordinal) == true;

    public static bool IsAudiobook(string? id) => id?.StartsWith(AudiobookPrefix, StringComparison.Ordinal) == true;

    /// <summary>Speech rather than music: it keeps its place, has a speed of its own,
    /// and stays out of what is counted or matched as music.</summary>
    public static bool IsSpoken(string? id) => IsPodcast(id) || IsAudiobook(id);

    /// <param name="feedKey">The subscription's key.</param>
    /// <param name="episodeKey">The episode's key within it.</param>
    public static string Podcast(string feedKey, string episodeKey) => $"{PodcastPrefix}{feedKey}:{episodeKey}";

    /// <param name="serverKey">The connected server's key.</param>
    /// <param name="itemId">The book's id on it, which may hold any character.</param>
    public static string Audiobook(string serverKey, string itemId) => $"{AudiobookPrefix}{serverKey}:{itemId}";

    /// <summary>An id's two parts, or null when it isn't a spoken id.</summary>
    public static (string Source, string Item)? Parts(string? id)
    {
        if (!IsSpoken(id))
            return null;
        var from = id!.IndexOf(':') + 1;
        var split = id.IndexOf(':', from);
        return split <= from || split == id.Length - 1 ? null : (id[from..split], id[(split + 1)..]);
    }
}
