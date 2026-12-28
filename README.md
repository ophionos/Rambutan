<p align="center">
  <img src="tools/logo/tile.svg" alt="" width="112" height="112">
</p>

<h1 align="center">Rambutan Music Player</h1>

<p align="center">
  <b>YouTube Music, as a real desktop app.</b><br>
  Native, fast and private by default, for Windows and Linux.
</p>

<p align="center">
  <a href="https://github.com/ophionos/Rambutan/releases"><b>Download</b></a> ·
  <a href="#highlights">Highlights</a> ·
  <a href="#everything-it-does">Features</a> ·
  <a href="#install">Install</a> ·
  <a href="CONTRIBUTING.md">Contribute</a>
</p>

<p align="center">
  <img src="docs/screenshots/now-playing.png" alt="Now Playing: the album artwork of Glass Animals' Dreamland beside its lyrics, the current line lit word by word, over a visualizer, with the window tinted by the cover" width="900">
</p>

Rambutan plays your YouTube Music library, playlists and recommendations in a
native app, not a website in a window. It opens in under half a second, stays
light while it plays, and takes the colour of whatever is playing.

Around the music it brings what a desktop player should have: lyrics that
follow the song word by word, a visualizer, an equalizer, gapless playback and
crossfade, downloads that play offline, your own music files beside your
library, listening stats, a remote on your phone and an overlay for your
stream.

## Highlights

### Lyrics that sing along

Synced lyrics light up word by word where word timing exists, and line by line
everywhere else. They come from LRCLIB or YouTube Music's own lyrics, from an
`.lrc` file beside your music, or from lyrics you import and time yourself. A
visualizer fills the pane behind them, in your accent colour or the cover's.

<p align="center">
  <img src="docs/screenshots/fullscreen.png" alt="Now Playing in fullscreen across an ultrawide screen: the artwork on the left, lyrics on the right, visualizer bars behind both" width="900"><br>
  <sub>Fullscreen, for a second screen or a party. Here on a 3440 × 1440 ultrawide.</sub>
</p>

### Made for browsing

Home, albums, artists, playlists, radio and search, with real artwork
everywhere, and the window tinted by the cover that is playing. Wide windows
get more: an album page shows more by its artist beside the tracks, and search
puts albums, playlists and artists in a column of their own.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/home.png" alt="Home: shelves of playlists with their covers, and mood chips above them"></td>
    <td width="50%"><img src="docs/screenshots/album.png" alt="An album page: the track list on the left, the artist's top songs, albums and singles on the right"></td>
  </tr>
  <tr>
    <td align="center">Home</td>
    <td align="center">An album, with more by the artist beside it</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/screenshots/artist.png" alt="An artist page: a round portrait, top songs with their play counts, and the albums"></td>
    <td width="50%"><img src="docs/screenshots/search.png" alt="Search results: the top result, videos and songs on the left; albums, playlists and artists as cards on the right"></td>
  </tr>
  <tr>
    <td align="center">An artist</td>
    <td align="center">Search</td>
  </tr>
</table>

### Your listening, on your computer

A Stats page shows the time you listened in the last week, month or year
against the period before, the hours you listen, your streaks, and your top
songs, artists and albums. It comes from a play log that never leaves your
computer, and Settings turns it off or clears it.

<p align="center">
  <img src="docs/screenshots/stats.png" alt="The Stats page for a month: time listened, plays and streaks, a bar per day, a heatmap of the hours, and the top songs, artists and albums" width="900">
</p>

### Small when you want it

The mini player shrinks the window to one strip that can stay on top of your
other windows. Media keys, the system's media controls, a tray icon and (on
Windows) buttons under the taskbar preview work as you expect.

<p align="center">
  <img src="docs/screenshots/mini-player.png" alt="The mini player: artwork, title, artist, playback controls and a progress bar in one small strip" width="560">
</p>

### Private by default

Everything that sends data off your computer is off until you turn it on:
Last.fm, ListenBrainz, Discord, online lyrics lookups, finding your music files
on YouTube Music and the phone remote. Each setting says exactly what it
sends. There is no telemetry, and a crash report leaves your computer only if
you submit it yourself.

<p align="center">
  <img src="docs/screenshots/settings.png" alt="Settings in two columns: Appearance, Language and Behavior on the left; ListenBrainz, the phone remote and the OBS overlay on the right, each with a description of what it does and sends" width="900">
</p>

<sub>Screenshots show live YouTube Music data in a signed-out session. The
Stats page shows a sample play log.</sub>

## Everything it does

**Listen**
- Search, Home, Moods & genres, albums, artists, playlists, radio and your
  library, with likes, saves and playlist editing.
