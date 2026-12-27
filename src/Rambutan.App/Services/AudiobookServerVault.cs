using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rambutan.App.Localization;
using Rambutan.Core.Diagnostics;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.Services;

/// <summary>Stored shape of the audiobook servers, in the keyring item or the protected file.</summary>
public sealed class SavedAudiobookServers
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<SavedAudiobookServer?>? Servers { get; set; }
}

public sealed class SavedAudiobookServer
{
    /// <summary><c>audiobookshelf</c> or <c>bookorbit</c>.</summary>
    public string? Kind { get; set; }
    public string? Address { get; set; }
    public string? Username { get; set; }
    public string? ApiKey { get; set; }
    public string? AccessToken { get; set; }
    public string? RefreshToken { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SavedAudiobookServers))]
internal sealed partial class AudiobookServersJsonContext : JsonSerializerContext;

/// <summary>
/// The audiobook servers and their sign-ins, kept as the Last.fm session is
/// (<see cref="StoredCredential"/>): DPAPI on Windows, the system keyring on Linux, an
/// owner-only file on Linux without one. All in one item, so a server's address never
/// parts from its token.
/// </summary>
public sealed class AudiobookServerVault(string dataDirectory, SystemKeyring? keyring = null) : IAudiobookServerStore
{
    private readonly StoredCredential _credential = new(
        dataDirectory, "audiobook-servers.bin", "audiobook-servers",
        static () => Strings.Get("keyring.label.audiobookServers"), keyring ?? SystemKeyring.None);

    /// <summary>Set by a load that found servers this build can't read or reach, so a
    /// save doesn't replace them.</summary>
    private bool _keep;

    public IReadOnlyList<AudiobookServer> Load()
    {
        var (text, problem) = _credential.Read();
        _keep = problem is not CredentialProblem.None;
        if (_keep)
            AppLog.Write("audiobooks", $"The saved servers couldn't be read ({problem}); restart with the keyring available, or connect again.");
        if (text is null)
            return [];
        try
        {
            var saved = JsonSerializer.Deserialize(text, AudiobookServersJsonContext.Default.SavedAudiobookServers);
            if (saved is { Version: SavedAudiobookServers.CurrentVersion })
                return [.. (saved.Servers ?? []).Select(ToServer).OfType<AudiobookServer>().DistinctBy(s => s.Key)];
            AppLog.Write("audiobooks", $"Ignoring saved servers this build can't read (version {saved?.Version}).");
            _keep = saved is { Version: > SavedAudiobookServers.CurrentVersion };
        }
        catch (JsonException)
        {
            AppLog.Write("audiobooks", "The saved servers are unreadable; connect them again.");
        }
        return [];
    }

    public bool Save(IReadOnlyList<AudiobookServer> servers)
    {
        // Connecting a server is asking for it to be kept; with nothing to keep, what
        // couldn't be read stays.
        if (servers.Count == 0)
            return _keep || _credential.Delete();
        var problem = _credential.Write(JsonSerializer.Serialize(
            new SavedAudiobookServers
            {
                Servers = [.. servers.Select(s => new SavedAudiobookServer
                {
                    Kind = s.Kind is AudiobookServerKind.BookOrbit ? "bookorbit" : "audiobookshelf",
                    Address = s.Address.AbsoluteUri,
                    Username = s.Username,
                    ApiKey = s.ApiKey,
                    AccessToken = s.AccessToken,
                    RefreshToken = s.RefreshToken,
                })],
            },
            AudiobookServersJsonContext.Default.SavedAudiobookServers));
        if (problem is not CredentialProblem.None)
            AppLog.Write("audiobooks", $"The servers weren't saved ({problem}); the next start will ask to connect again.");
        return problem is CredentialProblem.None;
    }

    private static AudiobookServer? ToServer(SavedAudiobookServer? s) =>
        s?.Username is { Length: > 0 } name &&
        Uri.TryCreate(s.Address, UriKind.Absolute, out var address) &&
        (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp) &&
        (s.Kind switch
        {
            "audiobookshelf" => AudiobookServerKind.Audiobookshelf,
            "bookorbit" => AudiobookServerKind.BookOrbit,
            _ => (AudiobookServerKind?)null,
        }) is { } kind
            ? new AudiobookServer(kind, address, name)
            {
                ApiKey = s.ApiKey,
                AccessToken = s.AccessToken,
                RefreshToken = s.RefreshToken,
            }
            : null;
}
