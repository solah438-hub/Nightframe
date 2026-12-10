<p align="center">
  <img src="Assets/Nightframe.png" width="78" alt="Nightframe icon">
</p>

<h1 align="center">Nightframe</h1>

<p align="center">A Windows movie and TV catalog with a personal library and a built-in player.</p>

<p align="center">
  <a href="https://github.com/solah438-hub/Nightframe/releases/latest/download/Nightframe-Setup-x64.exe"><strong>Download Nightframe Setup for Windows x64</strong></a>
  ·
  <a href="https://github.com/solah438-hub/Nightframe/releases">Release notes</a>
</p>

![Nightframe coastline artwork](Assets/Arrival.png)

## Install

Nightframe requires Windows 10 version 1809 or newer, or Windows 11, on x64, an internet connection, a [TMDB account](https://www.themoviedb.org/signup), and [Microsoft Edge WebView2 Evergreen](https://developer.microsoft.com/microsoft-edge/webview2/). Setup includes the .NET and Windows App SDK runtimes and installs for your Windows account.

1. Create a TMDB account and verify your email.
2. Sign in and open [TMDB account settings → API](https://www.themoviedb.org/settings/api). Under **Request an API Key**, request **Developer** access for personal, non-commercial use and complete the form. See [TMDB’s getting started guide](https://developer.themoviedb.org/docs/getting-started).
3. Copy **API Key (v3 auth)** or **API Read Access Token** from the API page.
4. Run setup, paste the credential in the masked field, and choose **Verify and continue**. The **TMDB key guide** button opens these instructions in a separate window.
5. Choose an install folder and optional shortcuts. Setup saves the verified credential in Windows Credential Manager. In Nightframe, **Settings → TMDB and cache** shows the saved value in the masked field and lets you replace it.

## Features

| Area | What you can do |
| --- | --- |
| **Browse** | Explore Home, Series, Films, and New & Popular. Home has a rotating hero that crossfades between titles. Open any shelf as an animated full page. Films and Series offer top-rated, action, sci-fi, Korean, Japanese, Chinese, British, period, crime, and anime shelves, plus binge-worthy TV where applicable. Set shelf visibility in Settings. |
| **Search** | Open animated, full-window search with a collection grid or search TMDB movies and series. Filter title results by format, genre, release year, and rating. Select a featured franchise or search for Marvel, MCU, DC, DCU, or DCEU to open theatrical release-order guides. |
| **Title details** | View TMDB posters, banners, synopsis, cast, ratings, and related films in release order. Choose a series season and switch its episodes between list and grid. Open a trailer in the title banner or enable optional muted previews. |
| **My Nightframe** | Save titles to My List. Continue Watching and Watch History remember playback positions across restarts. Start over, mark titles watched, or remove history entries. Jump to the next available episode or season. |
| **Trakt** | Connect with Trakt device sign-in, review the proposed changes, and merge My List and watched history both ways. Nightframe keeps newer in-progress checkpoints and leaves deletions and seek positions local. |
| **Player** | Watch in WebView2 with Vidora, VidSrc, and VidRift. Choose a provider and remember that choice per title. Provider failover seeks to a saved position only when the episode or film, measured runtime, and direct media asset match. Provider availability and embedded controls vary by title. |
| **Personal media** | Open local video files, or sign into Jellyfin to search and play its movie and episode libraries. Personal media uses Windows playback, with seek previews from local video frames or Jellyfin trickplay images. |
| **Skip markers** | Show Skip Intro and Skip Credits when a marker from SkipDB or TheIntroDB matches the measured duration. Choose either source, use both in Auto, or turn markers off. Playback diagnostics show the source and match information. |
| **Personal skip markers** | Use the media segments provided by Jellyfin. For local files, analyze named chapters and possible credits transitions, or compare two episodes for a recurring intro. Review suggestions before saving them for that file. |
| **Captions and replay** | Load an SRT or WebVTT file, adjust timing in 250 ms steps, and save the subtitle preference for that title. Replay the last ten seconds with temporary captions when a track is available. |
| **Subtitle alignment** | Automatically align a subtitle for a local video using ffsubsync and FFmpeg. Choose whether to use the aligned copy after analysis. |
| **Playback extras** | Show cast on pause, compare measured versions in Editions, navigate stream chapters or local WebVTT chapters, and see chapter thumbnails when available. Use the player-only fullscreen view, the always-on-top mini player, or keyboard shortcuts. |
| **Interface and cache** | Custom title bar and splash screen, rounded header search, artwork placeholders, skeleton loading, and Lucide icons with one-shot hover animations. Settings has a sidebar and a wider details pane. Loaded shelves keep their scroll positions until the catalog and artwork cache refreshes every 24 hours. Use **Reload Cache** to refresh it manually. |
| **Context menus** | Right-click title cards for details, playback and library actions. Watch History adds watched status and removal. Search, text fields, Settings, playback, trailers and browsing surfaces present their own actions. |
| **Setup and updates** | Themed per-user setup with TMDB verification, optional shortcuts, and uninstall support. Nightframe automatically checks GitHub once every 24 hours, even across restarts. Check immediately from **Settings → Nightframe updates**. When you choose **Download and install**, it checks the download’s SHA-256 digest, saves your watch position, closes, applies the update in the themed updater, and reopens. |

**Player shortcuts** · Space play/pause · ←/→ seek 10 seconds · R replay with captions · F fullscreen · M mini player · C subtitles

## Set up integrations

To connect Jellyfin, open **Settings → Personal media**, add the server’s base URL and sign in. The **Personal media** tab has a local file picker and a Jellyfin browser. Direct playback uses codecs available on Windows. Jellyfin needs trickplay images or media segments generated on its server to provide those features.

Local video thumbnails are built in. Subtitle alignment needs [ffsubsync](https://ffsubsync.readthedocs.io/en/latest/installation.html) plus [FFmpeg and ffprobe](https://ffmpeg.org/download.html#build-windows). Local marker analysis uses FFmpeg and reads named chapters when ffprobe is available. Use tools already on PATH or select their executables in **Settings → Personal media**.

For Trakt, create a [personal API application](https://trakt.tv/oauth/applications). Enter its client ID and client secret in **Settings → Trakt**, authorize the device code in your browser, and choose **Review sync**. Nightframe saves the authorization in Windows Credential Manager.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and open PowerShell 7 on Windows. Run these from the checkout.

```powershell
./run.ps1
./installer/Build.ps1
```

The build accepts a project-local SDK at `.tools/dotnet` or the SDK on PATH. Setup is written to `artifacts/Nightframe-Setup-x64.exe`. A development build can also use `TMDB_API_KEY` or `TMDB_READ_TOKEN` from its process environment.

To publish an update, bump `Version` in `Streamer.csproj` and push to `main`. The release workflow builds and uploads the setup asset before it publishes the matching stable `vMAJOR.MINOR.PATCH` release. You can also run the workflow manually from the Actions tab.

This product uses the TMDB API but is not endorsed or certified by TMDB. Catalog information and artwork come from [The Movie Database](https://www.themoviedb.org/). Playback comes from external providers. Use sources you have permission to stream.

Nightframe uses [Lucide icons](https://lucide.dev/license) with WinUI motion adapted from [Animate UI](https://animate-ui.com/docs/icons/lucide-icons). See [feature research](docs/feature-research.md) for potential integrations. Run `./tools/CheckContrast.ps1` after changing theme colors. The release workflow checks text contrast, focus indicators, and button states.
