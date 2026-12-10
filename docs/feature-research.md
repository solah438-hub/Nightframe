# Nightframe feature research

## Best fit for the existing app

| Feature | What Nightframe could add | GitHub reference |
| --- | --- | --- |
| **Trakt library sync** | Connect a Trakt account and sync My List, watch history, and watched status. Match films and episodes by their external IDs. Use an explicit first-sync preview and deduplicate entries before merging. | [Trakt API](https://github.com/trakt/trakt-api) |
| **Personal media server** | Browse a Jellyfin library alongside the TMDB catalog, resume using server-side progress, and choose available versions and tracks. Keep library access credentials in Windows Credential Manager. | [Jellyfin C# SDK](https://github.com/jellyfin/jellyfin-sdk-csharp) |
| **Local playback** | Open an owned video file in Nightframe with chapter navigation, audio-track switching, and subtitle controls. WinUI embedding and native runtime packaging are the main integration work. | [LibVLCSharp](https://github.com/videolan/libvlcsharp) |
| **Automatic subtitle alignment** | Offer one-click sync for a local video and subtitle pair, with a preview and an option to save the aligned subtitle as a separate file. The existing manual offset still works when no accessible audio is available for analysis. | [FFsubsync](https://github.com/smacke/ffsubsync) |
| **Subtitle and chapter editing** | Preview and edit cues, import Matroska chapter XML and FFmpeg metadata, or export selected chapters as WebVTT. | [Subtitle Edit](https://github.com/SubtitleEdit/subtitleedit) |
| **Richer edition comparisons** | Compare local files by codec, frame rate, HDR, audio language, and chapter count. Keep the existing rule that automatic resume requires a confirmed match. | [MediaInfoLib](https://github.com/MediaArea/MediaInfoLib) |
| **Scrubbing previews** | Add timeline thumbnails between chapter boundaries using server-provided trickplay images. Fetch nearby thumbnails on demand and use Nightframe’s cache to limit repeat downloads. | [Jellyfin MPV Shim configuration](https://github.com/jellyfin/jellyfin-mpv-shim/blob/master/docs/configuration.md) |
| **Local intro and credits detection** | Use Jellyfin media segments generated from a personal library to show skip buttons even when the current online marker services have no matching timestamps. | [Intro Skipper](https://github.com/intro-skipper/intro-skipper) |
