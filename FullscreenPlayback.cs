using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;

namespace Nightframe;

public sealed partial class MainWindow
{
    private DispatcherTimer? chromeTimer;
    private Storyboard? chromeTransition;
    private bool hidingChrome;

    private void PlayerPointerMoved(object sender, PointerRoutedEventArgs args) => WakeFullscreenChrome();
    private void FullscreenClicked(object sender, RoutedEventArgs args) => ToggleFullscreen();
    private async void ExitFullscreenClicked(object sender, RoutedEventArgs args) => await ExitFullscreenAsync();
    private void FullscreenCaptionsClicked(object sender, RoutedEventArgs args) => ShowPlaybackSubtitles();

    private void ShowPlaybackSubtitles()
    {
        if (playing is null) return;
        WakeFullscreenChrome();
        SubtitleMenu.ShowAt(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? nativePlayer is null ? PlayerHost : FullscreenCaptions
            : SubtitleButton);
    }

    private void ToggleFullscreen()
    {
        if (playing is null) return;
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) _ = ExitFullscreenAsync();
        else AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }

    private async Task ExitFullscreenAsync()
    {
        if (player?.CoreWebView2 is { } core && core.ContainsFullScreenElement)
        {
            try { await core.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()"); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        }
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            AppWindow.SetPresenter(AppWindowPresenterKind.Default);
    }

    private void WakeFullscreenChrome()
    {
        if (nativePlayer is null || AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen) return;
        if (FullscreenChrome.Visibility != Visibility.Visible || hidingChrome)
        {
            hidingChrome = false;
            chromeTransition?.Stop();
            chromeTransition = null;
            FullscreenChrome.Visibility = Visibility.Visible;
            FullscreenChrome.Opacity = 1;
            FadeIn(FullscreenChrome, .45);
            SubtitleOverlay.Margin = new Thickness(22, 0, 22, 84);
        }
        if (chromeTimer is null)
        {
            chromeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
            chromeTimer.Tick += (_, _) => HideIdleFullscreenChrome();
        }
        chromeTimer.Stop();
        if (!mediaPaused) chromeTimer.Start();
    }

    private void HideIdleFullscreenChrome()
    {
        if (mediaPaused || FullscreenChrome.Visibility != Visibility.Visible) return;
        chromeTimer?.Stop();
        if (!MotionEnabled) { FinishHidingFullscreenChrome(); return; }
        hidingChrome = true;
        chromeTransition = new Storyboard();
        var fade = new DoubleAnimation { From = 1, To = 0, Duration = TimeSpan.FromMilliseconds(180) };
        Storyboard.SetTarget(fade, FullscreenChrome);
        Storyboard.SetTargetProperty(fade, "Opacity");
        chromeTransition.Children.Add(fade);
        chromeTransition.Completed += (_, _) => { if (hidingChrome) FinishHidingFullscreenChrome(); };
        chromeTransition.Begin();
    }

    private void FinishHidingFullscreenChrome()
    {
        if (FullscreenChrome.Visibility == Visibility.Visible) HideScrubbing();
        hidingChrome = false;
        FullscreenChrome.Visibility = Visibility.Collapsed;
        chromeTransition?.Stop();
        chromeTransition = null;
        FullscreenChrome.Opacity = 1;
        SubtitleOverlay.Margin = new Thickness(22, 0, 22, 34);
    }

    private void ResetFullscreenChrome()
    {
        chromeTimer?.Stop();
        FinishHidingFullscreenChrome();
        SubtitleOverlay.Margin = new Thickness(22, 0, 22, 64);
    }

    private void UpdateFullscreenTime()
    {
        if (AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen || playbackDuration < 1) return;
        var duration = TimeSpan.FromMilliseconds(playbackDuration);
        var position = TimeSpan.FromSeconds(playbackPosition);
        FullscreenProgress.Value = Math.Clamp(100 * position.TotalMilliseconds / playbackDuration, 0, 100);
        FullscreenTime.Text = $"{position:h\\:mm\\:ss} / {duration:h\\:mm\\:ss}";
    }
}
