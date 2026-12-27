using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rambutan.App.Services;

public sealed class AppSettings
{
    /// <summary>Version 2 split looking lyrics up online from showing them
    /// (<see cref="LookUpLyricsOnline"/>); version 3 turned the visualizer stage
    /// switch into <see cref="ShowArtwork"/>. See <see cref="AppSettingsStore.Migrate"/>.</summary>
    public const int CurrentVersion = 3;

    public int Version { get; set; } = CurrentVersion;
    public bool CrossfadeEnabled { get; set; }
    public double CrossfadeSeconds { get; set; } = 6;
    public bool CrossfadeOnSkip { get; set; } = true;
    public bool NormalizeVolume { get; set; } = true;
    public double Volume { get; set; } = 1.0;
    public bool CloseToTray { get; set; }

    /// <summary>Windows: the buttons under the taskbar preview and the track's
    /// progress on the taskbar button. Default on.</summary>
    public bool TaskbarControls { get; set; } = true;

    /// <summary>A system notification when the track changes while no app
    /// window has the focus. Off by default: the media overlay already shows
    /// the track, and a notification per song is a preference.</summary>
    public bool NotifyOnTrackChange { get; set; }

    /// <summary>With <see cref="NotifyOnTrackChange"/>, also one for a track
    /// that starts on its own while the app has the focus. Off by default.</summary>
    public bool NotifyOnItsOwnWhileFocused { get; set; }

    /// <summary>A queue that runs out continues with radio. Default on, as
    /// in YouTube Music; repeat overrides it.</summary>
    public bool Autoplay { get; set; } = true;

    /// <summary>Send plays to Last.fm while connected. Separate from the
    /// connection, which is what keeps the integration off by default: nothing
    /// is sent until the user connects an account.</summary>
    public bool LastFmScrobbling { get; set; } = true;

    /// <summary>Show the connected account's Last.fm mix and recommendations on
    /// Home. Off by default: it sends the account name to Last.fm, and
    /// each listed track to YouTube Music as a signed-out search.</summary>
    public bool LastFmStationsOnHome { get; set; }

    /// <summary>Send plays to ListenBrainz while connected. As with Last.fm, the
    /// connection keeps the integration off by default: nothing is sent until
    /// the user enters a token.</summary>
    public bool ListenBrainzScrobbling { get; set; } = true;

    /// <summary>Show the playlists ListenBrainz made for the stations' account
    /// (Daily Jams, Weekly Jams, Weekly Exploration) on Home. Off by default: it
    /// sends the user name to ListenBrainz, and each track to YouTube Music as
    /// a signed-out search.</summary>
    public bool ListenBrainzCreatedForOnHome { get; set; }

    /// <summary>Match local files to YouTube Music songs, on demand. Off by
    /// default: each search sends a file's artist and title tags to YouTube
    /// Music, signed out.</summary>
    public bool MatchLocalOnYouTubeMusic { get; set; }

    /// <summary>Tint the shell with the now-playing artwork. Default on.</summary>
    public bool AmbientBackground { get; set; } = true;

    /// <summary>Show the meter over the player bar's artwork. Default on.</summary>
    public bool ArtworkMeter { get; set; } = true;

    /// <summary>The most redraws a second for the meter and the Now Playing
    /// visualizer: 30, 60, or 0 for the display rate. Default 30.</summary>
    public int VisualizerFrameRate { get; set; } = AppearanceSettings.DefaultFrameRate;

    /// <summary>The Now Playing visualizer's style: "bars", "mirrored", "led",
    /// "line", "area", "radial", "oscilloscope" or "vectorscope", or one of the
    /// animated presets "feedback", "plasma", "tunnel" or "kaleidoscope". An
    /// unknown value reads as "bars".</summary>
    public string VisualizerStyle { get; set; } = "bars";

    /// <summary>Offer the animated presets, which use more CPU and graphics
    /// card. Default off.</summary>
    public bool VisualizerAdvanced { get; set; }

    /// <summary>Whether the visualizer changes style on its own: "off",
    /// "random" (every 30 seconds while it plays) or "track" (on each new
    /// track). An unknown value reads as "off".</summary>
    public string VisualizerCycle { get; set; } = "off";

    /// <summary>The visualizer's colour: "accent", "artwork" (picked from the
    /// cover) or "custom". An unknown value reads as "accent".</summary>
    public string VisualizerColor { get; set; } = "accent";

