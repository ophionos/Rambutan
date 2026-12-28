using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Rambutan.App.Localization;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;
using Rambutan.Integrations;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.Services;

/// <summary>
/// The audiobooks as the app composes them: the connected servers, their covers, the
/// source that plays their books and what keeps their places up to date. While the
/// setting is off it reads no credential and sends nothing.
/// </summary>
/// <param name="playback">Asked for late: the coordinator is made from the source this holds.</param>
public sealed class AudiobookFeature : IPlaybackListener
{
    /// <summary>How long turning off, disconnecting and quitting wait for the last place.</summary>
    private static readonly TimeSpan LastPlaceLimit = TimeSpan.FromSeconds(2);

    private readonly AppSettings _settings;
    private readonly Func<PlaybackCoordinator> _playback;
    private readonly SystemKeyring _keyring;
    private volatile bool _isOn;
    private int _switches;

    public AudiobookFeature(
        AppSettings settings, IAudiobookServerStore store, AudiobookHttp http, SpokenPlaces places,
        Func<PlaybackCoordinator> playback, string dataDirectory, SystemKeyring? keyring = null, TimeProvider? clock = null)
    {
        _settings = settings;
        _playback = playback;
        _keyring = keyring ?? SystemKeyring.None;
        _isOn = settings.AudiobooksEnabled;
        Places = places;
        Servers = new AudiobookServers(store, http, places, Path.Combine(dataDirectory, "audiobooks"), () => _isOn, clock)
        {
            UntitledChapter = number => Strings.Format("audiobooks.untitledChapter", ("number", number)),
        };
        Covers = new AudiobookCovers(Servers, () => _isOn);
        Source = new AudiobookSource(Servers, places, () => _isOn, AudiobookText.Describe);
        Sync = new AudiobookSync(Servers, places, () => _isOn, GoOnFromAsync, clock);
        Servers.Changed += () => ServersChanged?.Invoke();
        Covers.Changed += id => BookChanged?.Invoke(id);
        places.Changed += id =>
        {
            if (SpokenIds.IsAudiobook(id))
                BookChanged?.Invoke(id);
        };
    }

    public SpokenPlaces Places { get; }
    public AudiobookServers Servers { get; }
    public AudiobookCovers Covers { get; }
    public AudiobookSource Source { get; }
    public AudiobookSync Sync { get; }

    /// <summary>What the setting says. Turned off, the last place still goes out.</summary>
    public bool IsEnabled => _settings.AudiobooksEnabled;

    /// <summary>The setting changed. On the thread that changed it.</summary>
    public event Action? EnabledChanged;

    /// <summary>A server came, went or signed in again. On any thread.</summary>
    public event Action? ServersChanged;

    /// <summary>A book's place or cover changed: about once a second for one that plays. On any thread.</summary>
    public event Action<string>? BookChanged;

    /// <summary>Where the sign-ins are kept; may take a while on Linux.</summary>
    public Task<CredentialStorage> StorageAsync() => _keyring.GetStorageAsync();

    /// <summary>At the app's start: the kept covers, and, while on, the servers and the
    /// places that couldn't be sent in the last run.</summary>
    public async Task StartAsync()
    {
        await Task.Run(Covers.Load).ConfigureAwait(false);
        foreach (var track in _playback().Queue.Items)
        {
            if (SpokenIds.IsAudiobook(track.VideoId))
                Covers.Announce(track.VideoId);
        }
        await ResumeAsync().ConfigureAwait(false);
    }

    /// <summary>The network is back.</summary>
    public Task ResumeAsync() => _isOn ? SendWaitingAsync() : Task.CompletedTask;

    private async Task SendWaitingAsync()
    {
        await Servers.LoadAsync().ConfigureAwait(false);
        await Sync.SendWaitingAsync().ConfigureAwait(false);
    }

    /// <summary>Turns the audiobooks on or off at once. A book that plays then stops,
    /// after its place was sent.</summary>
    public async Task SetEnabledAsync(bool enabled)
    {
        if (_settings.AudiobooksEnabled == enabled)
            return;
        _settings.AudiobooksEnabled = enabled;
        var turn = Interlocked.Increment(ref _switches);
        EnabledChanged?.Invoke();
        if (enabled)
        {
            _isOn = true;
            await ResumeAsync().ConfigureAwait(false);
            return;
        }
        if (IsPlaying(_ => true))
        {
            await Sync.FinishAsync(LastPlaceLimit).ConfigureAwait(false);
            if (turn != Volatile.Read(ref _switches))
                return;
            _playback().Stop();
        }
        _isOn = false;
    }

