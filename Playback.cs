using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Nightframe;

public sealed partial class MainWindow
{
    private const string PlayerOrigin = "https://nightframe.example";
    // The first three slots are persisted in existing playback preferences.
    private static readonly string[] ProviderNames = ["Vidora", "VidSrc", "VidRift", "Videasy (WS)", "VidAPI"];
    private const int VidRiftProvider = 2;
    private WebView2? player;
    private Movie? playing;
    private CancellationTokenSource? playbackAttempt;
    private bool configuringProvider;
    private bool confirmedPlaying;
    private int activeProvider = -1;
    private string? diagnosticFile;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? playbackOpeningFade;

    private void ShowPlaybackOpening(Movie title, string status)
    {
        playbackOpeningFade?.Stop();
        playbackOpeningFade = null;
        SetArtwork(PlaybackArtwork, title.BackdropUri ?? title.PosterUri);
        PlaybackOpeningText.Text = PlayerStatus.Text = status;
        PlaybackOpening.Opacity = 1;
        PlaybackOpening.Visibility = Visibility.Visible;
    }

    private void HidePlaybackOpening(bool animate = false)
    {
        if (PlaybackOpening.Visibility != Visibility.Visible) return;
        if (animate && playbackOpeningFade is not null) return;
        if (animate && MotionEnabled)
        {
            var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                { To = 0, Duration = TimeSpan.FromMilliseconds(200) };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, PlaybackOpening);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
            playbackOpeningFade = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { fade } };
            playbackOpeningFade.Completed += (_, _) => HidePlaybackOpening();
            playbackOpeningFade.Begin();
            return;
        }
        playbackOpeningFade?.Stop();
        playbackOpeningFade = null;
        PlaybackOpening.Visibility = Visibility.Collapsed;
        SetArtwork(PlaybackArtwork, null);
    }

    private void PlayerOptionsOpening(object sender, object args)
    {
        PlayerOptionsBody.MaxHeight = Math.Clamp(Root.ActualHeight - 150, 170, 495);
        PlayerOptionsBody.ChangeView(null, 0, null, true);
    }

    private void ClosePlayerOptionsClicked(object sender, RoutedEventArgs args) => PlayerOptions.Hide();

    private async Task OpenPlayerAsync(Movie movie, WatchProgress? progress = null, bool restart = false)
    {
        playbackDetail = CurrentDetailLocation() ?? (playing is not null ? playbackDetail : null);
        if (movie.Personal is not null)
        {
            await OpenNativePlayerAsync(movie, progress, restart);
            return;
        }
        ClosePlayer();
        CloseDetails(preserveBack: true);
        playing = movie;
        resume = progress;
        attemptedProviders.Clear();
        protectSavedPosition = false;
        retainedPosition = null;
        decision = progress is null ? "Waiting for playback information." : "Checking the saved cut before resuming.";
        configuringProvider = true;
        Provider.ItemsSource = ProviderNames;
        NowPlaying.Text = movie.PlaybackTitle;
        NextEpisodeButton.Visibility = movie.IsSeries ? Visibility.Visible : Visibility.Collapsed;
        LucideMotion.SetButton(MiniPlayer, "Shrink", "Mini player");
        HideCatalogForPlayback();
        PlayerView.Visibility = Visibility.Visible;
        RefreshWindowFrame();
        PlayerBack.Focus(FocusState.Programmatic);
        var args = Environment.GetCommandLineArgs();
        var index = diagnosticFile is not null && args.Length > 3 && int.TryParse(args[3], out var value)
            ? Math.Clamp(value, 0, ProviderNames.Length - 1)
            : Math.Clamp(Preference(movie).Provider ?? settings.DefaultProvider, 0, ProviderNames.Length - 1);
        Provider.SelectedIndex = index;
        configuringProvider = false;
        if (diagnosticFile is null) _ = RestoreSubtitleAsync(movie);
        await StartSourceAsync(index);
    }

    private async void ProviderChanged(object sender, SelectionChangedEventArgs args)
    {
        if (configuringProvider || playing is null || Provider.SelectedIndex < 0 || Provider.SelectedIndex == activeProvider) return;
        PlayerOptions.Hide();
        var prior = protectSavedPosition ? history.FirstOrDefault(item => !item.Watched &&
            item.Title.PlaybackKey == playing?.PlaybackKey) : CurrentCheckpoint();
        if (prior is not null) resume = prior;
        StorePreference(old => old with { Provider = Provider.SelectedIndex });
        attemptedProviders.Clear();
        await StartSourceAsync(Provider.SelectedIndex);
    }

    private void NextSourceClicked(object sender, RoutedEventArgs args) =>
        Provider.SelectedIndex = (Provider.SelectedIndex + 1) % ProviderNames.Length;

    private async void ClosePlayerClicked(object sender, RoutedEventArgs args)
    {
        ClosePlayer();
        var location = playbackDetail;
        playbackDetail = null;
        if (location is not null)
        {
            restoringDetail = location;
            await ShowMovieAsync(location.Title);
            return;
        }
        RestoreHomeFocus();
    }

    private async void NextEpisodeClicked(object sender, RoutedEventArgs args)
    {
        PlayerOptions.Hide();
        if (playing is not { } title || playbackAttempt is not { } attempt) return;
        var token = attempt.Token;
        NextEpisodeButton.IsEnabled = false;
        try
        {
            var next = upcomingEpisode ?? await FindNextEpisodeAsync(title, token);
            if (token.IsCancellationRequested || playing?.PlaybackKey != title.PlaybackKey) return;
            if (next is null) { PlayerStatus.Text = "No next episode is available."; return; }
            await OpenPlayerAsync(next, SourceProgress(next));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or OperationCanceledException)
        {
            if (playing?.PlaybackKey == title.PlaybackKey) PlayerStatus.Text = "The next episode could not be loaded.";
        }
        finally { NextEpisodeButton.IsEnabled = true; }
    }

    private void ResetSource()
    {
        upcomingEpisode = null;
        UpNextCard.Visibility = Visibility.Collapsed;
        HidePlaybackOpening();
        CloseNativeSource();
        HidePauseSynopsis();
        synopsisDismissed = false;
        chapters = [];
        importedChapters = [];
        embeddedCaptionsAvailable = false;
        SetSkeleton(PlayerLoading, null);
        ResetMarkers();
        playbackAttempt?.Cancel();
        playbackAttempt?.Dispose();
        playbackAttempt = null;
        if (player is { } view)
        {
            if (AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
                AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
            player = null;
            PlayerHost.Child = null;
            view.Close();
        }
    }

    private void ClosePlayer()
    {
        if (PlayerView.Visibility == Visibility.Collapsed && playing is null)
        {
            CatalogView.Visibility = Visibility.Visible;
            return;
        }
        PlayerOptions.Hide();
        SubtitleMenu.Hide();
        var hadPlayback = playing is not null;
        PersistCurrentPosition();
        ResetSource();
        if (hadPlayback) ClearSubtitles();
        if (AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay)
            ToggleMiniPlayer();
        playing = null;
        activeProvider = -1;
        resume = null;
        PlayerView.Visibility = Visibility.Collapsed;
        CatalogView.Visibility = Visibility.Visible;
        CatalogView.Opacity = 1;
        CatalogView.IsEnabled = true;
        RefreshWindowFrame();
        RefreshHomeMotion();
        if (hadPlayback && destination != Home) RenderPersonalShelves();
        if (hadPlayback) SourceHistoryChanged?.Invoke();
    }

    private async Task StartSourceAsync(int index)
    {
        if (playing is not { } movie) return;
        ResetSource();
        activeProvider = index;
        attemptedProviders.Add(index);
        playbackIdentity = null;
        lastAdvance = lastHeartbeat = lastHeartbeatForResume = DateTimeOffset.UtcNow;
        mediaPaused = mediaEnded = mediaSeeking = false;
        markerDecision = null;
        var current = new CancellationTokenSource();
        playbackAttempt = current;
        var token = current.Token;
        confirmedPlaying = false;
        ShowPlaybackOpening(movie, attemptedProviders.Count > 1
            ? $"Trying {ProviderNames[index]}…" : $"Connecting to {ProviderNames[index]}…");
        LogProbe($"{ProviderNames[index]} connecting");
        var view = new WebView2();
        player = view;
        PlayerHost.Child = view;
        try
        {
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
                Path.Combine(stateDirectory, "WebView2"));
            await view.EnsureCoreWebView2Async();
            if (token.IsCancellationRequested) return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            SetWebViewContextMenu(view, core, PlayerContextMenu);
            core.SetVirtualHostNameToFolderMapping("nightframe.example",
                Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) ||
                    target.GetLeftPart(UriPartial.Authority) != PlayerOrigin)
                    e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += (_, e) =>
            {
                if (token.IsCancellationRequested || !e.Source.StartsWith(PlayerOrigin + "/", StringComparison.Ordinal)) return;
                try
                {
                    ReceivePlaybackMessage(e.WebMessageAsJson, movie, index, token);
                }
                catch (ArgumentException) { }
            };
            core.ContainsFullScreenElementChanged += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                AppWindow.SetPresenter(core.ContainsFullScreenElement
                    ? Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen
                    : Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
            };
            var nonce = JsonSerializer.Serialize(Guid.NewGuid().ToString("N"));
            var bridge = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "PlaybackBridge.js"), token);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(bridge.Replace("__CHANNEL__", nonce, StringComparison.Ordinal));
            if (token.IsCancellationRequested) return;
            var episode = movie.IsSeries ? $"&season={movie.SeasonNumber}&episode={movie.EpisodeNumber}" : "";
            var interactiveProbe = diagnosticFile is not null &&
                !Environment.GetCommandLineArgs().Contains("--without-input", StringComparer.Ordinal);
            var route = failoverProbe is null
                ? $"Player.html?provider={index}&id={movie.Id}{episode}&probe={(interactiveProbe ? 1 : 0)}"
                : $"FailoverProbe.html?provider={index}&scenario={failoverProbe}";
            view.Source = new Uri($"{PlayerOrigin}/{route}");
            await Task.Delay(380, token);
            HidePlaybackOpening(animate: true);
            if (!confirmedPlaying) PlayerStatus.Text = $"Starting {ProviderNames[index]}… Press Play if prompted.";
            if (interactiveProbe && failoverProbe is null) _ = ClickProbePlayerAsync(view, token);
            await MonitorSourceAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            HidePlaybackOpening();
            PlayerStatus.Text = $"Could not open {ProviderNames[index]}. {ex.Message}";
            LogProbe(PlayerStatus.Text);
            await FailCurrentSourceAsync("The player could not start.");
        }
    }

    private async Task ClickProbePlayerAsync(WebView2 view, CancellationToken token)
    {
        try
        {
            foreach (var seconds in new[] { 4, 7, 7 })
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), token);
                if (confirmedPlaying || token.IsCancellationRequested) return;
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                {
                    var input = JsonSerializer.Serialize(new
                    {
                        type, x = view.ActualWidth / 2, y = view.ActualHeight / 2,
                        button = "left", clickCount = 1
                    });
                    await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", input);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { LogProbe("Probe click failed. " + ex.Message); }
    }

    private void LogProbe(string message)
    {
        if (diagnosticFile is null) return;
        try { File.AppendAllText(diagnosticFile, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch (IOException) { }
    }
}