    /// <summary>The colour "custom" uses, as #RRGGBB.</summary>
    public string VisualizerCustomColor { get; set; } = AppearanceSettings.DefaultCustomColor;

    /// <summary>The app's accent: "default" (Rambutan's red), "artwork" (picked
    /// from the playing track's cover) or "custom". An unknown value reads as
    /// "default".</summary>
    public string AccentColor { get; set; } = "default";

    /// <summary>The accent for "custom", as #RRGGBB.</summary>
    public string AccentCustomColor { get; set; } = AppearanceSettings.DefaultAccentColor;

    /// <summary>"system" (follow the OS's reduce-motion setting), "reduced" or
    /// "full". A string rather than an enum number so the file
    /// stays readable and an unknown value degrades to "system".</summary>
    public string Motion { get; set; } = "system";

    /// <summary>Stream quality preference: "high" or "data-saver". A string,
    /// like <see cref="Motion"/>; an unknown value reads as "high".</summary>
    public string AudioQuality { get; set; } = "high";

    /// <summary>Audio disk cache cap. Zero disables and clears the cache.</summary>
    public int AudioCacheSizeMb { get; set; } = 512;

    /// <summary>The output device's name as the OS shows it, used while that
    /// device is present; null follows the system default.</summary>
    public string? OutputDevice { get; set; }

    /// <summary>The equalizer. Off by default.</summary>
    public bool EqualizerEnabled { get; set; }

    /// <summary>The equalizer's gains, each band with its frequency so a later
    /// change of layout can't misread them; null (or anything that doesn't name
    /// the current bands) is flat.</summary>
    public List<EqualizerBandSetting>? EqualizerBands { get; set; }

    /// <summary>Where new downloads go; null is the default folder under the
    /// cache directory. Changing it leaves existing downloads where they are.</summary>
    public string? DownloadsFolder { get; set; }

    /// <summary>The folders whose music files the local library reads. Replaced as
    /// a whole when it changes, never changed in place: scans read it from their
    /// own thread.</summary>
    public List<string>? WatchedFolders { get; set; }

    /// <summary>Export of downloads as ordinary files: off by default.
    /// The format is "original" (remux) or "mp3"; the folder is the last one
    /// exported to, null until the first export.</summary>
    public bool ExportEnabled { get; set; }
    public string? ExportFormat { get; set; }
    public string? ExportFolder { get; set; }

    /// <summary>Velopack feed (URL, local path or GitHub repository); null means
    /// this repository's GitHub releases.</summary>
    public string? UpdateFeedUrl { get; set; }

    /// <summary>Discord Rich Presence. Off by default like every
    /// integration that sends data off the machine; the per-element toggles
    /// default on, so turning it on shows the usual presence.</summary>
    public bool DiscordEnabled { get; set; }
    public bool DiscordShowTrack { get; set; } = true;
    public bool DiscordShowArtwork { get; set; } = true;
    public bool DiscordShowElapsed { get; set; } = true;

    /// <summary>The phone remote: the app listens on the local network
    /// while this is on. Off by default.</summary>
    public bool RemoteEnabled { get; set; }

    /// <summary>The OBS overlay: the app serves the overlay page to this
    /// computer only while this is on. Off by default.</summary>
    public bool OverlayEnabled { get; set; }

    // Sidebar / queue panel collapse state. A fresh install collapses the
    // sidebar to its icons, which the maintainer judged clear enough on their
    // own, and closes the queue: an empty queue panel only says "Nothing up
    // next". Saved files carry their own value, so this changes new installs
    // only.
    public bool SidebarCollapsed { get; set; } = true;
    public bool QueueCollapsed { get; set; } = true;

    /// <summary>Now Playing shows the lyrics overlay.
    /// Default off. Showing lyrics sends nothing by itself: the pane shows the
    /// user's own lyrics and any already cached.</summary>
    public bool ShowLyrics { get; set; }

    /// <summary>Now Playing shows the artwork and title over the visualizer,
    /// which fills the pane either way. Default on.</summary>
    public bool ShowArtwork { get; set; } = true;

    /// <summary>Version 2's switch that gave the pane to the visualizer, hiding
    /// the artwork. Read only to migrate it into <see cref="ShowArtwork"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowVisualizerStage { get; set; }

