<h1 align="center">
  <img src="docs/readme/masthead.svg" width="1120" alt="Nightframe — movies and TV on Windows">
</h1>

<p align="center">
  <a href="https://github.com/solah438-hub/Nightframe/releases/latest/download/Nightframe-Setup-x64.exe"><img src="docs/readme/download.svg" width="242" height="48" alt="Download for Windows x64"></a>
  <a href="#install"><img src="docs/readme/setup-guide.svg" width="137" height="48" alt="Setup guide"></a>
  <a href="https://github.com/solah438-hub/Nightframe/releases"><img src="docs/readme/releases.svg" width="140" height="48" alt="Release notes"></a>
</p>

<p align="center">
  Nightframe is a WinUI 3 app for discovering films and series, keeping track of what you watch, and playing media from local files, Jellyfin, or supported web players.
</p>

## Inside Nightframe

<a href="docs/readme/catalog.jpg"><img src="docs/readme/catalog.jpg" width="1215" alt="Nightframe’s New &amp; Popular screen showing Trending this week and Now playing poster shelves"></a>

*New & Popular puts trending releases, now-playing films, and series on air in one place.*

| Explore collections | Open a title |
| --- | --- |
| [![Nightframe’s collection grid on the charcoal plaster background](docs/readme/collections.jpg)](docs/readme/collections.jpg) | [![Tantara’s poster and title overlapping the faded banner above the synopsis and episode controls](docs/readme/details.jpg)](docs/readme/details.jpg) |
| Launch a collection from Search to browse its films in order. | See the artwork and synopsis as the panel opens, then explore trailers, episodes, and related titles. |

## Features

### Discover and organize

- **Home and catalog** feature a rotating hero and horizontal, scrollable shelves. Open any shelf as a full page. Films and Series include configurable rows for top-rated titles, action, sci-fi, Korean, Japanese, Chinese, British, period, crime, anime, and binge-worthy TV where applicable.
- **Search and collections** cover TMDB films and series, with filters for format, genre, year, and rating. Browse franchise collections or open the Marvel and DC theatrical release guides.
- **Movie and series details** show posters, backdrops, synopsis, ratings, cast, trailers, and connected films in release order. Titles outside a collection show similar recommendations. Choose a season and switch episodes between list and grid.
- **My Nightframe** keeps My List, Continue Watching, and Watch History. Playback position survives restarts. Start over, mark a title watched, remove it from history, or continue to the next available episode.

### Play and personalize

- **Web playback** uses direct WebView2 embeds with VidRift as the default, plus Vidora, VidSrc, Videasy (WS), and VidAPI. Nightframe remembers your preferred provider per title. Automatic failover resumes only when the title or episode, measured runtime, and direct media asset match. Availability and controls depend on the provider.
- **Personal playback** opens local files and downloads, and streams movies or episodes from Jellyfin. Recent personal media shows saved viewing positions. Hover or drag on the seek bar to see a local video frame or a Jellyfin trickplay thumbnail above the seek point.
- **Playback tools** include fullscreen, an always-on-top mini player, a poster and synopsis on pause, edition comparison, chapter navigation and thumbnails where available, and playback diagnostics. Load WebVTT chapters for local playback.
- **Subtitles** support SRT and WebVTT, timing adjustments in 250 ms steps, saved per-title preferences, automatic alignment for supported local media, and a 10-second replay with temporary captions when a track is available.
- **Skip Intro and Skip Credits** use SkipDB or TheIntroDB when marker timing matches the measured duration. Personal media can use Jellyfin media segments, named local chapters, or locally detected intro and credit candidates you can review before saving.

**Player shortcuts** · Space play or pause · ← / → seek 10 seconds · R replay with captions · F fullscreen · M mini player · C subtitles

### Make it yours

- **Interface** includes themed WinUI controls, animated Lucide icons, artwork placeholders, and a category-based Settings page. Control shelf visibility, horizontal mouse-wheel scrolling, hero rotation, trailer previews, and other playback preferences.
- **Appearance** offers Nightframe Gold, Midnight Blue, and Oxblood. Choose a local image under **Settings → Appearance** to customize Home, Search, and title details, or restore the charcoal plaster texture.
- **Cache** keeps catalog snapshots and artwork across restarts. Home loads before the splash fades, then Series, Films, and New & Popular preload in the background. Right-click and choose **Refresh Page** to reload the current view, or use **Reload Cache** for the shared cache.
- **Updates** check GitHub every 24 hours and on demand. Downloads support pause, resume, and automatic retries. Nightframe verifies the setup’s SHA-256 digest, saves your playback position, closes for the themed updater, and reopens when setup finishes.