- Find a song in a long playlist or in your library as you type (Ctrl+F), and
  sort the list. What plays is what you see, in that order.
- Your YouTube Music history, under Library, grouped as YouTube Music groups
  it. You can remove a song from it.
- Gapless playback, crossfade, volume normalization and a 10-band equalizer.
- A queue you can reorder and clear, with undo, restored when you start the app
  again.
- A choice of output device.
- Pin albums and playlists to the sidebar.
- **Podcasts**, if you turn them on: follow shows by search, feed address or an
  OPML file, and pick up each episode where you left it, with chapters, a speed
  of its own, a sleep timer and downloads. No account needed.

**Now Playing**
- The artwork and the lyrics side by side, or either one alone, over a
  visualizer that fills the pane. Fullscreen, for a second screen or a party.
- Synced lyrics, with a word-by-word karaoke sweep where word timing exists.
  Import your own lyrics, or adjust their timing in the app.
- Lyrics found online from LRCLIB or from YouTube Music's own, whichever you
  choose in the lyrics pane.
- Eight visualizer styles in your accent colour or the artwork's, and an
  optional set of animated presets.
- An accent colour of your choice: Rambutan red, the playing cover's colour,
  or any colour you pick. The phone remote follows it.

**Your own music**
- Choose the folders that hold your music files, and play their songs beside
  YouTube Music, under Library, On this computer. Search finds them too, with
  no connection.
- Their lyrics come from an `.lrc` file beside the song, or from its tags. A
  song without a cover of its own shows its folder's picture (`cover.jpg`,
  `folder.jpg` and the like).
- Any other music file plays too: open it (Ctrl+O), or drop files or a folder
  on the window to play them, or on the queue to add them to its end.
- Local playlists, which can hold songs from YouTube Music and from your
  computer, import M3U files and export as `.m3u8`.
- If you turn it on, a song from your computer is looked for on YouTube Music
  when it plays or you open its menu. A match gives it a radio for autoplay,
  likes and playlists, and the cover, artist or album its tags lack.

**Offline**
- Download songs, albums and playlists, and play them with no connection.
- Export downloads as ordinary audio files, if you want them elsewhere too.

**Beyond the window**
- **Phone remote:** control playback, the volume and the queue from your
  phone's browser, and search for songs to play. You pair a phone by scanning
  a QR code, and the remote works only on your local network.
- **OBS overlay:** show what is playing on your stream, in a style you edit
  in the app.
- **Last.fm:** scrobbling, plus your Last.fm stations on Home and on artist
  pages. Scrobbling works with Rambutan's own API key, or with an API key of
  your own.
- **ListenBrainz:** send what you play to ListenBrainz, or to a server of your
  own that accepts ListenBrainz listens; and, with your ListenBrainz token,
  artists' stations from LB Radio on their pages, beside Last.fm's, and the
  Daily Jams, Weekly Jams and Weekly Exploration it makes for you, on Home.
- **Discord:** show what you are listening to in your status.
- **Spotify import (experimental):** bring your playlists over from Spotify's
  data export, a CSV of songs, or public share links.
- **Audiobooks:** play the books on your own Audiobookshelf (2.26 or later) or
  BookOrbit (3.0 or later) server, with chapters, a speed of their own, and your
  place kept in step with the server.

**Your desktop**
- Media keys and the system's media controls (Windows media overlay, MPRIS on
  Linux), and a tray icon. On Windows, the taskbar preview has media buttons
  and the taskbar button shows the track's progress.
- A notification when the track changes while Rambutan is in the background
  (off by default; on Windows, in the installed app only).
- A mini player that can stay on top of other windows.
- Keyboard shortcuts for everything (press F1 to see them), screen-reader
  names on every control, and a reduced-motion mode.
- Profiles, each with its own sign-in, settings, queue and downloads.

Rambutan is not affiliated with, or endorsed by, Google or YouTube. You need
your own YouTube Music account to use your library; browsing, search and
playback work without one.

## Install

