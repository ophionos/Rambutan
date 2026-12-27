using System.Security.Cryptography;
using System.Text;

namespace Rambutan.Spoken.Audiobooks;

public enum AudiobookServerKind
{
    Audiobookshelf,
    BookOrbit,
}

/// <summary>
/// A server the user connected and what signs them in there: an API key, or the tokens
/// a password was exchanged for. The password is never kept. The address is part of it,
/// so a credential only ever goes to the server it was given for.
/// </summary>
/// <param name="Address">With the path it is served under, without a trailing slash.</param>
public sealed record AudiobookServer(AudiobookServerKind Kind, Uri Address, string Username)
{
    public string? ApiKey { get; init; }
    public string? AccessToken { get; init; }

    /// <summary>Changes with every use on some servers: the new one is saved before it is used.</summary>
    public string? RefreshToken { get; init; }

    /// <summary>In its books' ids, so how it is made never changes. The username is part
    /// of it: two accounts on one server are at different places in a book.</summary>
    public string Key => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{Kind}|{Address.AbsoluteUri.TrimEnd('/')}|{Username}")).AsSpan(0, 8));

    /// <summary>Without the credentials: records print their members.</summary>
    public override string ToString() => $"{Kind} {Key}";
}

/// <summary>Where the servers are kept. Its calls block on the keyring: not for the UI thread.</summary>
public interface IAudiobookServerStore
{
    /// <summary>Empty when there are none or they can't be read.</summary>
    IReadOnlyList<AudiobookServer> Load();

    /// <summary>False when it couldn't be saved: the next start asks to sign in again.</summary>
    bool Save(IReadOnlyList<AudiobookServer> servers);
}
