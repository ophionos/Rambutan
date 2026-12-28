namespace Rambutan.Core.Audiobooks;

/// <summary>What a user may type as their server's address.</summary>
public static class ServerAddress
{
    /// <summary>Where Audiobookshelf serves itself unless it is told otherwise.</summary>
    private const string DefaultPath = "audiobookshelf";

    /// <summary>How many paths of a pasted address are worth asking.</summary>
    private const int DeepestPath = 6;

    /// <summary>
    /// The addresses to try, in order: https before http when none is typed, and for
    /// each the path as typed, Audiobookshelf's own below it, then the paths above it up
    /// to the root, since the address of a page inside the server is often what gets pasted.
    /// Empty when the text is no address. Each without a trailing slash.
    /// </summary>
    public static IReadOnlyList<Uri> Candidates(string? typed)
    {
        var text = typed?.Trim() ?? "";
        if (text.Length == 0 || text.Any(char.IsWhiteSpace))
            return [];
        var schemes = text.Contains("://", StringComparison.Ordinal) ? [""] : (string[])["https://", "http://"];
        var found = new List<Uri>();
        foreach (var scheme in schemes)
        {
            if (!Uri.TryCreate(scheme + text, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                return [];
            }
            // Not GetLeftPart: a name and password in the address are never kept.
            var root = $"{uri.Scheme}://{uri.Authority}";
            var path = uri.AbsolutePath.Trim('/');
            var paths = new List<string>();
            for (var depth = 0; depth < DeepestPath; depth++)
            {
                paths.Add(path);
                if (path.Length == 0 || depth == 0)
                    paths.Add($"{path}/{DefaultPath}".TrimStart('/'));
                if (path.Length == 0)
                    break;
                path = path.LastIndexOf('/') is >= 0 and var slash ? path[..slash] : "";
            }
            found.AddRange(paths.Distinct().Select(p => new Uri(p.Length == 0 ? root : $"{root}/{p}")));
        }
        return found;
    }

    /// <summary>An address with something of the server's below it. The base is the
    /// user's, path and all, so nothing is ever resolved from the host's root.</summary>
    public static Uri Append(Uri address, string relative) =>
        new($"{address.AbsoluteUri.TrimEnd('/')}/{relative.TrimStart('/')}");
}
