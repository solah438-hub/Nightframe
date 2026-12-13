using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record PlaybackMessage(string Type, string Track, double Duration, double Position,
        bool Advancing, string? Request, double Before, bool Success, string? Identity,
        bool Paused, bool Ended, bool Waiting, bool Failed, bool Seeking, string? Shortcut,
        int Width, int Height, bool CaptionAvailable, MediaChapter[]? Chapters, bool TemporaryCaptions);

    private static readonly JsonSerializerOptions PlaybackJson = new(JsonSerializerDefaults.Web);
    private SkipMarker[] markers = [];
    private string? markerTrack;
    private double playbackPosition;
    private long playbackDuration;
    private int markerLookup;
    private string? seekRequest;
    private MarkerSource? probeMarkerSource;
    private int probeStep;

    private void ResetMarkers()
    {
        markerLookup++;
        markers = [];
        markerTrack = null;
        playbackPosition = 0;
        playbackDuration = 0;
        seekRequest = null;
        probeStep = 0;
        UpdateSkipButton();
        UpdateSubtitleOverlay();
    }

    private async void SkipSourceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (playing is { } movie && markerTrack is not null && playbackAttempt is { } attempt)
            await LoadMarkersAsync(movie, attempt.Token);
    }

    private async Task LoadMarkersAsync(Movie movie, CancellationToken cancellation)
    {
        var lookup = ++markerLookup;
        var duration = playbackDuration;
        markers = [];
        UpdateSkipButton();
        try
        {
            var source = (MarkerSource)SkipSource.SelectedIndex;
            var found = probeMarkerSource is { } fixture
                ? LoadProbeMarkers(fixture, duration)
                : await SkipMarkers.LoadAsync(movie, source, duration, cancellation);
            if (lookup != markerLookup || cancellation.IsCancellationRequested) return;
            markers = found;
            markerDecision = source == MarkerSource.Off ? "Skip markers are off." :
                found.Length == 0 ? "No edition-matched intro or credits markers were returned." :
                string.Join(" · ", found.Select(marker => $"{marker.Kind} via {marker.Source}"));
            UpdateSkipButton();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private void ReceivePlaybackMessage(string json, Movie movie, int provider, CancellationToken cancellation)
    {
        PlaybackMessage? message;
        try { message = JsonSerializer.Deserialize<PlaybackMessage>(json, PlaybackJson); }
        catch (JsonException) { return; }
        if (message is null || string.IsNullOrEmpty(message.Track)) return;
        if (message.Type == "activity" && message.Track == markerTrack)
        {
            WakeFullscreenChrome();
            return;
        }
        if (message.Type == "chapters" && message.Track == markerTrack && message.Chapters is { } list)
        {
            chapters = list.Where(chapter => double.IsFinite(chapter.Start) && double.IsFinite(chapter.End) &&
                chapter.Start >= 0 && chapter.End > chapter.Start && chapter.End <= playbackDuration / 1000d + .5)
                .OrderBy(chapter => chapter.Start).Take(150).ToArray();
            LogProbe($"Chapter track exposed {chapters.Length} entries.");
            return;
        }
        if (message.Type == "fault" && message.Track == markerTrack)
        {
            _ = FailCurrentSourceAsync("Source playback failed.");
            return;
        }
        if (message.Type == "shortcut" && message.Track == markerTrack)
        {
            HandlePlayerShortcut(message.Shortcut);
            return;
        }
        if (message.Type == "seek")
        {
            if (message.Track == markerTrack && message.Request == seekRequest)
                ConfirmSeek(message);
            return;
        }
        if (message.Type != "clock" || !double.IsFinite(message.Duration) || message.Duration is <= 120 or > 21600 ||
            !double.IsFinite(message.Position) || message.Position < 0 || message.Position > message.Duration) return;
        var duration = (long)Math.Round(message.Duration * 1000);
        lastHeartbeat = DateTimeOffset.UtcNow;
        var mediaWasPaused = mediaPaused;
        var justPaused = confirmedPlaying && !mediaWasPaused && message.Paused && !message.Seeking;
        mediaPaused = message.Paused;
        mediaEnded = message.Ended;
        mediaSeeking = message.Seeking;
        if (message.Advancing) lastAdvance = lastHeartbeat;
        playbackIdentity = message.Identity;
        ObserveEdition(movie, provider, duration, message);
        var newCut = message.Track != markerTrack || Math.Abs(duration - playbackDuration) > 250;
        if (!confirmedPlaying && message.Advancing)
        {
            confirmedPlaying = true;
            PlayerStatus.Text = $"Playing via {ProviderNames[provider]}";
            LogProbe($"{ProviderNames[provider]} playback confirmed (media clock advanced)");
        }
        if (confirmedPlaying && message.Waiting && !message.Paused)
            PlayerStatus.Text = $"Buffering on {ProviderNames[provider]}…";
        else if (message.Advancing && PlayerStatus.Text.StartsWith("Buffering", StringComparison.Ordinal))
            PlayerStatus.Text = $"Playing via {ProviderNames[provider]}";
        playbackPosition = message.Position;
        if (newCut)
        {
            chapters = [];
            importedChapters = [];
            lastHeartbeatForResume = lastHeartbeat;
            markerTrack = message.Track;
            playbackDuration = duration;
            seekRequest = null;
            _ = LoadMarkersAsync(movie, cancellation);
        }
        UpdateSkipButton();
        UpdateSubtitleOverlay();
        UpdateFullscreenTime();
        if (justPaused || !message.Paused && mediaWasPaused) WakeFullscreenChrome();
        if (message.Ended)
        {
            if (PlayerStatus.Text != "Finished.")
            {
                PersistCurrentPosition();
                _ = ShowUpNextAsync(movie, cancellation);
            }
            PlayerStatus.Text = "Finished.";
        }
        else ApplyCheckpoint(movie, message, duration);
        if (justPaused && !message.Ended) PersistCurrentPosition();
        if (justPaused) _ = ShowPauseSynopsisAsync(movie, cancellation);
        if (!mediaPaused || mediaEnded)
        {
            if (pausedSynopsisOpen) HidePauseSynopsis();
            synopsisDismissed = false;
        }
        if (message.Advancing && seekRequest is null && resume is null && !protectSavedPosition &&
            diagnosticFile is null && CurrentCheckpoint() is { } checkpoint)
            RecordProgress(checkpoint);
        if (message.Failed) _ = FailCurrentSourceAsync("Source playback failed.");
        if (probeMarkerSource is not null && message.Advancing) AdvanceSkipProbe();
        AdvanceExtrasProbe(message);
    }

    private SkipMarker? ActiveMarker() => markers
        .Where(marker => marker.Covers(playbackPosition))
        .OrderBy(marker => marker.End)
        .FirstOrDefault();

    private void UpdateSkipButton()
    {
        var active = ActiveMarker();
        SkipSegment.Visibility = active is not null && seekRequest is null ? Visibility.Visible : Visibility.Collapsed;
        FullscreenSkip.Visibility = SkipSegment.Visibility;
        if (active is null) return;
        var label = active.Kind == MarkerKind.Intro ? "Skip Intro" : "Skip Credits";
        LucideMotion.SetButton(SkipSegment, "SkipForward", label);
        LucideMotion.SetButton(FullscreenSkip, "SkipForward", label);
        ToolTipService.SetToolTip(SkipSegment, active.Source switch
        {
            MarkerSource.Jellyfin => "Jellyfin media segments",
            MarkerSource.Local => "Local media analysis",
            MarkerSource.SkipDb => "SkipDB",
            _ => "TheIntroDB"
        });
    }

    private void SkipSegmentClicked(object sender, RoutedEventArgs args)
    {
        if (ActiveMarker() is { } marker) RequestSeek(marker.Start, marker.End);
    }

    private void RequestSeek(double start, double end, bool relative = false, string? identity = null)
    {
        if (nativePlayer is { } native && native.PlaybackSession.CanSeek)
        {
            native.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Clamp(end, 0, playbackDuration / 1000d));
            return;
        }
        if (player?.CoreWebView2 is not { } core || markerTrack is not { } track || seekRequest is not null) return;
        var request = Guid.NewGuid().ToString("N");
        seekRequest = request;
        UpdateSkipButton();
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "seek", track, request, duration = playbackDuration / 1000d, start, end, relative, identity
        }));
        _ = WaitForSeekAsync(request);
    }

    private async Task WaitForSeekAsync(string request)
    {
        await Task.Delay(12000);
        if (seekRequest != request) return;
        seekRequest = null;
        UpdateSkipButton();
        LogProbe("Skip seek did not return a confirmation.");
    }

    private void ConfirmSeek(PlaybackMessage message)
    {
        seekRequest = null;
        if (message.Success) playbackPosition = message.Position;
        UpdateSkipButton();
        UpdateSubtitleOverlay();
        LogProbe(FormattableString.Invariant(
            $"Seek {(message.Success ? "confirmed" : "failed")} at step {probeStep}: {message.Before:F2}s → {message.Position:F2}s."));
        if (probeMarkerSource is not null && message.Success && probeStep == 3)
        {
            probeStep = 4;
            LogProbe("Skip Intro and Skip Credits both confirmed.");
        }
    }

    // Opt-in diagnostics run the production parser and button handler against a live video.
    // Synthetic markers are never loaded by the regular launcher.
    private SkipMarker[] LoadProbeMarkers(MarkerSource source, long duration)
    {
        var json = source == MarkerSource.SkipDb
            ? $$"""
                {"segments":{"intro":{"match":"exact","adjusted":false,"start_ms":0,"end_ms":25000},
                             "outro":{"match":"exact","adjusted":false,"start_ms":{{duration - 25000}},"end_ms":{{duration - 3000}}},
                             "recap":{"match":"shifted"} } }
                """
            : $$"""
                {"type":"movie","group_duration_ms":{{duration}},
                 "intro":[{"start_ms":null,"end_ms":25000}],
                 "credits":[{"start_ms":{{duration - 25000}},"end_ms":null}]}
                """;
        using var fixture = JsonDocument.Parse(json);
        using var mismatch = JsonDocument.Parse(source == MarkerSource.SkipDb
            ? json.Replace("\"exact\"", "\"out-of-range\"", StringComparison.Ordinal)
            : json.Replace(duration.ToString(System.Globalization.CultureInfo.InvariantCulture),
                (duration + 15000).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        var rejected = SkipMarkers.Parse(source, mismatch.RootElement, duration).Length == 0;
        LogProbe($"{source} fixture duration {duration} ms. Other edition rejected: {rejected}.");
        return rejected ? SkipMarkers.Parse(source, fixture.RootElement, duration) : [];
    }

    private void AdvanceSkipProbe()
    {
        if (seekRequest is not null) return;
        if (probeStep == 0 && ActiveMarker()?.Kind == MarkerKind.Intro)
        {
            probeStep = 1;
            SkipSegmentClicked(SkipSegment, new RoutedEventArgs());
        }
        else if (probeStep == 1 && playbackPosition >= 24.5)
        {
            probeStep = 2;
            // Move the test position into the credits so the second button is available.
            RequestSeek(0, playbackDuration / 1000d - 20);
        }
        else if (probeStep == 2 && ActiveMarker()?.Kind == MarkerKind.Credits)
        {
            probeStep = 3;
            SkipSegmentClicked(SkipSegment, new RoutedEventArgs());
        }
    }
}