    /// <summary>Disconnects a server: a book of its that plays stops first, its list and
    /// covers go, and the server is told, when it answers.</summary>
    public async Task DisconnectAsync(ConnectedServer server)
    {
        if (IsPlaying(id => SpokenIds.Parts(id)?.Source == server.Key))
        {
            await Sync.FinishAsync(LastPlaceLimit).ConfigureAwait(false);
            _playback().Stop();
        }
        await Servers.DisconnectAsync(server).ConfigureAwait(false);
        await Task.Run(() => Covers.Forget(server.Key)).ConfigureAwait(false);
    }

    public Task FinishAsync() => _isOn ? Sync.FinishAsync(LastPlaceLimit) : Task.CompletedTask;

    private bool IsPlaying(Func<string, bool> isIt) =>
        _playback().NowPlaying is { } track && SpokenIds.IsAudiobook(track.VideoId) && isIt(track.VideoId);

    private async Task GoOnFromAsync(string id, TimeSpan position)
    {
        var playback = _playback();
        if (playback.NowPlaying?.VideoId != id)
            return;
        AppLog.Write("audiobooks", "heard further on another device; going on from there");
        await playback.SeekAsync(position).ConfigureAwait(false);
    }

    public void OnNowPlayingChanged(TrackInfo? track)
    {
        Sync.OnTrack(track?.VideoId);
        if (track is not null)
            Covers.Request(track.VideoId);
    }

    public void OnStateChanged(PlaybackState state) => Sync.OnPlaying(state is PlaybackState.Playing);

    public void OnProgress(TimeSpan position, TimeSpan? duration) => Sync.OnProgress();
}

/// <summary>What the servers' problems are called.</summary>
public static class AudiobookText
{
    public static string KindName(AudiobookServerKind kind) =>
        // Names, not words: the same in every language.
        kind is AudiobookServerKind.Audiobookshelf ? "Audiobookshelf" : "BookOrbit";

    public static string Describe(AudiobookException error, ConnectedServer? server) =>
        Describe(error, server?.Name, server?.Kind);

    /// <param name="name">What to call the server; null while it is being connected.</param>
    public static string Describe(AudiobookException error, string? name, AudiobookServerKind? kind = null)
    {
        var server = name ?? Strings.Get("audiobooks.error.theServer");
        return error.Problem switch
        {
            AudiobookProblem.NotAnAddress => Strings.Get("audiobooks.error.notAnAddress"),
            AudiobookProblem.Unreachable => Strings.Format("audiobooks.error.unreachable", ("server", server)),
            AudiobookProblem.Certificate => Strings.Format("audiobooks.error.certificate", ("server", server)),
            AudiobookProblem.NotAServer => Strings.Get("audiobooks.error.notAServer"),
            AudiobookProblem.Redirected => Strings.Format("audiobooks.error.redirected", ("server", server), ("address", error.Detail ?? "?")),
            AudiobookProblem.TooOld => Strings.Format("audiobooks.error.tooOld", ("version", error.Detail ?? "?")),
            AudiobookProblem.WrongPassword => Strings.Get("audiobooks.error.wrongPassword"),
            AudiobookProblem.KeyRefused => Strings.Get("audiobooks.error.keyRefused"),
            AudiobookProblem.AccountLocked => Strings.Get("audiobooks.error.accountLocked"),
            AudiobookProblem.PasswordSignInOff => Strings.Get("audiobooks.error.passwordSignInOff"),
            AudiobookProblem.DefaultPassword => Strings.Get("audiobooks.error.defaultPassword"),
            AudiobookProblem.TooManyAttempts => Strings.Get("audiobooks.error.tooManyAttempts"),
            AudiobookProblem.SignInAgain => Strings.Format("audiobooks.error.signInAgain", ("server", server)),
            AudiobookProblem.Refused or AudiobookProblem.ReadOnlyKey => Strings.Format("audiobooks.error.refused", ("server", server)),
            AudiobookProblem.NotFound => Strings.Format("audiobooks.error.notFound", ("server", server)),
            AudiobookProblem.NoAudio => Strings.Get("audiobooks.error.noAudio"),
            AudiobookProblem.UnknownLengths => Strings.Get("audiobooks.error.unknownLengths"),
            AudiobookProblem.BadAnswer => Strings.Format("audiobooks.error.badAnswer", ("server", server)),
            AudiobookProblem.ServerError => Strings.Format("audiobooks.error.serverError", ("server", server)),
            AudiobookProblem.Off => Strings.Get("audiobooks.error.off"),
            _ => Strings.Get("audiobooks.error.notConnected"),
        };
    }
}
