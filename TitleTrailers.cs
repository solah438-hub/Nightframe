using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Web.WebView2.Core;
using System.Text.RegularExpressions;

namespace Nightframe;

public sealed partial class MainWindow
{
    private WebView2? trailerView;
    private Trailer? detailTrailer;
    private Storyboard? trailerTransition;
    private bool trailerMuted;

    private void SetDetailTrailer(Movie movie)
    {
        detailTrailer = movie.Videos?.Results.Where(video =>
                video.Site == "YouTube" && video.Type is "Trailer" or "Teaser" &&
                Regex.IsMatch(video.Key ?? "", @"\A[A-Za-z0-9_-]{11}\z"))
            .OrderByDescending(video => video.Type == "Trailer").ThenByDescending(video => video.Official).FirstOrDefault();
        TrailerPlay.Visibility = detailTrailer is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void TrailerPlayClicked(object sender, RoutedEventArgs args) => await OpenTrailerAsync(false);
    private void TrailerCloseClicked(object sender, RoutedEventArgs args) => CloseTrailer();
    private void TrailerAudioClicked(object sender, RoutedEventArgs args)
    {
        trailerMuted = !trailerMuted;
        if (trailerView?.CoreWebView2 is { } core)
        {
            core.IsMuted = trailerMuted;
            core.PostWebMessageAsString(trailerMuted ? "mute" : "unmute");
        }
        LucideMotion.SetButton(TrailerAudio, trailerMuted ? "Volume2" : "VolumeX", trailerMuted ? "Unmute trailer" : "Mute trailer");
    }

    private async Task OpenTrailerAsync(bool muted)
    {
        if (detailTrailer is not { } trailer || selected is null || trailerView is not null) return;
        var view = new WebView2();
        trailerView = view;
        TrailerHost.Child = view;
        TrailerHost.Visibility = Visibility.Visible;
        TrailerClose.Visibility = Visibility.Visible;
        trailerMuted = muted;
        LucideMotion.SetButton(TrailerAudio, muted ? "Volume2" : "VolumeX", muted ? "Unmute trailer" : "Mute trailer");
        TrailerAudio.Visibility = Visibility.Visible;
        TrailerBrowser.Visibility = Visibility.Visible;
        TrailerBrowser.NavigateUri = new Uri($"https://www.youtube.com/watch?v={trailer.Key}");
        TrailerPlay.Visibility = Visibility.Collapsed;
        var height = Math.Clamp(DetailSheet.ActualWidth * 9 / 16, 270, 480);
        ResizeTrailerBanner(height);
        DetailScroll.ChangeView(null, 0, null, false);
        try
        {
            await view.EnsureCoreWebView2Async();
            if (view != trailerView) return;
            var core = view.CoreWebView2;
            SetWebViewContextMenu(view, core, () =>
            {
                var menu = new MenuFlyout();
                menu.Items.Add(ContextItem(trailerMuted ? "Unmute trailer" : "Mute trailer", trailerMuted ? "Volume2" : "VolumeX",
                    () => TrailerAudioClicked(TrailerAudio, new RoutedEventArgs())));
                menu.Items.Add(ContextItem("Close trailer", "X", CloseTrailer));
                return menu;
            });
            core.IsMuted = trailerMuted;
            core.WebMessageReceived += (_, args) =>
            {
                if (view != trailerView || !args.Source.StartsWith(PlayerOrigin + "/Trailer.html?", StringComparison.Ordinal)) return;
                var message = args.TryGetWebMessageAsString();
                if (message == "playing") LogProbe("YouTube trailer playback started inside WebView2.");
                else if (message.StartsWith("error:", StringComparison.Ordinal))
                {
                    DetailStatus.Text = "This trailer is unavailable in the embedded player. Use Open trailer in browser.";
                    LogProbe("YouTube trailer player reported " + message);
                }
            };
            core.SetVirtualHostNameToFolderMapping("nightframe.example",
                Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith(PlayerOrigin + "/Trailer.html?", StringComparison.Ordinal)) args.Cancel = true;
            };
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.DownloadStarting += (_, args) => args.Cancel = true;
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            view.Source = new Uri($"{PlayerOrigin}/Trailer.html?id={trailer.Key}&mute={(muted ? 1 : 0)}");
        }
        catch (Exception)
        {
            if (view != trailerView) return;
            CloseTrailer();
            DetailStatus.Text = "The trailer could not open in the banner.";
        }
    }

    private void ResizeTrailerBanner(double height)
    {
        var old = DetailBanner.ActualHeight > 0 ? DetailBanner.ActualHeight : DetailBanner.Height;
        trailerTransition?.Stop();
        DetailBanner.Height = height;
        if (!MotionEnabled) return;
        var motion = new DoubleAnimation
        {
            From = old, To = height, Duration = TimeSpan.FromMilliseconds(285), EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(motion, DetailBanner);
        Storyboard.SetTargetProperty(motion, "Height");
        trailerTransition = new Storyboard { Children = { motion } };
        trailerTransition.Begin();
    }

    private void CloseTrailer()
    {
        if (trailerView is not { } view) return;
        trailerView = null;
        TrailerHost.Child = null;
        view.Close();
        TrailerHost.Visibility = Visibility.Collapsed;
        TrailerClose.Visibility = Visibility.Collapsed;
        TrailerAudio.Visibility = Visibility.Collapsed;
        TrailerBrowser.Visibility = Visibility.Collapsed;
        TrailerPlay.Visibility = detailTrailer is null ? Visibility.Collapsed : Visibility.Visible;
        ResizeTrailerBanner(245);
    }

    private async Task LoadConnectedMoviesAsync(Movie title, CancellationToken cancellation)
    {
        if (title.IsSeries || title.Collection is not { } collection) return;
        try
        {
            var parts = await catalog.CollectionAsync(collection.Id, cancellation);
            if (!cancellation.IsCancellationRequested)
                AddShelf(CollectionShelves, collection.Name, parts);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (HttpRequestException) { }
    }
}