    /// <summary>The lyrics pane may look tracks up online, which sends each
    /// track's details off the machine (<see cref="LyricsSource"/> says to
    /// which source). Default off, like every outbound integration.</summary>
    public bool LookUpLyricsOnline { get; set; }

    /// <summary>The online source the lyrics pane asks, chosen in the pane:
    /// a provider name of the lyrics library ("lrclib", "youtubeMusic"). Only
    /// that source is asked; a name this build doesn't know asks LRCLIB.</summary>
    public string LyricsSource { get; set; } = Rambutan.Lyrics.Providers.LrcLibProvider.SourceName;

    /// <summary>Keep the play log (<c>plays.jsonl</c>) that Library's stats read.
    /// On by default, the maintainer's decision: it never leaves the machine.</summary>
    public bool RecordPlays { get; set; } = true;

    /// <summary>Add the songs played in Rambutan to the account's YouTube Music
    /// history (yt-dlp's <c>--mark-watched</c>, with the account's cookies).
    /// Default off, like every outbound integration.</summary>
    public bool AddPlaysToYouTubeHistory { get; set; }

    /// <summary>Podcasts: their page and sidebar entry. Off by default; while off,
    /// no feed is asked for and the page isn't built.</summary>
    public bool PodcastsEnabled { get; set; }

    /// <summary>Audiobooks from the user's own Audiobookshelf or BookOrbit server:
    /// their page and sidebar entry. Off by default; while off, no server is
    /// contacted, and the connections are kept.</summary>
    public bool AudiobooksEnabled { get; set; }

    /// <summary>How fast podcasts and audiobooks play, 0.5 to 3, the pitch kept.</summary>
    public double SpokenSpeed { get; set; } = 1.0;

    /// <summary>Display language: a string-table code ("en", "de"), or
    /// null to follow the OS. <c>RAMBUTAN_LOCALE</c> overrides it for a session.</summary>
    public string? Language { get; set; }

    // Last window bounds (null until the first run ends); see WindowStatePersistence.
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>The window is the mini player: the player bar only. The bounds
    /// above stay the full window's; the mini player keeps its own below.</summary>
    public bool MiniPlayer { get; set; }

    /// <summary>The mini player stays on top of other windows. Has no effect on
    /// native Wayland, which has no way to ask for it.</summary>
    public bool MiniPlayerPinned { get; set; }

    // The mini player's own bounds; its height follows its content.
    public double? MiniWindowWidth { get; set; }
    public int? MiniWindowX { get; set; }
    public int? MiniWindowY { get; set; }
}

/// <summary>One equalizer band as stored: its centre and its gain in dB.</summary>
public sealed class EqualizerBandSetting
{
    public int Hz { get; set; }
    public double Db { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>JSON-file settings persistence with atomic writes.</summary>
public sealed class AppSettingsStore(string dataDirectory)
{
    private readonly string _path = Path.Combine(dataDirectory, "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize(
                    File.ReadAllText(_path), SettingsJsonContext.Default.AppSettings);
                if (loaded is not null)
                    return Migrate(loaded);
            }
        }
        catch
        {
            // Corrupt settings fall back to defaults; the next Save rewrites them.
        }

        return new AppSettings();
    }

    /// <summary>
    /// Brings an older file up to <see cref="AppSettings.CurrentVersion"/>.
    /// Version 1 had one lyrics switch that both showed lyrics and looked them up
    /// on LRCLIB; whoever had it on agreed to the lookups, so they keep them.
    /// Version 2 had a switch that filled the pane with the visualizer in place
    /// of the artwork; the visualizer now always fills it, so whoever had it on
    /// chose to hide the artwork.
    /// </summary>
    internal static AppSettings Migrate(AppSettings settings)
    {
        if (settings.Version < 2)
        {
            settings.LookUpLyricsOnline = settings.ShowLyrics;
            settings.Version = 2;
        }

        if (settings.Version < 3)
        {
            settings.ShowArtwork = !settings.ShowVisualizerStage;
            settings.ShowVisualizerStage = false;
            settings.Version = 3;
        }

        return settings;
    }

    public void Save(AppSettings settings) =>
        AtomicFile.WriteJson(_path, settings, SettingsJsonContext.Default.AppSettings);
}
