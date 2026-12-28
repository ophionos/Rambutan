# CLAUDE.md

Guidance for Claude Code (claude.ai/code) working in this repository.

## Project

Rambutan is a native desktop client for YouTube Music — .NET 10 + Avalonia 12,
**no webview anywhere in the process** — for Windows and Linux. It owes no other
client (including Kodama, the maintainer's earlier WebView2 client, whose source
is not reachable from here) compatibility or migration.

## Where work is tracked

**GitHub is the single source of truth for work and direction.** Repository
documentation (this file, the README, comments) describes only what the code is
and the rules for changing it: no plans, roadmaps, phases, status, release
history or decision history. Don't create a PRD or plan document, and don't add
status tables or trackers to Markdown files. What is built is in the code; what
is not is an issue.

- **Issues:** requirements not yet built, bugs, follow-ups, UX findings, checks and
  decisions. A design note for a feature goes in its issue. Open a new issue for
  anything found and not fixed in the change at hand; close issues with the PR
  that fixes them (`Fixes #n`).

**Decisions belong to the maintainer.** Don't settle an open question in an issue by
implementing an answer. If a task depends on one, say so and ask. When a decision is
made, comment it on the issue (what was decided, by whom, when) before the issue
closes, and move any lasting rule into this file, without an issue number.

## Commands

```bash
dotnet build Rambutan.slnx -warnaserror   # what CI runs; note .slnx, not .sln
dotnet test --solution Rambutan.slnx
dotnet run --project src/Rambutan.App
dotnet publish src/Rambutan.App -c Release -r linux-x64   # AOT smoke (CI runs win-x64 + linux-x64)

# InnerTube fixtures: record / diff against live YTM (live-diff also checks Last.fm stations)
dotnet run --project tools/Rambutan.FixtureRecorder -- --help
# Spotify's share links (the maintainer's machine only, not CI): spotify <link>, spotify-live-diff

# Web apps (web/remote, web/overlay; each its own npm project, output → src/Rambutan.LocalApi/wwwroot/)
npm install && npm run build
```

**Diagnostics env vars:** `RAMBUTAN_STARTUP_TRACE` (startup timing),
`RAMBUTAN_STARTUP_EXIT` (exit after startup, for measuring), `RAMBUTAN_VIZ_TRACE`
and `RAMBUTAN_KARAOKE_TRACE` (visualizer and karaoke frame times),
`RAMBUTAN_LOCALE` (override the UI language), `RAMBUTAN_DATA_DIR` (keep settings,
cookies, caches and logs in another folder; each folder is its own instance, so
copies in different worktrees run side by side; sidecars stay shared). That
folder is the root of its profiles (below); `--profile <name or id>` picks one.
Every data folder but the installed app's has its own pair of preferred LocalApi
ports (`AppDataLocation.PreferredPorts`). `RAMBUTAN_TOOLS_DIR` moves the sidecars
too, so a branch with another ffmpeg pin can't replace the installed app's.

**Demo mode:** `RAMBUTAN_DEMO=1` (or `anonymous`) runs the app on the recorded
fixtures with generated audio and placeholder art, no network needed;
`RAMBUTAN_DEMO_LATENCY` and `RAMBUTAN_DEMO_FAIL` produce loading and failure states
on demand. Details in `Services/Demo/DemoOptions.cs`. A demo never installs or
updates yt-dlp or Deno; it still prepares ffmpeg, in the shared tools folder unless
`RAMBUTAN_TOOLS_DIR` says otherwise. In cloud sessions, use the
**`demo` skill** (`tools/ui-driver/ui.py` on Xvfb) to launch, click, type and
screenshot. That's how UI changes get looked at here (definition of done, item 3).

**Cloud sessions:** `.claude/hooks/session-start.sh` installs `dotnet-sdk-10.0`
from Ubuntu's archive and restores packages. `dotnet-install.sh` does not work
there, because the network policy blocks Microsoft's download hosts. If `dotnet`
still isn't available, say you couldn't verify; don't imply you did. The Linux container can build and
test everything, and can show the UI in demo mode on Xvfb (the `demo` skill). It
can't reach YouTube Music, play audible sound, or exercise Windows-only code (SMTC),
so say which checks were impossible.

## Definition of done

1. `dotnet build Rambutan.slnx -warnaserror` passes. **Zero warnings is the
   baseline**; a new warning is a regression.
2. `dotnet test --solution Rambutan.slnx` passes. Logic changes come with tests; Core logic and parsers
   always get tests.
3. UI changes are looked at (screenshots via `dotnet run`), not inferred from XAML.
   If you couldn't look, say so.
4. Issues the change fixes are closed by it (`Fixes #n`), and anything it leaves
   open is an issue. README and this file are updated in the same change when it
   makes them wrong.
5. Commit style follows the history: an imperative, plain-English subject with no
   `feat:`-style prefix, and a body explaining *why*, ending with what was verified
   (e.g. "build -warnaserror clean; 143 tests pass"). Work goes on a branch and
   merges through a PR to `main`.

## Delegation

A session that has subagents and the gate script (`~/.claude/tools/gate.ps1`,
which reads `.claude/gate.json`) uses them as below. A session without them
runs the commands of the definition of done directly.

- **Items 1 and 2 are the gate.** Run `gate.ps1` as a background command and
  keep working: no arguments for build and tests, `aot` for the win-x64 AOT
  publish (after a package change or a serializer change), `full` for all
  three. `.claude/gate.json` holds the same commands as this file; change both
  together. Run a single test directly while writing it.
- **Finding code:** the Architecture section below answers most "where does it
  live" questions. For a flow that crosses projects, send a read-only search
  agent one question and read only the lines it reports.
- **Implementation agents** get a written spec: the files, the tests to write
  first, and the paragraphs of this file that apply (give them by their bold
  lead words). They do not commit and do not touch GitHub. The session reads
  the diff, then runs the gate.
- **Never delegated:** the playback coordinator and state machine in Core;
  cookies, credential vaults and Google sign-in; a new or updated NuGet
  package (the AOT and licence vetting under Hard constraints); a change to a
  versioned format or a settings migration; recording or scrubbing fixtures;
  anything an open decision in an issue covers.
- **Looking at the UI stays in the session on the maintainer's machine.** The
  app there may be the maintainer's own running window, and an agent does not
  know the rules for it. In a cloud session the `demo` skill can run in a
  subagent, which returns screenshots and what it saw.
- A subagent does not have the session's GitHub sign-in or memory. Paste the
  issue text it needs into its prompt.

## Architecture

Ten projects under `src/`. **Feature libraries reference `Rambutan.Core` only;
`Rambutan.App` composes everything.** Never add a reference between feature
libraries; a type two of them share belongs in Core.