## Install

Nightframe requires Windows 10 version 1809 or later, or Windows 11, on x64, plus an internet connection and [Microsoft Edge WebView2 Evergreen](https://developer.microsoft.com/microsoft-edge/webview2/). The installer includes the .NET and Windows App SDK runtimes.

1. Create a [TMDB account](https://www.themoviedb.org/signup) and verify your email.
2. Open [TMDB account settings → API](https://www.themoviedb.org/settings/api), request Developer access for personal use, and copy the **API Key (v3 auth)** or **API Read Access Token**. See [TMDB’s getting started guide](https://developer.themoviedb.org/docs/getting-started).
3. Open [Nightframe Setup](https://github.com/solah438-hub/Nightframe/releases/latest/download/Nightframe-Setup-x64.exe), paste your credential into the masked field, and select **Verify and continue**. **TMDB key guide** opens the instructions inside setup.
4. Choose the install folder and shortcuts. Setup saves the verified credential in Windows Credential Manager. You can change it in **Settings → TMDB and cache**.

To check for an update before the next automatic check, go to **Settings → Nightframe updates**.

## Personal media setup

- **Jellyfin** · Go to **Settings → Personal media**, paste your Jellyfin URL, and sign in. Open **Jellyfin** beside **Personal media** in the navigation bar. The title bar search searches your server on that page. Turn on **Include Jellyfin in global search** in Media settings to see badged Jellyfin results alongside the TMDB catalog elsewhere. Movie posters open a details panel, and series posters open seasons and episodes. Nightframe caches Jellyfin catalog data and artwork across launches. For trickplay and media segments, generate those on your server.
- **Local files** · Select **Open video file** from **Personal media**. Playback uses the codecs available on Windows. Local scrub previews are built in.
- **Media tools** · Under **Settings → Personal media**, choose **Install or update all** or manage yt-dlp, FFmpeg with ffprobe, and ffsubsync individually. Nightframe installs tools per user, adds their folders to your user PATH, and checks for updates independently of app releases. Existing executable overrides take precedence.
- **Downloads** · Open **Personal media → Download from link**, choose a default folder on first use, and paste a video or playlist link from a supported source. Select individual playlist entries or edit the details for a single video. Follow progress, pause, resume, cancel, or retry in **Personal media**. Nightframe restores the queue on launch and resumes partial transfers when the source supports it. Finished downloads appear in your library with the source thumbnail when available. For a single video, you can choose an image or use **Match with TMDB** to preview and confirm a poster and backdrop.
- **Subtitle alignment and analysis** · Install [ffsubsync](https://ffsubsync.readthedocs.io/en/latest/installation.html) and [FFmpeg with ffprobe](https://ffmpeg.org/download.html#build-windows). Use tools already on PATH or select their executables under **Settings → Personal media**. Intro and credits analysis uses FFmpeg and reads named chapters when ffprobe is available.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and use PowerShell 7 on Windows. From the repository root, run either command.

```powershell
./run.ps1
./installer/Build.ps1
```

The scripts use a project-local SDK at `.tools/dotnet` or the SDK on PATH. The setup artifact is written to `artifacts/Nightframe-Setup-x64.exe`. Development builds can read `TMDB_API_KEY` or `TMDB_READ_TOKEN` from the process environment.

To publish an update, bump `Version` in `Streamer.csproj` and push to `main`. The [release workflow](.github/workflows/release.yml) checks contrast, builds setup, and uploads it before publishing the matching stable tag. See [feature research](docs/feature-research.md) for potential integrations.

## Credits

This product uses the TMDB API but is not endorsed or certified by TMDB. Catalog information and artwork come from [The Movie Database](https://www.themoviedb.org/). Use playback sources you have permission to stream.

Nightframe uses [Lucide icons](https://lucide.dev/license) with WinUI motion adapted from [Animate UI](https://animate-ui.com/docs/icons/lucide-icons).
