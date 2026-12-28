using System.Net;
using System.Net.Sockets;

namespace Rambutan.Core.Podcasts;

/// <summary>The addresses taken from feeds, directories and files: http and https
/// only, so none can name a file or start another program.</summary>
public static class WebAddress
{
    private const int MaxLength = 4096;

    /// <param name="relativeTo">The document it is from, which a relative address is relative
    /// to; without it only an absolute one counts. One from the internet may not name
    /// something in the user's own network.</param>
    public static string? Clean(string? address, Uri? relativeTo = null)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > MaxLength)
            return null;
        address = address.Trim();
        if (address.StartsWith("//", StringComparison.Ordinal))
            address = (relativeTo?.Scheme ?? Uri.UriSchemeHttps) + ":" + address;
        // On Linux "/audio.mp3" is an absolute file address, so the absolute form is
        // taken only when it names a web scheme.
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && IsWeb(uri))
            return relativeTo is null || MayLeadTo(relativeTo, uri) ? uri.AbsoluteUri : null;
        return relativeTo is not null && !HasScheme(address) && Uri.TryCreate(relativeTo, address, out var resolved) && IsWeb(resolved)
            ? resolved.AbsoluteUri
            : null;
    }

    public static bool IsWeb(Uri uri) =>
        uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && HasHost(uri);

    // Uri takes a name with characters no host name may have, and throws only when it is asked for.
    private static bool HasHost(Uri uri)
    {
        try
        {
            return uri.IdnHost.Length > 0;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }

    /// <summary>Whether something at <paramref name="from"/> may send the app to
    /// <paramref name="to"/>: only a server in the user's own network may name another there.</summary>
    public static bool MayLeadTo(Uri from, Uri to) => !IsLocal(to) || IsLocal(from);

    /// <summary>Whether it is this computer or one in its network, as far as the address
    /// itself tells; a name that is looked up as a private address isn't seen.</summary>
    public static bool IsLocal(Uri uri)
    {
        var host = uri.IdnHost.TrimEnd('.');
        if (IPAddress.TryParse(host, out var ip))
            return IsLocal(ip);
        return !host.Contains('.') ||
            ((string[])[".localhost", ".local", ".lan", ".internal", ".intranet", ".home", ".home.arpa"])
                .Any(end => host.EndsWith(end, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsLocal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast ||
                IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Any);
        }
        var b = ip.GetAddressBytes();
        return b[0] is 0 or 10 or 127 or >= 224 || (b[0], b[1]) is (169, 254) or (192, 168) or (172, >= 16 and <= 31) or (100, >= 64 and <= 127);
    }

    private static bool HasScheme(string address)
    {
        var colon = address.IndexOf(':');
        return colon > 0 && address.AsSpan(0, colon).IndexOfAny('/', '?', '#') < 0;
    }
}

/// <summary>What was typed or pasted into the podcasts' field.</summary>
public abstract record PodcastQuery
{
    /// <summary>Words for the directory.</summary>
    public sealed record Search(string Term) : PodcastQuery;

    public sealed record Feed(string Url) : PodcastQuery;

    /// <summary>A show's page on Apple Podcasts; the directory knows its feed.</summary>
    public sealed record AppleShow(string Id) : PodcastQuery;

    /// <summary>Null when nothing was typed.</summary>
    public static PodcastQuery? Parse(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Any(char.IsWhiteSpace))
            return new Search(text);

        // What podcast apps' own links start with; some hold a whole address after it.
        foreach (var scheme in (string[])["feed:", "itpc:", "pcast:", "podcast:"])
        {
            if (!text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
                continue;
            var rest = text[scheme.Length..];
            text = rest.StartsWith("//", StringComparison.Ordinal) ? "https:" + rest : rest;
            break;
        }
        // "example.com/feed.xml", as an address bar shows it.
        if (!text.Contains("://", StringComparison.Ordinal) && text.IndexOf('/') is > 3 and var slash &&
            text.AsSpan(0, slash).Contains('.'))
        {
            text = "https://" + text;
        }
        if (WebAddress.Clean(text) is not { } url)
            return new Search(text);

        var uri = new Uri(url);
        if (uri.Host is "podcasts.apple.com" or "itunes.apple.com" &&
            uri.Segments.LastOrDefault(s => s.StartsWith("id", StringComparison.Ordinal))?.TrimEnd('/')[2..] is { Length: > 0 and < 20 } id &&
            id.All(char.IsAsciiDigit))
        {
            return new AppleShow(id);
        }
        return new Feed(url);
    }
}