Download the newest build from
[Releases](https://github.com/ophionos/Rambutan/releases).

### Windows 10 and 11

Run the `Setup.exe`, or unzip the portable build. The installer is not
code-signed, so Windows SmartScreen warns first: choose **More info**, then
**Run anyway**.

### Linux (x64)

Download the `.AppImage`, make it executable (`chmod +x` on the file) and run
it. It needs:

- the PulseAudio client library (`libpulse`, which also works with PipeWire),
- fontconfig,
- fonts with CJK and emoji coverage, such as Noto.

Your sign-in goes into the system keyring (GNOME Keyring, KWallet or another
Secret Service). **If no keyring is running, the sign-in is stored
unencrypted**, in a file that only your user account can read. The sign-in
screen tells you which one applies.

### Sign in

Open **Sign in** in the app and follow its steps. In short: sign in to
music.youtube.com in a private browser window, open the developer tools, and
copy one request as cURL. Rambutan picks it up from the clipboard. Then close
the private window without signing out.

YouTube stops accepting a copied sign-in a day or two after Rambutan last ran.
To have Rambutan renew it by itself, also copy the request to
accounts.google.com from the same private window (the sign-in screen has an
optional step for it). Those cookies give access to your whole Google account,
not only YouTube; Rambutan sends them only to accounts.google.com and keeps
them the same way as the YouTube cookies.

### Updates

The app checks this repository for new builds and downloads them. The status
strip at the bottom of the window says when one is ready. It installs when you
quit Rambutan, or at once with Restart now; it never closes a running app.

## Settings

Everything is in **Settings**, in the sidebar. The sections are:

| Section | What you set there |
|---|---|
| Account | Your sign-in. |
| Playback | Crossfade, volume normalization, streaming quality, autoplay, the equalizer, the audio cache and the output device. |
| Downloads | The download folder, and exporting downloads as audio files. |
| Music on this computer | The folders that hold your music files, Rescan, and finding them on YouTube Music (off until you turn it on). |
| Appearance | The accent colour, the album-art tint, the visualizer's style, colour and frame rate, and motion. |
| Language | The display language. |
| Behavior | Whether closing the window keeps Rambutan running in the tray, (Windows) the media controls on the taskbar, and the notification when the track changes. |
| Lyrics | Online lyrics lookups on LRCLIB or YouTube Music, as chosen in the lyrics pane (off until you turn them on). |
| Listening history | The play log behind Stats, and adding your plays to your YouTube Music history (off until you turn it on). |
| Discord, Last.fm, ListenBrainz | Turn on Discord and choose what it shows; connect to Last.fm or ListenBrainz. |
| Phone remote | Turn the remote on and pair a phone. |
| OBS overlay | Turn the overlay on, copy its address, and edit its style. |
| Updates | Check for a new build. |

To add a profile or switch to another one, open the account menu at the
bottom of the sidebar. Switching restarts the app.

Your settings, lyrics, logs and (unless you choose another folder) downloads
live in one folder:

- Windows: `%LOCALAPPDATA%\Rambutan`
- Linux: `~/.local/share/Rambutan`

Each profile other than the first has its own folder under `profiles/` in it.

**Limits:**
- You sign in by copying a request from your browser's developer tools. There
  is no Google sign-in page.
- The app is in English only.
- On Linux, the app has been checked on real hardware with one desktop so far
  (COSMIC on Wayland). On Wayland, the mini player can't stay on top of other
  windows, because Wayland doesn't allow it.

## Report a problem or an idea

Use the [issue forms](https://github.com/ophionos/Rambutan/issues/new/choose):
**Bug report** for something that does not work, **Feedback or idea** for
everything else. Please search the open issues first.

A bug report helps most with the end of the log file, `logs/rambutan.log` in
the folder above. The log holds no cookies or keys, but it can name tracks you
played.

If Rambutan crashes, it keeps a crash file on your computer. At the next start
it offers to open a bug report with that file filled in. Nothing is sent
until you submit the report yourself.

## Development

Rambutan is written in C# on .NET 10, with an [Avalonia](https://avaloniaui.net)
interface. Release builds are compiled ahead of time (NativeAOT).

You need:

- the [.NET 10 SDK](https://dotnet.microsoft.com/download);
- on Linux, the PulseAudio, Wayland and X11 client libraries, fontconfig and
  Noto fonts (the full list is in [CONTRIBUTING.md](CONTRIBUTING.md));
- for a release build, `clang` (and `zlib1g-dev` on Linux);
- only to change the phone remote or the OBS overlay, Node.js and npm.

```bash
dotnet build Rambutan.slnx -warnaserror
dotnet test --solution Rambutan.slnx
dotnet run --project src/Rambutan.App

# No account or network needed: recorded catalog, generated audio
RAMBUTAN_DEMO=1 dotnet run --project src/Rambutan.App
```

[CONTRIBUTING.md](CONTRIBUTING.md) explains how the code is laid out and what
a change needs before it can merge. Everyone who takes part follows the
[code of conduct](CODE_OF_CONDUCT.md).

## License

Copyright (C) 2026 Ophion and contributors.

Rambutan Music Player is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by the Free
Software Foundation, either version 3 of the License, or (at your option) any
later version. See [LICENSE](LICENSE).

The components it includes keep their own licenses; see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
