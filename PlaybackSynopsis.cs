using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Nightframe;

public sealed partial class MainWindow
{
    private bool synopsisDismissed, pausedSynopsisOpen;
    private int synopsisRevision;

    private void DismissPauseClicked(object sender, RoutedEventArgs args)
    {
        synopsisDismissed = true;
        HidePauseSynopsis();
    }

    private void HidePauseSynopsis()
    {
        synopsisRevision++;
        PauseSynopsisPanel.Visibility = Visibility.Collapsed;
        pausedSynopsisOpen = false;
    }

    private void FitPauseSynopsis(double width, double height)
    {
        PauseSynopsisPanel.Width = Math.Clamp(width - 32, 1, 465);
        PauseSynopsisPanel.MaxHeight = Math.Clamp(height - 32, 1, 260);
        PausePosterFrame.Visibility = width >= 430 && height >= 205 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ShowPauseSynopsisAsync(Movie title, CancellationToken cancellation)
    {
        if (pausedSynopsisOpen || synopsisDismissed || !mediaPaused || mediaEnded ||
            AppWindow.Presenter.Kind is AppWindowPresenterKind.CompactOverlay or AppWindowPresenterKind.FullScreen ||
            PlayerHost.ActualHeight < 150) return;
        var revision = ++synopsisRevision;
        pausedSynopsisOpen = true;
        FitPauseSynopsis(PlayerHost.ActualWidth, PlayerHost.ActualHeight);
        PauseTitle.Text = title.PlaybackTitle;
        PauseSynopsis.Text = string.IsNullOrWhiteSpace(title.Overview) ? "Synopsis unavailable." : title.Overview;
        SetArtwork(PausePoster, title.PosterUri);
        PauseSynopsisPanel.Visibility = Visibility.Visible;
        FadeIn(PauseSynopsisPanel, .5);
        if (title.Personal is not null || !catalog.IsConnected) return;

        try
        {
            var details = await catalog.DetailsAsync(title, cancellation);
            var synopsis = details.Overview;
            var art = details.PosterUri ?? title.PosterUri;
            if (title.IsSeries && title.SeasonNumber is int season && title.EpisodeNumber is int number)
            {
                var episodes = await catalog.SeasonAsync(title.Id, season, cancellation);
                var episode = episodes.Episodes.FirstOrDefault(item => item.Number == number);
                if (!string.IsNullOrWhiteSpace(episode?.Overview)) synopsis = episode.Overview;
            }
            if (cancellation.IsCancellationRequested || revision != synopsisRevision) return;
            if (!string.IsNullOrWhiteSpace(synopsis)) PauseSynopsis.Text = synopsis;
            SetArtwork(PausePoster, art);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or
            System.Text.Json.JsonException or OperationCanceledException) { }
    }
}