| Project | Role |
|---|---|
| `Rambutan.Core` | Playback coordinator + state machine, queue, ports (`ICatalog`, `IStreamSource`, `IAudioPlayer`), `AppLog`. **Pure C#, zero I/O, no package refs** without discussion. |
| `Rambutan.InnerTube` | YTM API client implementing `ICatalog`. Parsers tested against recorded fixtures. |
| `Rambutan.Streams` | yt-dlp + ffmpeg + Deno sidecars, stream resolution, audio disk cache, the downloads' fetcher (`GoogleVideoFetcher`, Core's `IAudioFetcher`), export through the ffmpeg executable (with the track's ids in keys of our own, `YOUTUBE_VIDEO_ID` and `YOUTUBE_SONG_ID`, `Core/Local/LocalTagValues`: a Vorbis comment, an ID3 `TXXX` frame, and in an .m4a, whose muxer drops unknown tags, freeform atoms `Mp4FreeformTags` adds afterwards; never rename them, they stay in users' files). The **only** project that touches stream extraction. |
| `Rambutan.Audio` | Engine: ffmpeg decode → ring buffer → crossfade mixer → SoundFlow output, FFT analyzer. Reads googlevideo URLs directly (no proxy). Also reads local files' tags, length and cover (`FfmpegMediaFileReader`), so libav stays in one project. |
| `Rambutan.LocalLibrary` | The local library: scans the watched folders into the per-profile index (`local-index.json`) and cover cache (`local-covers`), through Core's `IMediaFileReader`, and plays them (`LocalFirstSource`). Also the downloads (`DownloadStore`, played by `DownloadsFirstSource`; kept apart from the cache: no cap, no eviction), recorded on their files' entries in that index, the offline copies of pages (`KeptCollectionStore`), and the local playlists' file (`LocalPlaylistStore`, `local-playlists.json`; their rules and `LocalPlaylistLibrary` are `Core/Playlists`). |
| `Rambutan.Spoken` | Podcasts and audiobook servers, both optional (Settings, off by default): the listening places' file, the feeds, the servers' clients. |
| `Rambutan.Lyrics` | Lyrics model + timing rules, LRC parser/writer, Lyricsfile (YAML subset) parser for LRCLIB's word-synced records, LRCLIB provider + chain, per-track cache, custom-lyrics store, `LyricsService`. |
| `Rambutan.Integrations` | SMTC (Windows), MPRIS and the tray-host check (Linux, over D-Bus), track-change notifications (Windows toasts under the installed shortcut's AUMID, so never in a dev or portable run; `org.freedesktop.Notifications` on Linux), single-instance, Velopack updates, Discord Rich Presence (hand-rolled IPC), Last.fm scrobbling and stations, ListenBrainz scrobbling (the token kept with its server in `App/Services/ListenBrainzTokenVault`, so it never goes to another server) and artists' stations (LB Radio). |
| `Rambutan.LocalApi` | Kestrel host started on demand: `/remote` (the phone remote, on the LAN only while its setting is on; token pairing, state over SSE) and `/overlay` (the OBS overlay, in its own host on loopback only, port 41742 for the installed app's data folder, with its own read-only key; style file `overlay-style.json`, versioned). |
| `Rambutan.App` | Avalonia UI (CommunityToolkit.Mvvm), custom controls, **plus app services**: settings store, cookie vault, artwork cache, logging, sidecar bootstrap, tray. |

**Ports and adapters:** Core owns orchestration and
defines the interfaces it needs; feature libraries implement them thinly
("translate, don't decide"); App binds them. Logic that can be tested without I/O
belongs in Core. Libraries log through `Core.Diagnostics.AppLog` (App installs the
file sink), never to files directly.

**Where things actually live** (not always where you'd guess):
- Settings: `App/Services/AppSettingsStore.cs`, a single versioned `AppSettings`
  class persisted as JSON. Add fields with sensible defaults; a rename or change of
  meaning needs a migration. The model lives in App; a feature library that needs
  a setting gets the value passed in by App, not the model.
- The Settings page: sections of rows in one column, and from a pane with
  room for two columns beside the section list, two
  (`Core/Layout/SettingsColumnFit`, `Controls/SettingsColumnsPanel`). The
  sections keep their order, down the first column and then the second,
  split where the two heights are nearest, and Tab follows that order. A
  setting that sends something, or needs more than a line or two, has a short
  help and its full wording behind a button (`Controls/HelpDetails`): the
  short line already names what goes to whom, and the filter searches and
  opens the full one. The section list marks the section in view (`Core/Layout/SectionInView`; in
  two columns, the first in order that is in view).
- Credentials: `App/Services/CookieVault.cs`, `LastFmSessionVault.cs`,
  `LastFmKeyVault.cs` (the user's own Last.fm API key and secret),
  `RemoteTokenVault.cs` (the phone remote's pairing) and
  `AudiobookServerVault.cs` (the audiobook servers, each with its tokens,
  never a password), all through `StoredCredential`: DPAPI on Windows; on Linux the Secret Service
  (`Integrations/Linux/SecretServiceStore`, D-Bus via Tmds.DBus.Protocol, no
  native libsecret), items keyed by the data folder. **With no keyring running,
  Linux falls back to an unencrypted 0600 file**, and the sign-in screen says so.
  `CookieVault` also keeps the optional Google sign-in (`InnerTube/GoogleSignIn`,
  the accounts.google.com cookies). When a check finds the session refused and
  rotating fails, `InnerTubeClient.ReissueSessionAsync` replays Google's sign-in
  redirects with it to get new youtube.com cookies. Those cookies open the whole
  Google account: they go to accounts.google.com and nowhere else.
- Profiles: `App/Services/Profiles.cs`. A profile is a data folder:
  `default` is the root data folder itself, others are `profiles/<id>` (the
  folder comes from the id, never from the file), listed in the versioned
  `profiles.json` in the root. Downloads are per profile. Switching restarts the
  app (`App.AfterExit`); deleting removes the folder and the keyring items
  keyed by it, never while that profile runs.
- Styling: stock `FluentTheme`; our tokens (colours, radii, type sizes) in
  `App/Styles/Tokens.axaml`, which also pins the theme's own colour keys; our
  look for the stock controls (drop-downs, switches, menus, tooltips, check
  boxes, progress bars, the focus ring, the window's own buttons) in
  `App/Styles/Stock.axaml`, which reaches the theme's template parts by name
  (`StockControlsTests` fails when one is renamed; a value set in the theme's
  template outranks a style without a state in its selector); the app's own
  control styles in `App/Styles/Controls.axaml` and `Browse.axaml`, icons as geometry in `App/Styles/Icons.axaml` (not a font; glyph
  fonts differ per platform). No third-party theme packages. The UI font is
  Figtree, bundled under `Assets/Fonts` (OFL); it is Latin-only, so Inter comes
  first in the fallback chain (`Program.cs`). Album art is blurred **once** into a
  page-background layer with translucent panels above it (Avalonia has no
  backdrop blur). `Controls/PageBackground` measures each cover once as it
  arrives (`Core/Appearance/CoverBackdrop`): the weaker its colour, the greyer
  and dimmer it is drawn, so a pastel reads as neutral dark, not brown; a
  vivid cover keeps its colours. It then blurs the cover's small decode
  (`Core/Appearance/BackdropBlur`) and draws that picture scaled up, blurring
  again only when the window's size clearly changed. Never a live
  `BlurEffect` there: it runs again for every frame anything above it causes.
  For the same reason the covers and their scrim are kept as one picture
  (`BitmapCache`), and so is Now Playing's gradient: without a GPU, a gradient
  or a scaled picture under the visualizer costs more than the visualizer.
  Give a new one of either there a cache too.
  An endless animation (`IterationCount="Infinite"`) must stop matching a
  hidden control: Avalonia only pauses it, and a paused one still wakes the UI
  thread every frame. Its selector asks for `[IsVisible=True]`, or, when an
  ancestor hides it, its style sets `controls:HiddenAnimations.Stop` and the
  animation's selector leaves out `.unseen`; loading bars are covered for all
  (`Controls/HiddenAnimations`, enforced by `HiddenAnimationsTests`).
  A selector under an ancestor's class names its control types, never
  `:is(Control)`: that would keep every page with an icon in memory after it is
  left (an Avalonia bug, enforced by `PageMemoryTests`).
- Accent: the user's choice (Rambutan red, the cover's colour, or custom).
  `Services/ThemeColors` resolves it, `Core/Appearance/AccentPalette` makes it
  readable and derives the rest (the Fluent ramp, button states, white or dark
  text on it; the default red stays a fixed table equal to `Tokens.axaml`;
  a cover's colour first goes through `AccentPalette.ForCover`, which gives
  the default red for a grey and raises a weak colour to a chroma floor in
  OKLCH (`Core/Appearance/Oklch`), hue kept; a custom colour never does), and
  `Services/AccentResources` writes it into the app's resources, changing the
  accent brushes in place. So reach the accent only through those brushes or
  DynamicResource, and draw on it with `Token.Brush.OnAccent`, never with a hex
  literal or white. The phone remote gets it in its state.
- Visualizer: `FftAnalyzer` emits raw bands, and a decimated stereo waveform
  for the styles that draw one; smoothing and peaks live in
  `Controls/VisualizerControl`, which draws on the composition thread. Keep it
  that way: the OBS overlay smooths the raw bands itself. Now Playing draws
  through an `IVisualizerRenderer` on Skia's canvas (Avalonia's Skia lease),
  one per style (`VisualizerRenderers.Create`), which asks only for the inputs
  it uses; beats come from `Core/Visualizer/OnsetDetector`. A renderer is
  built on the UI thread and from then on belongs to the render thread, which
  disposes it; it allocates nothing per frame (`VisualizerRendererTests`),
  except the shader presets, which build a SkiaSharp shader each frame (a few
  hundred bytes, bounded by `VisualizerPresetTests`; SkiaSharp can't update a
  built shader's uniforms).
  The animated presets are our own: SkSL shaders under `App/Visualizer/*.sksl`
  (`ShaderRenderer`) and the feedback loop (`FeedbackRenderer`), not projectM.
  They show only while the "Animated presets" setting is on, whose help says
  they cost more processor and graphics card. They draw offscreen at
  `VisualizerRenderScale` (half the device pixels at most, within a GPU and a
  smaller software budget) and scale up; without a GPU context they draw in
  software and Now Playing says so. They move only with the feed's activity, so
  they come to rest when it stops. A new preset passes the photosensitivity
  test in `VisualizerPresetTests` (at most 3 flashes a second, from WCAG 2.3.1).
  The visualizer always fills the Now Playing pane (the stage), dimmed under
  the artwork and more under the lyrics. Two header toggles (`ShowArtwork`,
  `ShowLyrics`) put the artwork and the lyrics over it: side by side from
  `NowPlayingView.SideBySideWidth`, else the lyrics take the pane under a
  header of a small cover, the title and the artist. The artwork and its
  title take their sizes from the stage (`Core/Layout/NowPlayingLayout`).
  Fullscreen follows the same toggles. Changing the style
  automatically (`VisualizerCycler`) picks among the styles the picker offers.
  The radial style draws around the artwork in place of the stage, and the
  stage draws bars where there is no artwork to draw around (hidden, no
  cover, or only the header's small cover).
  `NowPlayingViewModel` decides which one shows and polls. The
  "artwork" colour is `Core/Visualizer/ArtworkColor`, read from a small
  decode of the cover by `Services/ThemeColors`. The compact meter and
  the overlay preview draw with Avalonia's primitives, always as bars. The overlay style
  editor's native preview reuses the control with `OverlayBars`, which groups
  bands as the overlay page does. Each redraw costs a compositor frame, so the
  control redraws only through `VisualizerRedrawGate` (visible change only, at
  most `MaxFrameRate` a second); the meter and Now Playing follow the user's
  "Visualizer frame rate" setting, 30 fps by default. A style that moves on its
  own (`IsAnimated`) draws at that cap instead, until the feed stops or goes
  silent (paused, the output runs on) and it comes to rest. Each analyzer output runs only while a reader calls it
  (`CopyLatest`, `CopyWaveform`) within its `ReadLease`, so a reader that
  isn't seen stops reading: the control stops while it is inactive or its
  window is minimized or hidden.
- Startup: `App/Services/StartupCollection` holds the garbage collector off
  until the first frame. A NativeAOT process's first stack trace sorts a table
  of every method in it (about 19 ms), so nothing on the startup path writes an
  expected exception out; Avalonia's log goes to the trace in debug builds only
  for that reason.
- Native Wayland: `App/Services/WaylandFramePacing` (frame pacing) and
  `App/Services/WaylandToplevel` (raising a window) reach into
  Avalonia.Wayland's internals by name; `WaylandFramePacingTests` and
  `WaylandToplevelTests` pin those names, so an Avalonia update that renames them
  fails there. Every window's app id is `rambutan`, set through
  `WaylandPlatformOptions.AppId` (`Program.WaylandOptions`); unset, Avalonia
  sends the assembly's name. The dock icon comes from the hidden `rambutan.desktop` and hicolor
  PNGs that `Integrations/Linux/LinuxAppEntry` writes; the AppImage owns the
  entry, other runs on the installed data folder only fill a missing one.
- Output device: it runs while anything plays, and `EngineAudioPlayer` stops
  it, with the progress timer, after `OutputIdleTimer.DefaultDelay` (10 minutes)
  paused or stopped; play and resume start it again. A shorter delay makes
  quick resumes slow (a Bluetooth output can lose the start of a track), so
  don't shorten it without the maintainer.
- Page history: `ViewModels/NavigationService` keeps one back and forward
  history for every page, sidebar roots included: a sidebar click puts the
  page it leaves on the back stack and drops the forward stack, and each
  entry remembers its sidebar section, so Back lights the entry it returns
  to. The root already showing adds nothing, and a root made anew (Settings,
  a rebuilt Library) takes the old one's place, in the history too. A view
  model made for each visit listens to app-lifetime services only through
  `Services/WeakListener`, or the service keeps its page. The history is cleared when requests
  go out as someone else (`OnSignInChanged`), and a `rambutan://search`
  link starts without one.
- Keyboard: a page remembers which of its controls had the focus
  (`Controls/FocusMemory`, by what the control shows, since views are built anew),
  and Back gives it back when the focus was in the page being left, or nowhere. Alt+Left and
  Alt+Right reach the window before a text field or a list takes them.
- Chips and segments are a `Controls/ChipList` bound with `Chosen`, never a ListBox
  with `SelectedItem`: a ListBox selects its first item while a page is rebuilt and
  writes that to the view model.
- Sidebar pins: albums, YouTube Music playlists and local playlists the user
  pinned (never artists or songs), under the destinations in the expanded
  sidebar; the rail shows destinations only. The rules are
  `Core/Sidebar/SidebarPinLibrary`, the file `sidebar-pins.json`
  (`App/Services/SidebarPinStore`, versioned, per profile; a newer or
  unreadable file is left in place and the section says pins can't be
  changed), the section `ViewModels/SidebarPinsViewModel`. A pin keeps the
  title and cover it had, so it draws signed out and offline, and takes new
  ones when its page loads; a playlist pins under its bare id, never the
  `VL` browse form. A pin only navigates (`NavigationService.OpenPin`). Pin
  and Unpin are in the card menu, the hero's More and the row's own menu,
  which also moves it (Alt+Up, Alt+Down). A local playlist that is gone stays
  as a dimmed row that can be unpinned. The pins never raise the window's
  minimum height (`MainWindow.FitSidebar` counts the destinations); they
  scroll.
- Mini player: the main window itself, not a second window.
  `MainWindow.ApplyMiniPlayer` changes its shape, the `mini` class hides what
  it has no room for (`fullOnly` / `miniOnly` in `Controls.axaml`), and
  `WindowStatePersistence` keeps its bounds apart from the full window's. The
  page and panels stay underneath, so leaving puts them back. Native Wayland
  can't keep a window on top, so there the pin is disabled and says why.
- Fullscreen: two modes in the main window. The drawn caption's fullscreen
  button gives the whole app the screen; Now Playing's fullscreen button
  (`NowPlayingViewModel.IsFullscreen`) gives it to Now Playing: the
  `stagefull` class hides the `frame` (title bar, sidebar, player bar, queue)
  and `MainWindow.ApplyStageFullscreen` sets the window state. Its controls
  fade out after 3 s without input, and the pointer with them, but only
  while the window is active: over an inactive window (a dialog has the
  focus) the pointer stays. Esc and F11 leave either mode, and
  leaving the window's fullscreen from outside ends the visualizer's too.
  Neither mode is saved (`WindowStatePersistence` writes only Normal or
  Maximized), and fullscreen and the mini player end each other.
- Taskbar (Windows): the buttons under the taskbar preview and the progress
  on the taskbar button are `Integrations/Taskbar` (`TaskbarToolbarState` holds
  the rules, `TaskbarThumbnailToolbar` the `ITaskbarList3` calls) and
  `App/Services/TaskbarControls`, which forwards the window's messages and
  draws the icons from `Icons.axaml` (`TaskbarGlyphs`). Windows takes the
  buttons once per taskbar button and never removes them, so the setting
  hides them. The bar stays in the normal state, paused or not: the paused
  and error states draw yellow and red, which read as warnings.
- Speech (podcast episodes and audiobooks) plays through the same coordinator
  and queue under ids of its own (`Core/Spoken/SpokenIds`: `podcast:…`,
  `audiobook:…`), which are in `queue.json` and never change form.
  `Spoken/SpokenFirstSource` sits outermost on `IStreamSource` and answers them
  from the `ISpokenSource` that owns them; one never reaches the streams or
  YouTube Music. The coordinator asks `ISpokenPlayback` where to resume and
  for chapters, under its lock, so both come from memory. Speech has a speed
  of its own (`PlaybackSettings.SpokenSpeed`; `Audio/TimeStretcher` keeps the
  pitch), no crossfade, preload or autoplay; Next and Previous move by chapter.
  `Core/Spoken/SpokenPlaces` keeps the listener's place in each
  (`spoken-places.json`, versioned, per profile): of two places the one changed
  later wins, here or on a server, and it is finished in its last 30 s.
  Nothing that counts or announces music hears of speech
  (`PlaybackListenerHub.AddMusic`), and no lyrics are looked up for it.
- Podcasts: off until the setting is on, and while it is off nothing is asked of
  anyone, a queued episode's cover included (`App/Services/PodcastService`,
  composed in `App.Podcasts.cs`; turning it off stops a playing episode and takes
  its pages out of the history). `Spoken/Podcasts/PodcastLibrary` owns the
  followed shows (refreshed hourly while the app runs) over `PodcastStore`;
  `EpisodeDownloads` knows a download by its file, so there is no list to go
  stale. The episodes' files name their show, so one begun stays in Continue
  listening though its show isn't followed; a file with none begun or queued goes
  at the next start. A feed is a stranger's document: `FeedParser` reads it through
  `Core/IO/LenientXml` (no DTD, no entities of its own), at most 32 MB and the
  5,000 newest episodes; notes become plain text (`Core/Podcasts/NotesText`), and
  only http and https addresses are kept (`WebAddress`). An address on the local
  network is dropped, and a redirect to one refused, unless the feed itself is
  there or the user typed it. That goes by the address alone: a public
  name that resolves to a local address isn't refused, nor a redirect that ffmpeg
  or the artwork cache follows, so a home server under a public name works.
  File names come from hashes, never from a feed. Logs
  name a feed's host only, since a private feed's address is its password.
  `PodcastActionsViewModel` holds what every row and page does with an episode
  and tells them of changes. Apple's directory is asked only by a search or a
  pasted Apple Podcasts link.
- Audiobooks: `Spoken/Audiobooks`, for Audiobookshelf and BookOrbit behind one
  `IAudiobookClient`; the pure rules are `Core/Audiobooks`, and
  `App/Services/AudiobookFeature` turns it on and off
  (`AppSettings.AudiobooksEnabled`): while off nothing is sent and a book of the
  queue says why it doesn't play. A server's tokens go only to the address
  stored with them, in headers (BookOrbit's refresh token in a body), never in a
  URL or a log. No request follows a redirect while it carries one; only the
  finder does, which sends no sign-in, and a changed address is a new sign-in.
  One renewal runs at a time per server, and the new
  refresh token is saved before it is used; a refused one asks for a new sign-in
  and isn't tried again. A track of a book has no cover URL: the cover is kept
  under `audiobooks/covers` and found by id through `KeptCovers`. Each server's
  list is kept in `audiobooks/<server key>.json` (versioned, derived data).
  `AudiobookSync` sends the place every 15 s, on a pause and at the end, with the
  time really listened; what couldn't be sent goes later (the time with its
  place, `SpokenPlace.Unsent`), unless the server's place is the newer one. A book that started before the server's place came
  asks for it again before its first report, and under a minute of listening
  gives way to it. Audiobookshelf dates what an open session says as now, so only
  a place made now goes through one; an older one goes with its own time.
- Clearing the queue: Clear in the queue's header removes what is up next and
  keeps the playing track and those played. Autoplay, when it is on, fills the
  queue again only once that track ends or is skipped
  (`PlaybackCoordinator.ClearUpcoming`), never ahead of time as it otherwise
  does. Clear and removing one track offer Undo, which puts the tracks back in
  their place, shuffle's original order included (`QueueModel.PutBack`), and
  says so when another queue has taken that one's place. A change that makes
  another track next also drops the one already prepared to follow.
- Sleep timer: `Core/Playback/SleepTimer`, for music and speech: a time (the
  sound fades out over 8 s), or the end of the track or chapter. It isn't kept
  between runs.
- Lyrics degrade in explicit states: word-synced → line-synced → plain → "no
  lyrics found". Imported custom lyrics always win over providers.
  A local track's own lyrics come next (`Lyrics/Store/LocalLyrics`): the
  `.lrc` beside the file (found ignoring case; its bytes decoded by
  `Core/Text/FileText`: a byte order mark, else UTF-8 if valid, else
  the system's ANSI code page, Windows-1252 off Windows), then an ID3v2
  tag's `SYLT` (`Lyrics/Parsing/SyltParser`; libav doesn't expose it), then
  its other tags (read through `FfmpegMediaFileReader.ReadLyrics`, which
  waits for ffmpeg); a text that parses as synced LRC shows synced. They are read on each lookup, never cached, and
  whatever the online-lookup setting; the chosen source's cache and the
  source come after them. The online sources are LRCLIB and YouTube Music
  (`Lyrics/Providers/YouTubeMusicLyricsProvider`, through the stations'
  signed-out `InnerTubeClient.GetLyricsAsync`: the watch page's Lyrics tab,
  then the page it opens, asked first as YouTube Music's Android app,
  whose answer times the lines (line-synced, never words), else as the web
  client (plain text); with YouTube Music's credit line shown beside its name; a local file asks by its match's id, its tagged
  song's whatever the setting, and caches under its own id, and a file
  with no song asks nothing and caches no miss). The user chooses one in the pane
  (`AppSettings.LyricsSource`, LRCLIB by default); only that one is asked,
  never the other after a miss, and each keeps its own cache (LRCLIB's in
  `lyrics/cache`, YouTube Music's under it in `youtubeMusic`). Lyrics text
  is the publisher's: a fixture keeps a recording's shape with invented
  lines.
- Artwork: hand-rolled `Controls/RemoteImage` + `Services/ArtworkCache`.
- Play log and stats: `App/Services/PlayLog` listens on the hub and appends
  each play, with the audio actually heard (`Core/Playback/ListenMeter`, which
  `ScrobbleGate` counts from too), to the profile's `plays.jsonl`: a version
  line, then one play per line, a later line with a play's id replacing the
  earlier one. The file is touched only on the log's own worker, never on
  the hub's thread; a newer or unreadable file is left as it is and nothing
  is added until the user clears it. A record keeps its own title, artists
  and album (`Core/Stats/PlayRecord`), never a file's path, and no link or
  artwork for a local file. On by default (`AppSettings.RecordPlays`; it
  never leaves the machine); Settings turns it off or clears it, after a
  confirmation. Stats is a sidebar page of its own
  (`ListeningStatsViewModel`, a root page of `NavSection.Stats`); it
  reads the whole log on each visit and calculates off the UI thread
  (`Core/Stats/ListeningStats`): the last 7, 30 or 365 days ending today
  against as many days before; a play counts in the top lists after 30 s or
  half the track, and a YouTube play over 20 minutes counts as time only
  (`PlayRules`). The charts are lists (the heatmap's panel is
  `Controls/GridNavigationPanel`), so the arrow keys move through them and
  each bar or hour has a name. The per-day chart's labels
  (`Core/Stats/DayAxis`: weekdays for a week, every fifth day's number for a
  month, a month's name under its first day for a year) are for sight only
  and not in the bars' names; its top line is the busiest day, and a bar is
  at most 48 px wide and at least 3 px high. The four summary tiles are one
  width (`Controls/StatTileGrid`). On a wide pane the two charts sit side by
  side, the per-day chart first, each half the width
  (`Core/Layout/StatsChartsFit`, `Controls/StatsChartsPanel`); narrower, the
  heatmap goes under the chart.
- Home's leading block: two rows of tiles above the shelves
  (`Core/Home/LeadingBlock`, columns by `Core/Layout/TileGridFit`), on plain
  Home signed in only. Their source is YouTube Music's own Listen again or
  Quick picks shelf when Home's first page has one (`ShelfKind.Revisit`,
  known by its title, since InnerTube always asks in English), taken out of
  the shelves; else the play log's latest albums (it keeps no playlist, and
  no link for a local file). Tiles from the log come after the shelves, so
  they show only while the page is at rest at the top
  (`HomePageViewModel.IsAtRest`).
- YouTube Music history: plays go to the account's history only while
  `AppSettings.AddPlaysToYouTubeHistory` is on (off by default) and signed
  in, once a play counts (`Core/Playback/HistoryReportGate`, the stats' 30 s
  rule; never a local file). `App/Services/WatchHistory` listens on the hub
  and sends them one at a time through `Streams/WatchHistoryReporter`: a
  yt-dlp run of its own with `--mark-watched`, which sends the playback and
  the whole-track watch-time reports, with the account's cookies in a
  temporary owner-only cookie file under the profile's `history-runs`,
  deleted after the run; cookies the run rotated go back into the session
  (`InnerTubeClient.ApplyCookies`). Stream resolution
  stays signed out, so a warm-up never reaches the history.
- Context menus start with what they act on (`Controls/MenuHeading`: cover,
  title, artist), which the keyboard passes over; each menu gives
  `ContextMenuHost.AddSource` its entries and its heading.
- Motion: popups fade in through `Controls/PopupFade`, on the compositor (a
  style's animation flashes on the first frame), and the sidebar's fill is one
  piece that slides (`Controls/SlidingHighlight`). Both are off under reduced
  motion, which only the main window's class carries.
- Card menus: a song card has the track menu (`TrackMenuModel`); album,
  playlist and artist cards have their own (`CollectionMenuModel`, acting
  through `CollectionActionsViewModel`); `Controls/ContextMenuHost` opens both,
  from the keyboard too. A card doesn't know whether it is saved or subscribed,
  so its menu offers only to add, and to remove only in a list that says its
  cards are in the library (`CollectionMenu.InLibrary`, the Library tabs).
  Signed out, neither shows; a playlist card's copy to a local playlist
  does, since it only reads. No Rename or Delete on a card: they stay on the
  playlist's page.
- Lists of equal items build only those in view, on `Controls/RecyclingPanel`
  (the arithmetic is `Core/Layout/CardGrid`): `VirtualizingCardPanel` for
  Library's card tabs, `VirtualizingShelfPanel` for the shelves (`ShelfView`)
  and `VirtualizingRowPanel` for the track lists of the playlist and local
  playlist pages and of Library, and for Search's filtered tabs
  (`SearchPage.ApplyPanel`). An item scrolled out is hidden,
  not detached, and the next one in takes over its controls, so what a row or
  card shows must follow its DataContext; Avalonia's own panels build and
  style each row again. The item that last had the focus stays built, and
  `Controls/RovingFocus` asks the panel for the cards a key can reach, so the
  arrow keys, Home, End and Tab act as on the whole list. A list with headings
  or rows of different heights (the album and station pages, the queue, History,
  Search's All) keeps Avalonia's panels: here every item takes the tallest one's height.
- Page heroes: the playlist, album, local playlist and station pages put
  their hero in `Controls/CollapsingHero`, which gives way to a thin bar
  (cover, title, Play, and More with the hero row's other actions) once the
  track list is scrolled, and comes back at the top. The rule is
  `Core/Layout/HeroCollapse`: it collapses only past the hero's height, and
  the offset drops by as much so the rows stay put; a list too short for
  that never collapses, so it can't flip back and forth. A state shown only
  in the hero (a failed page's Try again) holds it up (`HoldExpanded`).
- Small windows: the queue pane closes when the page beside it would be under
  `Core/Layout/QueuePaneFit.MinPage`, and comes back with the room. Asked for
  there, it lies over the page, which keeps its width (`MainWindow.FitQueue`,
  `MainViewModel.IsQueueOver`): it takes the focus, and Esc, a press on the page
  or going to another page closes it; the player bar stays usable, and toasts
  show in the pane. Neither changes the saved choice (`MainViewModel.FitQueue`).
  A hero in a narrow pane gets a small cover and title (`CollapsingHero`'s
  `narrow` class, `Browse.axaml`), so a cover's size stays in the style.
- Finding in a list: the playlist, local playlist and Library lists (On this
  computer's files too, not its Playlists) have a filter field and a sort
  button above the rows (`Views/FindBar`, empty states in
  `Views/FindOutcome`), over a `ViewModels/ListFinder` that lives with the
  page's view model and is never saved. The rule is
  `Core/Lists/ListArrangement` (folding is `Core/Text/FoldedText`, shared with
  `LocalSearch`), run off the UI thread. The page's own collection keeps every
  row in the list's order; the list shows and plays `Find.Shown`, which is
  that same collection while nothing is filtered or sorted, else a list of its
  own. So Play, Shuffle and a row go by `Shown`; Download all, copies, exports
  and edits go by the page's collection, and reordering is off. Rows keep
  their playlist number (`RowNumber.Numbers`). A filter or a sort loads the
  pages left (at most 200, stopped when the page is left or it is cleared),
  and nothing is called missing before they are in. While it is active a
  collapsed hero stays collapsed (`CollapsingHero.HoldCollapsed`). "Newest
  file first" goes by a file's modified time or a download's time: the index
  keeps no time added. Ctrl+F focuses the page's field marked
  `PageFilter.IsField` (Settings' too), else opens Search.
- Side columns: `Core/Layout/SideColumnFit` says whether a pane has room for
  a column of cards beside its main column (the main column's own width, a
  gap, and three cards at least); a narrower pane keeps the one column. It
  knows nothing of the page that asks. Search's All tab uses it: the top
  result and the rows that play (songs, videos) keep the left column at the
  rows' width (`SearchPage.FieldMaxWidth`), and the albums, artists and
  playlists are shelves of cards (`ShelfView`) at the right, in the order
  the answer gave their groups, each with See all. The view tells the view
  model whether there is room (`SearchPageViewModel.HasSideRoom`), which
  moves those groups between `Rows` and `SideShelves`; an answer without
  such a group has no second column. The left column comes first in the
  tree, so Tab and a screen reader go through it, then down the shelves.
  The playlist page uses it for YouTube Music's related playlists
  (`PlaylistPage.Related`, a carousel in the answer to the first page's
  section-level token, `RelatedContinuation`): asked for only once the pane
  has room, after the tracks, and never for a kept copy, whose file has no
  such shelf. The column lies over the list's empty right part, level with
  the first row (`PlaylistPage.RowsMaxWidth` and the gap from the left); it
  stays while the rows scroll and follows the list's top when the hero
  collapses, and the wheel over it scrolls the list. A failed request, or
  an answer without the carousel, leaves the page with one column and no
  error.
  The album page uses it too: beside the track rows at their widest
  (`AlbumPage.RowsMaxWidth`), level with the first row, it shows more by the
  album's artist (`Core/Catalog/MoreByArtist`: the artist page's top songs
  as rows, `Views/TopSongRows`, shared with the artist page; then its
  Albums, without the album shown, Singles & EPs and "Fans might also
  like"). The artist page is asked for only when the column will show (room,
  a live page, an artist link, the tracks on screen), and a request still
  running when the page leaves the screen or loses the room is cancelled
  and asked again later. A failure is a dismissible line in the column,
  never over the tracks; an album without an artist link, the copy kept
  with the downloads, and an artist with none of these have no column. The
  column scrolls by itself and comes after the rows in the tree.
- Offline pages: `Core/Downloads/OfflineCatalog` wraps the `ICatalog` that App
  registers. When an album or playlist page, or the Library's Albums or Playlists
  tab, can't load, it serves the copy that "Download all" kept
  (`downloads-collections.json`, `LocalLibrary/KeptCollectionStore`), marked
  `KeptAt` / `IsOfflineCopy` so the page says so.
- Which id plays: a row's `TrackInfo.SongId` (YTM's credits link) names the
  album audio track. Album pages play the `SongId` when a row has one and fall
  back to the `VideoId` if it doesn't resolve; every other surface plays the
  video it lists. Lyrics, downloads and the now-playing marker follow the id that
  plays. `Core/Models/AlbumAudio` swaps the ids and `PlaybackCoordinator`
  falls back to the listed video. A download plays under its YouTube id; the
  `local:<n>` id of its entry in the local index stays inside LocalLibrary.
  Builds before downloads were in the index kept them in `downloads.json`: the
  first start takes its records in once and leaves the file as it was.
- Local library: the watched folders are a setting (`AppSettings.WatchedFolders`,
  per profile like every setting). `LocalLibrary/LocalFileIndex` scans them at
  startup, when a folder is added, and on Rescan. While the app runs,
  `LocalLibrary/LocalFolderWatcher` watches them (the outermost ones only:
  on Linux each costs one of few inotify instances) and scans a folder again
  once it has been quiet for 2 s; the rules, which events count and what an
  error means, are `Core/Local/LocalWatch`. The app's own folders never
  count, or its log writes would start a scan after each scan. A scan of
  some folders leaves the others, and their unavailable state, as they were,
  and one that stops a running scan takes on its folders. A watcher that
  fails stops, and Settings says the folder isn't watched until a later scan
  arms it again.
  The rules are in Core (`Core/Local/LocalScan`): a file is read again only when
  its size or modified time changed; its `local:<n>` id stays with its path and
  is never given again; a file that is gone stays in the index as missing; a
  watched folder that can't be listed (an unplugged drive) leaves its files as
  they were, and so does one that lists no audio file while the index has
  files present under it (a Linux mount whose drive is down lists empty);
  files of a folder no longer watched stay in the index, unlisted. The
  index's `Files()` are the watched folders' files only, never a download's
  entry, even one stored in a watched folder; the downloads come from the
  store. yt-dlp's `purl` and `comment` URLs are never read as ids.
  The reader detects the format from the content after any ID3v2 tag, never the
  extension, and reads stream info only when the open gives no length. Its tests
  need the ffmpeg shared libraries (`RAMBUTAN_FFMPEG_LIBS`, else the app's tools
  folder on Windows or the system's on Linux) and skip without them, as on CI.
  A local track is `Core/Local/LocalTracks.ToTrack` under its `local:<n>` id.
  `LocalFirstSource` sits outermost on `IStreamSource`: a local id plays its
  file and never reaches the streams, even on a fault retry; a file that is
  gone throws `LocalFileMissingException`, and the queue marks it. Playback and
  scans wait only for ffmpeg (`SidecarBootstrapper.AudioReady`), not yt-dlp,
  so they work offline on a first start. ReplayGain's track gain becomes
  YouTube's loudness (`LocalTracks.LoudnessDb`). An embedded cover always
  wins; a track without one takes its folder's picture (`cover`, `folder`,
  `front` or `AlbumArt*`, hidden ones too: `Core/Local/LocalFolderCovers`),
  copied into the cover cache, and a changed picture updates it without
  reading the track again. Covers come by id through
  `Services/KeptCovers`, never as a URL in the track, so no file path reaches
  Discord or `queue.json`; when the index changes, the player bar, the queue
  rows and the media session read the playing file's cover again
  (`IMediaSessionService.UpdateArtwork`). The YouTube-only actions (radio, like, library,
  YouTube Music playlists, download, share) are off for such a track
  (`TrackActionsViewModel.IsOnYouTube`), and autoplay stops with a notice,
  unless the track has a YouTube Music match. Its menu has its own Save to a
  local playlist, apart from the match group's Save to playlist, which saves
  the song. The playlist picker has two groups, YouTube Music and On this
  computer, each with its own New playlist; a local file sees only the
  second, and the first says why it is empty (signed out, failed to load)
  without hiding the second. A local file's row keeps its index entry's
  tags and path, never what its match filled in.
  Matching is an outbound integration, off by default
  (`AppSettings.MatchLocalOnYouTubeMusic`): `Core/Local/LocalMatcher` searches
  a file's title and artist tags (never its file name; none without a title
  tag) through the stations' signed-out `InnerTubeClient`, when it plays, when
  its menu opens and when autoplay needs its radio, never the whole library.
  It picks with `TrackMatcher` without the last resort, so another version
  never matches. `App/Services/YouTubeMatches` keeps the answers by local id
  and tag key (`local-matches.json`, versioned, dropped on a new
  `TrackMatcher.RulesVersion`). A match drives the menu's YouTube Music group
  (a line naming the song or saying why there is none, then Start a mix, Like
  and Save to playlist acting on the song), autoplay's radio
  (`PlaybackCoordinator.RadioSeedFor`, which leaves the matched song out of
  what follows), and what the tags lack as shown, never written: the artist and
  album names in the player bar, Now Playing and the media session
  (`YouTubeMatches.Fill`, without the song's links) and, for a file with no
  cover of its own or its folder's, the song's cover, kept in
  `local-match-covers` and found through `KeptCovers`; a kept cover stays only
  while a current match of a file without a cover of its own uses it (a
  missing file's too). The queue keeps the file's own track, so turning
  matching off takes all of it back, and deletes the kept covers; the saved
  matches stay.
  A file whose tags carry `YOUTUBE_VIDEO_ID` has that song as its match
  whatever the setting, and is never searched: its download's track while
  that exists, else one made from the tags (`YouTubeMatches.Tagged`).
  Library has two sources, YouTube Music and On this computer
  (`LocalLibraryViewModel`), signed out too. There is no Downloads page: On
  this computer has the source filters All, Folders, Downloads and Playlists
  (`Core/Local/LocalListing`), and the jobs running or failed above them
  (`DownloadsViewModel`, one for the app's lifetime). All is the folders'
  files and the present downloads in library order, a download sorting by
  its track, and leaves out a file whose `YOUTUBE_VIDEO_ID` (an export) names
  a present download; Folders is the files, exports too; Downloads is every
  download, newest first, a missing one dimmed with Download again, and only
  that filter shows the space used and Export. A download row has Remove
  under each filter; a folder file has none. With no watched folder,
  All (when nothing else lists) and Folders offer Settings. Playlists lists
  the local playlists (`Core/Playlists/LocalPlaylistLibrary`), the one changed
  last first, with New playlist; it needs no folder. A local playlist opens as
  its own page (`LocalPlaylistPageViewModel`), never through `ICatalog`, and
  edits as the account's own YouTube Music playlist does. Each time it shows,
  its rows are found again (`LocalPlaylists.ResolveAll`: by id, then path, then
  one file with the same tags) and what was found is kept; a file not found is
  dimmed, named missing, and left out of what plays. While it shows, it
  follows the playlists' file and the scans. A read-only file (a newer
  build's, or unreadable and left in place) offers no edits and says why.
  A YouTube Music playlist's card menu and page copy it to a new local
  playlist (`CollectionActionsViewModel.CopyToLocalAsync`): every page of it,
  duplicates kept, under a name asked for; the copy never changes it.
  An M3U file imports as a new local playlist named after it, and a local
  playlist exports as an `.m3u8` (`Core/Playlists/M3u`,
  `LocalLibrary/M3uPlaylistFiles`). Import keeps the entries' order and
  duplicates, skips URLs (not `file:` ones) and files that aren't playable
  audio, and reads a plain `.m3u` as an `.lrc` is read. A path on another
  computer (a UNC path, which Windows contacts with the user's credentials)
  is never looked for, only counted, unless it is under a watched folder or
  on the playlist file's own share (`M3u.MayLookFor`). A path that isn't
  there gets an index entry that is never seen (`LocalFile.IsNeverSeen`):
  unlisted, kept only while a playlist holds it, and read under its id by
  the scan or open that finds the file. Export writes paths relative to the
  playlist file's folder where they can be (same drive), the files where
  they are now, and leaves out YouTube Music songs, counted in the toast.
  A file opened (Ctrl+O) or dropped on the window (`Services/LocalFileOpener`,
  `LocalFileIndex.OpenAsync`) plays a download's file as its download's
  track, and otherwise keeps the id the index has for its path, else
  gets a new `local:<n>`; one outside the watched folders is kept as opened
  (`LocalFile.IsOpened`), never listed, and forgotten at the next start when
  neither the queue nor a local playlist holds it (`ForgetOpened`). A drop on the queue pane adds
  to its end; elsewhere the files play after the current track
  (`PlaybackCoordinator.PlayAfterCurrentAsync`); the queue is never replaced.
  Its lyrics cache file is `local.<n>.json`; its own lyrics (below, under
  Lyrics) come before it. Reading opened files for longer than
  `LocalFileOpener.ShowAfter` shows on the status strip, with the number of
  files once they are listed, until the last open ends. Search's All tab puts the
  index's matches (`Core/Local/LocalSearch`) on a shelf above YouTube Music's
  results, at most `SearchPageViewModel.LocalKept` rows, since that list
  doesn't virtualize; the shelf stays when YouTube Music can't be reached.
- Ids sent to YouTube: InnerTube's track calls (radio, mix, rating, playlist
  edits) and the stream resolver refuse any id that isn't YouTube-shaped
  (`Core/Models/YouTubeIds`, `NotAYouTubeTrackException`) before any request,
  so a track from elsewhere never reaches YouTube Music. Copy link and MPRIS's
  `xesam:url` go through `Core/Links/ShareLinks.ForTrack`, which has no link
  for such an id; MPRIS gives a local file's `file://` URL instead.
- Last.fm stations on Home, and artists' stations from their pages:
  `Integrations/LastFm/LastFmStationClient` reads the web player's
  undocumented station endpoint (`user/<name>/…`, `music/<artist>/+similar`;
  its tag stations sit behind a JavaScript challenge, so there are none);
  `Core/Stations/TrackMatcher`
  matches each track to a YTM song (tested against recorded tracks in
  `tests/Rambutan.Core.Tests/Fixtures/Stations`); `App/Services/HomeStations`
  wires it up. The matching searches go through a signed-out `InnerTubeClient`
  of their own, never the account's, so they stay out of its search history.
  Bump `TrackMatcher.RulesVersion` when a rule change could change a pick; it
  invalidates the saved matches (`App/Services/StationStores`).
  ListenBrainz gives an artist's station too, beside Last.fm's on the artist
  page and its card menu: `Integrations/ListenBrainz/ListenBrainzRadioClient`
  asks LB Radio (`artist:(…)`, easy mode) with a token of the stations' own
  (`App/Services/ListenBrainzStationsAccount`, `ListenBrainzTokenVault.ForStations`),
  apart from the scrobbling connection, whose server may be another one; this
  token goes only to api.listenbrainz.org, and connecting it is the opt-in. A
  prompt by name fails for a name MusicBrainz finds ambiguous, so the artist is
  first looked up by up to three of its song titles to get its MusicBrainz id
  (`Core/Stations/StationArtist` checks the lookup's credit is the artist).
  The playlists ListenBrainz makes for that account (Daily Jams, Weekly Jams,
  Weekly Exploration) show on Home after Last.fm's stations, behind a setting
  of their own (`AppSettings.ListenBrainzCreatedForOnHome`, off, usable only
  while the stations' token is connected). They are asked for by the
  account's user name, without the token. Home shows the newest of each kind
  that hasn't expired (`Core/Stations/CreatedFor`; ListenBrainz keeps listing
  weeks it stopped making), and no shelf for a kind without one. The list is
  fetched again when older than `HomeStations.Freshness`; a playlist's tracks
  never change, so they load once and are kept with the list in
  `listenbrainz-stations.json` (`App/Services/CreatedForStore`, versioned).
- Spotify import: Library's Import from Spotify, always in its header's More
  menu (`ActionRow.InMenu`; `SpotifyImportViewModel`,
  one for the app's lifetime) reads Spotify's data export (the zip or its
  JSON files, `Core/Import/SpotifyExport`) or a CSV of songs (`TrackCsv`),
  or public playlists' and albums' share links (`Core/Import/SpotifyLinks`,
  read by `Integrations/Spotify/SpotifyLinkReader`). A link is an outbound
  integration: nothing is sent until Read links, and the page says what is
  sent. The reader takes the embed page (`open.spotify.com/embed/…`, at
  most 100 songs, and an anonymous key), then the rest of a playlist from
  the web player's `pathfinder` API with that key; both are undocumented,
  and when the rest fails the list keeps its first songs and says it may be
  longer. It never follows a short link (`spotify.link`). Spotify is asked
  only by the user's Read links and by the fixture recorder's `spotify` and
  `spotify-live-diff`, run from the maintainer's machine, never by CI.
  It searches each distinct song's title and first artist through the
  stations' signed-out `InnerTubeClient`, one at a time
  (`Core/Import/ImportMatcher`: `TrackMatcher` without the last resort; the
  answers in `import-matches.json`, the stations' format), and matching
  sends nothing to Spotify. The user reviews the picks (`ImportReview`: another song,
  left out), and only the Import button creates anything: private YouTube
  Music playlists when signed in, else local ones. Duplicates are kept
  (`AddToPlaylistAsync`'s `keepDuplicates`, `LocalPlaylistLibrary.Append`),
  and a list longer than `ImportPlan.YouTubeMusicCap` becomes "Name (2)", ….
  `spotify-imports.json` (versioned) keeps what each import made and every
  row it read, so importing the same list to the same place again adds only
  the rows new since (`ImportPlan.NewSince`) to the last playlist it made;
  a link's list is that list by its link (`ImportRecord.Source`), else the
  list of the same kind and name (so the data export's playlist and its link
  stay one playlist; two links never match), and the page offers the links
  imported before to read again. On YouTube Music the
  same place is the same account: a record keeps the account's channel id
  (`SessionInfo.AccountId`, the account menu's "Your channel" link), and
  another account, or one without a channel, makes its own playlists.
  A list that stops partway is recorded as far as it got (each batch counts
  as it lands, `ImportPlan.Covered`), so the next import adds the rest and
  nothing twice. The page says the feature is experimental.
- `rambutan://` links: the grammar is `Core/Links/DeepLinkParser`, acting on a
  link is `ViewModels/DeepLinkHandler`, and the Windows registration (HKCU,
  from Velopack's install, update and uninstall hooks only) is
  `Integrations/DeepLinkRegistration`; on Linux the AppImage registers itself at
  startup with a hidden desktop file (`Integrations/Linux/LinuxDeepLinkRegistration`).
  A web page can fire a link, so a link
  only reads and navigates: it never deletes, signs out, changes a setting,
  writes the search history or replaces the queue.
- Sidecars: a download is checked before it is extracted or run
  (`Streams/VerifiedDownload`). ffmpeg, whose libraries load into the process,
  is one dated BtbN build with its SHA-256 in source (`FfmpegManager.Asset`),
  never `latest`; BtbN keeps a month's last build for two years, so pin one of
  those and change the release, the build and both hashes together. yt-dlp
  (`YtDlpManager`) is the unpacked build, which starts about a second sooner on
  Windows than the single file but can't update itself. So each start looks for
  a newer release in the background, checks its zip against that release's
  `SHA2-256SUMS`, tries that it starts, and puts it in a folder of its own under
  `ytdlp/`, which the next run uses; the older ones go at a later start. Deno, the JavaScript runtime yt-dlp solves
  YouTube's challenges with, is one pinned release with its hashes in source
  (`DenoManager.Asset`), installed in the background; nothing waits for it, and
  without it yt-dlp runs as it does for a play.
- Which way yt-dlp resolves (`StreamResolver`): without a runtime it is fast, but
  googlevideo cuts some URLs off after their first megabyte; with Deno it is
  slower and the URL answers 403 until yt-dlp's `available_at`, which the
  resolver waits for before it returns. So a play goes without Deno first and
  resolves again with it (`bypassCache`; when that URL is over 4 s away, one more
  run without Deno goes on beside the wait, and the first URL that is served
  whole plays), and the next track uses it from the
  start (`IStreamSource.ResolveNextAsync`, which every decorator passes on). A
  download does too, and resolves once more when its URL stops before the end.
  Without Deno the run passes `--no-js-runtimes`, or yt-dlp would take one from
  the PATH.
- Updates: `Integrations/UpdateService` (Velopack). A check only downloads;
  nothing starts Velopack's updater while the app runs, since `Update.exe`
  kills the app 60 s after it starts. It starts last in `Program.Main`, once
  everything is saved, at most once per process, and the app stays closed;
  Restart now (the status strip, Settings) ends the run through the normal
  shutdown first. Velopack's apply on startup is off (a second launch runs it
  before the single-instance check). The updater closes every process running
  from the install, so while another instance runs (another profile or data
  folder) no install starts on quit, and Restart now asks first
  (`Services/UpdateRestart`). The status strip says an update is ready.
- Logo: `Assets/rambutan.ico` is generated by `tools/logo/logo.py` (Pillow), which
  also writes SVG copies. Change the script, not the icon.

`web/remote` and `web/overlay` are Svelte 5 + Vite projects whose builds embed
into LocalApi. Web exists only because their clients are phones and OBS. CI
doesn't run npm, so the built output under `LocalApi/wwwroot` is committed: a
change under `web/` comes with its `npm run build` output (`git add -A` on the
folder, so replaced hashed files go too). Browser baselines: the remote keeps
Vite's default (Chrome 111, Safari 16.4); the overlay targets Chrome 103
for OBS 30's browser source.

**Tests:** xunit v3, one project per library,
plus `tests/Rambutan.App.Tests` for view-model logic and custom controls (controls run
under `Avalonia.Headless`; see `HeadlessSession.cs`). xunit v3 runs on
Microsoft.Testing.Platform; `global.json` opts `dotnet test` into that mode,
because the .NET 10 SDK refuses the old VSTest mode for these projects.
CI runs them with `--hangdump --hangdump-timeout 5m`: a test host that sees
no test finish for 5 minutes writes a dump and a log naming the running tests,
which CI uploads when the step fails (add the same options locally to catch a
hang). The HangDump package (`tests/Directory.Build.props`) keeps the version
of the Microsoft.Testing.Platform that xunit.v3 brings.
`LiveAudiobookServerTests` runs the audiobook clients against a real test server
(its summary names the variables) and skips without one, as on CI; run it on both
kinds after a change to a client or the sync.
InnerTube fixtures are real recorded responses under `tests/Rambutan.InnerTube.Tests/Fixtures`
(`*.synthetic.json` are hand-authored where the surface needs auth; replace them with recorded, scrubbed captures when possible). Scrub
personal data before committing any fixture.

**Comments** say only what the code can't: why (YouTube Music's behaviour, a
race, a platform quirk, a maintainer's decision, a format's rules) and the
contract (null when, throws when, which thread). Don't restate a member's name
or the line below it, and don't cite issue numbers or planning ids.

## Hard constraints

When two of these conflict, the one higher in the list wins.

- **Native or nothing.** If an element can't be built well in Avalonia, redesign
  the element; don't embed web content.
- **In-process by default.** HTTP only where the client is another device (phone
  remote, OBS overlay). The audio engine reads googlevideo URLs directly, with no
  localhost proxy. LocalApi binds localhost by default and the LAN only while the
  remote is on; pairing is always tokenized.
- **Own the breakage.** InnerTube churn is caught by recorded-fixture tests and
  the weekly live-diff; yt-dlp (auto-updated) is the *only* component that
  touches stream extraction.
- **NativeAOT.** Release publishes with `PublishAot`; every
  library builds with `IsAotCompatible` analyzers (Directory.Build.props), and CI
  runs an AOT publish on both platforms. So: source-generated `System.Text.Json`
  only, no reflection-based serializers or runtime codegen, and **vet every new
  NuGet package for trim/AOT safety before adding it**. Say how you vetted it
  (AOT publish with no new warnings, at minimum).
- **License:** GPL-3.0-or-later. Every component that ships in the build (NuGet
  packages and their native libraries, fonts, the Svelte runtime) has its notice
  in `THIRD-PARTY-NOTICES.md` or under `licenses/`, and both ship beside the
  executable. A new or updated shipped dependency updates them in the same change.
- **No webview, ever.** No WebView2/CEF/Photino.
- **Own formats, versioned from day one:** anything a user invests effort in
  (settings, overlay configs, custom lyrics, caches with a schema) is versioned
  JSON from the first commit that writes it. i18n stays flat key→string JSON, not
  `.resx`, and every user-visible string must go through it.
- **Version:** single source of truth is `<Version>` in `Directory.Build.props`;
  the release workflow refuses a `v*` tag that doesn't match it. Never hardcode a
  version string.
- **Honest degradation:** every feature state has a visual. No blank panes,
  silent no-ops, or spinners that outlive their request. Errors are non-modal,
  dismissible, and expire when no longer true.
- **Outbound integrations** (Discord, Last.fm, anything that sends data off the
  machine) are off by default, and their settings say exactly what is sent. Lyrics
  lookups count: showing the lyrics pane and looking lyrics up online are two
  settings, and lookups are off by default. When Last.fm ends the connection
  itself, plays are still recorded locally and sent on reconnect; only the
  user's own Disconnect discards them.
- **Word-level lyrics** come only from the user's own enhanced LRC and from
  LRCLIB's word-synced records. Everything else is line-level, and the app says so.
- **Export is opt-in:** writing downloads out as ordinary files sits behind a
  setting that is off by default.
- **Linux is supported** beside Windows, not "experimental". Where no keyring is
  running, the Linux sign-in screen and the release notes say that cookies are
  stored unencrypted.
- **No telemetry** without an opt-in. Crash data never leaves the machine on its
  own: the app keeps a local crash file, and the user chooses to report it as a
  GitHub issue. The file is `crash.json` in the profile's folder
  (`App/Services/CrashFile`, scrubbed by `Core/Diagnostics/CrashReport`); the
  status strip offers it on the next start.
- **Accessibility:** Enter confirms a dialog, one that can't be undone included,
  and Esc cancels it. Everything must be keyboard-navigable, every control must
  have a screen-reader name, and reduced motion is honoured (no karaoke sweep,
  visualizer or decorative animation; line sync stays).
