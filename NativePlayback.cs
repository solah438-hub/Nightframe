using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace Nightframe;

public sealed partial class MainWindow
{
    private MediaPlayer? nativePlayer;
    private MediaSource? nativeSource;
    private DispatcherTimer? nativeTimer;
    private StorageFile? nativeFile;
    private JellyfinConnection? nativeServer;
    private JellyfinConnection.Item? serverItem;
    private string? nativeSession;
    private string? nativeMediaSourceId;
    private DateTimeOffset lastServerReport;
    private bool updatingTimeline;
    private Slider? draggedTimeline;
    private bool nativeReady;
    private bool nativeTranscoding;
    private Task serverReports = Task.CompletedTask;

    private async Task OpenNativePlayerAsync(Movie title, WatchProgress? progress, bool restart, bool transcode = false)
    {
        ClosePlayer();
        CloseDetails(preserveBack: true);
        CloseTrailer();
        playing = title;
        nativeTranscoding = transcode;
        var saved = restart ? null : progress ?? history.FirstOrDefault(entry => entry.Title.PlaybackKey == title.PlaybackKey);
        resume = saved is { Watched: false } ? saved : null;
        protectSavedPosition = false;
        retainedPosition = null;
        decision = "Opening a personal source.";
        markerDecision = null;
        mediaEnded = false;
        mediaPaused = true;
        var attempt = new CancellationTokenSource();
        var ct = attempt.Token;
        playbackAttempt = attempt;
        NowPlaying.Text = title.Title;
        NextEpisodeButton.Visibility = title.Personal?.ItemType == "Episode" ? Visibility.Visible : Visibility.Collapsed;
        SetNativeControls(true);
        HideCatalogForPlayback();
        PlayerView.Visibility = Visibility.Visible;
        RefreshWindowFrame();
        PlayerBack.Focus(FocusState.Programmatic);
        ShowPlaybackOpening(title, transcode ? "Requesting a Jellyfin compatibility stream…" :
            title.Personal?.Server is not null ? "Contacting Jellyfin…" : "Opening video…");
        UpdateNativePlayState(MediaPlaybackState.Opening);
        try
        {
            var media = title.Personal!;
            MediaSource source;
            if (media.File is { } filePath)
            {
                var file = await StorageFile.GetFileFromPathAsync(filePath);
                var properties = await file.GetBasicPropertiesAsync();
                if (ct.IsCancellationRequested) return;
                nativeFile = file;
                media = media with { Length = (long)properties.Size, Modified = properties.DateModified.UtcTicks };
                source = MediaSource.CreateFromStorageFile(file);
            }
            else
            {
                var server = Jellyfin();
                if (server is null || server.Url != media.Server) throw new InvalidOperationException();
                var item = await server.ItemAsync(media.Item, ct);
                if (ct.IsCancellationRequested) return;
                nativeServer = server;
                serverItem = item;
                nativeSession = Guid.NewGuid().ToString("N");
                lastServerReport = DateTimeOffset.UtcNow;
                var version = item.MediaSources?.FirstOrDefault();
                var sourceId = string.IsNullOrWhiteSpace(version?.Id) ? item.Id.ToString("N") : version.Id;
                nativeMediaSourceId = sourceId;
                media = media with { Source = sourceId + ":" + item.Etag, Length = version?.RunTimeTicks ?? item.RunTimeTicks ?? 0 };
                source = MediaSource.CreateFromUri(server.Stream(item.Id, sourceId, transcode ? nativeSession : null));
            }
            PlaybackOpeningText.Text = PlayerStatus.Text = transcode ? "Waiting for transcoded video…" : "Waiting for video…";
            nativeSource = source;
            playing = title with { Personal = media };
            var current = new MediaPlayer { AutoPlay = false };
            nativePlayer = current;
            var element = new MediaPlayerElement { AreTransportControlsEnabled = false };
            element.SetMediaPlayer(current);
            PlayerHost.Child = element;
            current.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (nativePlayer != current || ct.IsCancellationRequested) return;
                NativeOpened(current, ct, restart);
            });
            current.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (nativePlayer != current) return;
                mediaEnded = true;
                if (playbackDuration > 0) playbackPosition = playbackDuration / 1000d;
                PersistCurrentPosition();
                ReportServerPosition("Sessions/Playing/Progress");
                PlayerStatus.Text = "Finished.";
                _ = ShowUpNextAsync(title, ct);
            });
            current.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(async () =>
            {
                if (nativePlayer != current) return;
                if (nativeServer is not null && !transcode)
                {
                    await OpenNativePlayerAsync(title, SourceProgress(title) ?? progress, restart, transcode: true);
                    return;
                }
                HidePlaybackOpening();
                UpdateNativePlayState(MediaPlaybackState.None);
                PlayerStatus.Text = nativeServer is null
                    ? "Windows couldn’t play this file. Try a video encoded as H.264 with AAC audio."
                    : "Jellyfin could not provide a compatible stream.";
            });
            current.Source = source;
            _ = RestoreSubtitleAsync(playing);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or
            JsonException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) return;
            HidePlaybackOpening();
            UpdateNativePlayState(MediaPlaybackState.None);
            PlayerStatus.Text = title.Personal?.File is not null ? "This video file couldn’t be opened." :
                "This Jellyfin item couldn’t be opened. Check the connection in Media settings.";
        }
    }

    private void NativeOpened(MediaPlayer current, CancellationToken ct, bool restart)
    {
        if (nativeReady) return;
        var duration = current.PlaybackSession.NaturalDuration;
        playbackDuration = (long)duration.TotalMilliseconds;
        if (playbackDuration >= 1000 && current.PlaybackSession.CanSeek)
        {
            updatingTimeline = true;
            NativeTimeline.Maximum = FullscreenNativeTimeline.Maximum = duration.TotalSeconds;
            NativeTimeline.Value = FullscreenNativeTimeline.Value = 0;
            updatingTimeline = false;
        }
        markerTrack = "personal";
        nativeReady = true;
        playbackIdentity = playing?.Personal?.Identity;
        var saved = resume;
        resume = null;
        if (current.PlaybackSession.CanSeek && saved is not null && playing is { } movie &&
            CutMatches(saved, movie, playbackDuration, playbackIdentity) && saved.Position < duration.TotalSeconds - 1)
            current.PlaybackSession.Position = TimeSpan.FromSeconds(saved.Position);
        else if (!restart && saved is null && current.PlaybackSession.CanSeek &&
                 serverItem is { UserData: { Played: false, PlaybackPositionTicks: > 0 } data } &&
                 data.PlaybackPositionTicks < duration.Ticks - TimeSpan.TicksPerSecond)
            current.PlaybackSession.Position = TimeSpan.FromTicks(data.PlaybackPositionTicks);
        else if (saved is not null && !CutMatches(saved, playing!, playbackDuration, playbackIdentity))
            protectSavedPosition = true;
        playbackPosition = current.PlaybackSession.Position.TotalSeconds;
        decision = nativeServer is null ? "Playing a local file through Windows Media Foundation." :
            nativeTranscoding ? "Playing a Jellyfin compatibility stream (H.264 / AAC)." : "Playing a direct Jellyfin asset.";
        PlayerStatus.Text = decision;
        nativeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        nativeTimer.Tick += (_, _) => SampleNativePlayback();
        nativeTimer.Start();
        try { current.Play(); }
        catch (InvalidOperationException) { PlayerStatus.Text = "Playback couldn’t start. Select Play / pause to retry."; }
        ReportServerPosition("Sessions/Playing");
        if (nativeServer is not null) _ = LoadJellyfinMarkersAsync(ct);
        else RestoreLocalMarkers();
    }

    private void SampleNativePlayback()
    {
        if (nativePlayer is not { } current) return;
        var session = current.PlaybackSession;
        if (session.NaturalDuration > TimeSpan.Zero) playbackDuration = (long)session.NaturalDuration.TotalMilliseconds;
        if (!mediaEnded || session.PlaybackState == MediaPlaybackState.Playing)
            playbackPosition = session.Position.TotalSeconds;
        if (session.PlaybackState == MediaPlaybackState.Playing) mediaEnded = false;
        UpdateNativePlayState(session.PlaybackState);
        if (session.PlaybackState == MediaPlaybackState.Playing && playbackPosition > 0 ||
            session.PlaybackState == MediaPlaybackState.Paused)
            HidePlaybackOpening(animate: true);
        if (!mediaEnded && session.PlaybackState == MediaPlaybackState.Buffering)
            PlayerStatus.Text = "Buffering…";
        else if (!mediaEnded && PlayerStatus.Text == "Buffering…")
            PlayerStatus.Text = decision;
        var wasPaused = mediaPaused;
        mediaPaused = session.PlaybackState == MediaPlaybackState.Paused;
        if (draggedTimeline is null)
        {
            updatingTimeline = true;
            if (session.CanSeek && playbackDuration > 0)
            {
                NativeTimeline.Maximum = FullscreenNativeTimeline.Maximum = playbackDuration / 1000d;
                NativeTimeline.Value = FullscreenNativeTimeline.Value = Math.Clamp(playbackPosition, 0, NativeTimeline.Maximum);
            }
            NativeTimeline.IsEnabled = FullscreenNativeTimeline.IsEnabled = session.CanSeek;
            updatingTimeline = false;
        }
        UpdateSubtitleOverlay();
        UpdateSkipButton();
        UpdateFullscreenTime();
        NativeTime.Text = $"{PlaybackTime(playbackPosition)} / {PlaybackTime(playbackDuration / 1000d)}";
        if (mediaPaused != wasPaused)
        {
            WakeFullscreenChrome();
            if (mediaPaused)
            {
                PersistCurrentPosition();
                if (playing is { } title && playbackAttempt is { } attempt)
                    _ = ShowPauseSynopsisAsync(title, attempt.Token);
            }
            else
            {
                synopsisDismissed = false;
                HidePauseSynopsis();
            }
        }
        if (!mediaEnded && !protectSavedPosition && diagnosticFile is null && session.PlaybackState == MediaPlaybackState.Playing &&
            CurrentCheckpoint() is { } checkpoint) RecordProgress(checkpoint);
        if (!mediaEnded && !protectSavedPosition && (mediaPaused != wasPaused || DateTimeOffset.UtcNow - lastServerReport > TimeSpan.FromSeconds(10)))
            ReportServerPosition("Sessions/Playing/Progress");
    }

    private MediaPlaybackState? nativePlayState;

    private void UpdateNativePlayState(MediaPlaybackState state)
    {
        if (nativePlayState == state) return;
        nativePlayState = state;
        var playingNow = state == MediaPlaybackState.Playing;
        NativePlayPause.Content = LucideMotion.Create(playingNow ? "Pause" : "Play");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(NativePlayPause, playingNow ? "Pause" : "Play");
        NativePlayPause.IsEnabled = state is not (MediaPlaybackState.Opening or MediaPlaybackState.Buffering or MediaPlaybackState.None);
    }

    private void SetNativeControls(bool active)
    {
        NativeTimeline.Visibility = FullscreenNativeTimeline.Visibility =
            active ? Visibility.Visible : Visibility.Collapsed;
        if (!active) AutoAlignButton.Visibility = AnalyzeMarkersButton.Visibility = Visibility.Collapsed;
        ProviderRow.Visibility = SkipSource.Visibility =
            FullscreenProgress.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        NativePlayPause.Visibility = NativeTime.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        NativeTime.Text = "";
        nativePlayState = null;
    }

    private void CloseNativeSource()
    {
        if (nativeReady && !protectSavedPosition) ReportServerPosition("Sessions/Playing/Stopped");
        nativeTimer?.Stop();
        nativeTimer = null;
        nativeReady = false;
        draggedTimeline = null;
        if (nativePlayer is { } current)
        {
            if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            nativePlayer = null;
            PlayerHost.Child = null;
            current.Dispose();
        }
        nativeSource?.Dispose();
        nativeSource = null;
        nativeFile = null;
        nativeServer = null;
        nativeSession = null;
        nativeMediaSourceId = null;
        serverItem = null;
        ResetScrubbing();
        SetNativeControls(false);
    }

    private void NativeTimelineChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        if (nativeReady && !updatingTimeline && draggedTimeline is null) RequestSeek(0, args.NewValue, relative: true);
    }

    private void HookNativeTimeline(Slider timeline)
    {
        timeline.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(ScrubPointerMoved), true);
        timeline.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            if (!nativeReady || args.GetCurrentPoint(timeline).Properties.IsRightButtonPressed) return;
            draggedTimeline = timeline;
            ScrubPointerMoved(timeline, args);
        }), true);
        void Commit(object sender, PointerRoutedEventArgs args)
        {
            if (draggedTimeline != timeline) return;
            draggedTimeline = null;
            RequestSeek(0, timeline.Value, relative: true);
            var point = args.GetCurrentPoint(timeline).Position;
            if (point.X < 0 || point.X > timeline.ActualWidth || point.Y < 0 || point.Y > timeline.ActualHeight)
                HideScrubbing();
        }
        timeline.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Commit), true);
        timeline.PointerCaptureLost += Commit;
    }

    private async Task LoadJellyfinMarkersAsync(CancellationToken ct)
    {
        if (nativeServer is not { } server || serverItem is not { } item || playbackDuration <= 0) return;
        try
        {
            var found = await server.SegmentsAsync(item.Id, playbackDuration, ct);
            if (ct.IsCancellationRequested) return;
            markers = found;
            markerDecision = found.Length == 0 ? "This item has no Jellyfin intro or credits segments." : "Matched Jellyfin media segments.";
            UpdateSkipButton();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException)
        { markerDecision = "Jellyfin media segments are unavailable."; }
    }

    private void ReportServerPosition(string route)
    {
        if (nativeServer is not { } server || serverItem is not { } item || nativeSession is not { } session ||
            nativeMediaSourceId is not { } source) return;
        lastServerReport = DateTimeOffset.UtcNow;
        var position = TimeSpan.FromSeconds(Math.Max(0, playbackPosition)).Ticks;
        var paused = mediaPaused;
        var transcoding = nativeTranscoding;
        serverReports = SendAfterAsync(serverReports);
        async Task SendAfterAsync(Task previous)
        {
            await previous;
            try { await server.ReportAsync(route, item.Id, source, session, position, paused, CancellationToken.None, transcoding); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { }
        }
    }
}
