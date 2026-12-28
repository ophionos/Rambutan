using System.Security.Cryptography;
using System.Text;

namespace Rambutan.Spoken.Podcasts;

/// <summary>The keys in episode ids and file names. Places, the queue and the feeds'
/// files hold them, so how they are made never changes.</summary>
public static class PodcastKeys
{
    /// <summary>The scheme and a trailing slash don't tell two feeds apart: shows
    /// moved to https keep their key.</summary>
    public static string ForFeed(Uri feed)
    {
        var url = feed.GetComponents(UriComponents.Host | UriComponents.PathAndQuery, UriFormat.UriEscaped);
        var port = feed.IsDefaultPort ? "" : $":{feed.Port}";
        return Key(port + url.TrimEnd('/'));
    }

    /// <param name="guid">The feed's guid for the episode, when it has one.</param>
    public static string ForEpisode(string? guid, string audioUrl) =>
        Key(string.IsNullOrWhiteSpace(guid) ? audioUrl : guid.Trim());

    private static string Key(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 8));
}
