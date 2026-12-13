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

<a href="docs/readme/top-rated-films.jpg"><img src="docs/readme/top-rated-films.jpg" width="1366" alt="Nightframe’s Top Rated Masterpieces category with a full-width poster grid and search in the title bar"></a>

*Open a shelf such as Top Rated Masterpieces to browse the full category. The poster grid adapts to the window width, with search in the title bar.*

| Explore collections | Open a title |
| --- | --- |
| [![Nightframe’s Marvel Cinematic Universe guide with numbered Phase One films in theatrical release order](docs/readme/marvel-release-order.jpg)](docs/readme/marvel-release-order.jpg) | [![The Naked Gun’s Jellyfin details panel with a poster, backdrop, synopsis, cast, and Play film button](docs/readme/jellyfin-movie-details.jpg)](docs/readme/jellyfin-movie-details.jpg) |
| Open a franchise from Search to browse its films in release order. | Open a Jellyfin movie to see its artwork, synopsis, and cast, then choose Play or Resume. |

| Browse Jellyfin | Search both libraries |
| --- | --- |
| [![Jellyfin’s movie library with themed Movies and Series buttons and server-only search in the title bar](docs/readme/jellyfin.jpg)](docs/readme/jellyfin.jpg) | [![Search results for Hercules with a Jellyfin badge on the server copy and TMDB results beside it](docs/readme/search.jpg)](docs/readme/search.jpg) |
| Switch between movies and series. Open a movie’s details or choose a season inside a series. | Enable **Include Jellyfin in global search** to see server matches alongside the TMDB catalog. |

## Features

### Discover and organize

- **Home and catalog** feature a rotating hero and horizontal, scrollable shelves. Open any shelf as a full page. Films and Series include configurable rows for top-rated titles, action, sci-fi, Korean, Japanese, Chinese, British, period, crime, anime, and binge-worthy TV where applicable.
- **Title bar search** covers TMDB films and series, with filters for format, genre, year, and rating. Browse franchise collections or open the Marvel and DC theatrical release guides. Matched movies use one poster with a Jellyfin badge and separate Stream and Jellyfin playback buttons. Global search can optionally include titles found only on your Jellyfin server.
- **Movie and series details** show posters, backdrops, synopses, ratings, and cast where available. TMDB titles include trailers and films in the same collection ordered by release. TMDB and Jellyfin details can show similar movie and series recommendations. Series open by season, with list and grid episode layouts.
- **My Nightframe** keeps My List, Continue Watching, and Watch History. Playback positions for catalog and personal media survive restarts. Start over, mark a title watched, remove it from history, or continue to the next available catalog episode.

### Play and personalize

- **Web playback** uses direct WebView2 embeds with VidRift as the default, plus Vidora, VidSrc, Videasy (WS), and VidAPI. Nightframe remembers your preferred provider per title. Automatic failover resumes only when the title or episode, measured runtime, and direct media asset match. Availability and controls depend on the provider.
- **Personal playback** opens local files and downloads, and streams movies or episodes from Jellyfin. Recent personal media shows saved viewing positions. Hover or drag on the seek bar to see a local video frame or a Jellyfin trickplay thumbnail above the seek point.
- **Playback tools** include fullscreen, an always-on-top mini player, a poster and synopsis on pause, edition comparison, chapter navigation and thumbnails where available, and playback diagnostics. Load WebVTT chapters for local playback.
- **Subtitles** support SRT and WebVTT, timing adjustments in 250 ms steps, saved per-title preferences, automatic alignment for supported local media, and a 10-second replay with temporary captions when a track is available.
- **Skip Intro and Skip Credits** use SkipDB or TheIntroDB when marker timing matches the measured duration. Personal media can use Jellyfin media segments, named local chapters, or locally detected intro and credit candidates you can review before saving.

**Player shortcuts** · Space play or pause · ← / → seek 10 seconds · R replay with captions · F fullscreen · M mini player · C subtitles

### Make it yours

- **Interface** includes a custom title bar with maximize and restore on double-click, responsive poster grids, animated Lucide icons, artwork placeholders, and category-based Settings. Control shelf visibility, horizontal mouse-wheel scrolling, hero rotation, trailer previews, and other playback preferences.
- **Appearance** offers Nightframe Gold, Midnight Blue, and Oxblood. Choose a local image under **Settings → Appearance** to customize Home, Search, and title details, or restore the charcoal plaster texture.
- **Cache** keeps TMDB catalog snapshots, Jellyfin library pages and episode metadata, and artwork across restarts. Home loads before the splash fades, then other catalog pages warm in the background. Right-click and choose **Refresh Page** to reload the current view, or use **Reload Cache** for the shared cache.
- **Updates** check GitHub every 24 hours and on demand. Downloads support pause, resume, and automatic retries. Nightframe verifies the setup’s SHA-256 digest, saves your playback position, closes for the themed updater, and reopens when setup finishes.

## Install

Nightframe requires Windows 10 version 1809 or later, or Windows 11, on x64, plus an internet connection and [Microsoft Edge WebView2 Evergreen](https://developer.microsoft.com/microsoft-edge/webview2/). The installer includes the .NET and Windows App SDK runtimes.

1. Create a [TMDB account](https://www.themoviedb.org/signup) and verify your email.
2. Open [TMDB account settings → API](https://www.themoviedb.org/settings/api), request Developer access for personal use, and copy the **API Key (v3 auth)** or **API Read Access Token**. See [TMDB’s getting started guide](https://developer.themoviedb.org/docs/getting-started).
3. Open [Nightframe Setup](https://github.com/solah438-hub/Nightframe/releases/latest/download/Nightframe-Setup-x64.exe), paste your credential into the masked field, and select **Verify and continue**. **TMDB key guide** opens the instructions inside setup.
4. Choose the install folder and shortcuts. Setup saves the verified credential in Windows Credential Manager. You can change it in **Settings → TMDB and cache**.

To check for an update before the next automatic check, go to **Settings → Updates**.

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
