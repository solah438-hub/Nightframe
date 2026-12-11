using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record PlaybackPreference(int? Provider, string? SubtitleFile, double Offset);
    private Dictionary<string, PlaybackPreference> preferences = [];
    private string PreferencesFile => Path.Combine(stateDirectory, "playback-preferences.json");
    private readonly HashSet<int> attemptedProviders = [];
    private string? playbackIdentity;
    private DateTimeOffset lastHeartbeat;
    private DateTimeOffset lastAdvance;
    private bool mediaPaused;
    private bool mediaEnded;
    private bool mediaSeeking;
    private bool protectSavedPosition;
    private bool switchingAutomatically;
    private double? retainedPosition;
    private string decision = "Waiting for playback information.";
    private string? markerDecision;
    private string? failoverProbe;
    private string? currentSubtitlePath;
    private const long CutToleranceMs = 250;

    private void LoadPreferences()
    {
        try { preferences = JsonSerializer.Deserialize<Dictionary<string, PlaybackPreference>>(File.ReadAllText(PreferencesFile)) ?? []; }
        catch (IOException) { }
        catch (JsonException) { }
    }

    private PlaybackPreference Preference(Movie title) => preferences.TryGetValue(title.TitleKey, out var value)
        ? value : new PlaybackPreference(null, null, 0);

    private void StorePreference(Func<PlaybackPreference, PlaybackPreference> update)
    {
        if (playing is not { } title || diagnosticFile is not null) return;
        preferences[title.TitleKey] = update(Preference(title));
        try
        {
            File.WriteAllText(PreferencesFile + ".tmp", JsonSerializer.Serialize(preferences));
            File.Move(PreferencesFile + ".tmp", PreferencesFile, true);
        }
        catch (IOException) { }
    }

    private static bool CutMatches(WatchProgress checkpoint, Movie movie, long duration, string? identity) =>
        checkpoint.Title.PlaybackKey == movie.PlaybackKey &&
        Math.Abs(checkpoint.Duration - duration) <= CutToleranceMs &&
        !string.IsNullOrEmpty(checkpoint.Identity) &&
        string.Equals(checkpoint.Identity, identity, StringComparison.Ordinal);

    private WatchProgress? CurrentCheckpoint()
    {
        if (playing?.Personal is not null)
        {
            if (!nativeReady || nativePlayer is null) return null;
            if (!mediaEnded) playbackPosition = nativePlayer.PlaybackSession.Position.TotalSeconds;
        }
        if (playing is not { } title || playbackDuration <= 0 || playbackPosition < 1) return null;
        return new WatchProgress(title, playbackPosition, playbackDuration, DateTimeOffset.UtcNow,
            playbackIdentity, mediaEnded);
    }

    private async Task FailCurrentSourceAsync(string reason)
    {
        if (playing is null || switchingAutomatically) return;
        if (!settings.AutoFailover && failoverProbe is null)
        {
            PlayerStatus.Text = reason + " Choose Next source to try another provider.";
            return;
        }
        var order = failoverProbe is null
            ? Enumerable.Range(0, ProviderNames.Length).OrderBy(index => index == VidRiftProvider ? -1 : index)
            : Enumerable.Range(1, ProviderNames.Length).Select(offset => (Provider.SelectedIndex + offset) % ProviderNames.Length);
        var next = order.FirstOrDefault(index => !attemptedProviders.Contains(index), -1);
        if (next < 0)
        {
            decision = $"Automatic failover stopped after trying {attemptedProviders.Count} sources.";
            PlayerStatus.Text = reason + " Choose a source to retry.";
            return;
        }
        var checkpoint = protectSavedPosition ? null : CurrentCheckpoint();
        PersistCurrentPosition();
        if (checkpoint is not null) resume = checkpoint;
        switchingAutomatically = true;
        decision = $"{reason} Switching to {ProviderNames[next]}.";
        LogProbe(decision);
        configuringProvider = true;
        Provider.SelectedIndex = next;
        configuringProvider = false;
        var started = StartSourceAsync(next);
        switchingAutomatically = false;
        await started;
    }

    private async Task MonitorSourceAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            await Task.Delay(1000, cancellation);
            var now = DateTimeOffset.UtcNow;
            if (mediaEnded || seekRequest is not null || mediaSeeking) continue;
            var startupGrace = activeProvider switch { 0 => 14, 3 or 4 => 34, _ => 22 };
            if (!confirmedPlaying && now - lastAdvance > TimeSpan.FromSeconds(startupGrace) ||
                confirmedPlaying && (!mediaPaused || now - lastHeartbeat > TimeSpan.FromSeconds(15)) &&
                now - lastAdvance > TimeSpan.FromSeconds(18))
            {
                await FailCurrentSourceAsync(confirmedPlaying ? "Playback stalled." : "This source did not start.");
                return;
            }
        }
    }

    private void ApplyCheckpoint(Movie movie, PlaybackMessage message, long duration)
    {
        if (resume is not { } saved || !message.Advancing) return;
        // Give the bridge time to identify the asset without changing the playing position.
        if (message.Identity is null && DateTimeOffset.UtcNow - lastHeartbeatForResume < TimeSpan.FromSeconds(2)) return;
        resume = null;
        if (CutMatches(saved, movie, duration, message.Identity))
        {
            decision = $"Matching cut verified at {message.Duration:F2} seconds.";
            LogProbe(decision);
            if (message.Position + .75 < saved.Position && saved.Position < message.Duration - 1)
                RequestSeek(0, saved.Position, identity: saved.Identity);
        }
        else
        {
            protectSavedPosition = true;
            retainedPosition = saved.Position;
            decision = "Cut match could not be verified. The saved position was retained.";
            PlayerStatus.Text = "Playing this source from the beginning. Your saved position is still in Watch History.";
            LogProbe(decision);
        }
    }

    private DateTimeOffset lastHeartbeatForResume;

    private void MiniPlayerClicked(object sender, RoutedEventArgs args)
    {
        PlayerOptions.Hide();
        ToggleMiniPlayer();
    }

    private void ToggleMiniPlayer()
    {
        if (playing is null) return;
        var compact = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
        AppWindow.SetPresenter(compact ? AppWindowPresenterKind.Default : AppWindowPresenterKind.CompactOverlay);
        LucideMotion.SetButton(MiniPlayer, compact ? "Shrink" : "Expand", compact ? "Mini player" : "Full window");
    }

    private void PlayerShortcut(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (playing is null) return;
        args.Handled = true;
        HandlePlayerShortcut(sender.Key switch
        {
            Windows.System.VirtualKey.Space => " ",
            Windows.System.VirtualKey.Left => "ArrowLeft",
            Windows.System.VirtualKey.Right => "ArrowRight",
            _ => sender.Key.ToString().ToLowerInvariant()
        });
    }

    private void HandlePlayerShortcut(string? key)
    {
        WakeFullscreenChrome();
        switch (key)
        {
            case " ":
                SendPlayerAction("toggle");
                break;
            case "ArrowLeft":
                SeekRelative(-10);
                break;
            case "ArrowRight":
                SeekRelative(10);
                break;
            case "f":
                ToggleFullscreen();
                break;
            case "m":
                ToggleMiniPlayer();
                break;
            case "c":
                ShowPlaybackSubtitles();
                break;
            case "r":
                ReplayWithCaptions();
                break;
        }
    }

    private void SendPlayerAction(string action)
    {
        if (nativePlayer is { } native && action == "toggle")
        {
            if (native.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) native.Pause();
            else native.Play();
            return;
        }
        if (player?.CoreWebView2 is { } core && markerTrack is { } track)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = action, track }));
    }

    private void BackTenClicked(object sender, RoutedEventArgs args) => SeekRelative(-10);
    private void ForwardTenClicked(object sender, RoutedEventArgs args) => SeekRelative(10);
    private void PlayPauseClicked(object sender, RoutedEventArgs args) => SendPlayerAction("toggle");

    private void SeekRelative(double seconds)
    {
        if (playbackDuration > 0)
            RequestSeek(0, Math.Clamp(playbackPosition + seconds, 0, playbackDuration / 1000d), relative: true);
    }

    private async void DiagnosticsClicked(object sender, RoutedEventArgs args)
    {
        PlayerOptions.Hide();
        var provider = Provider.SelectedItem as string ?? "Waiting";
        var duration = playbackDuration > 0 ? TimeSpan.FromMilliseconds(playbackDuration).ToString(@"h\:mm\:ss\.fff") : "Waiting";
        var text = $"Provider   {provider}\nMeasured runtime   {duration}\n" +
            $"Cut identity   {(playbackIdentity is null ? "Unavailable" : "Direct media asset")}" +
            $"\n\n{decision}\n{markerDecision ?? "Skip markers are waiting for a measured runtime."}" +
            (retainedPosition is { } position ? $"\nSaved position   {TimeSpan.FromSeconds(position):h\\:mm\\:ss}" : "");
        await new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Playback diagnostics", CloseButtonText = "Done",
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
        }.ShowAsync();
    }

    private void PersistCurrentPosition()
    {
        if (protectSavedPosition || resume is not null || diagnosticFile is not null || CurrentCheckpoint() is not { } checkpoint) return;
        RecordProgress(checkpoint, force: true);
    }
}
