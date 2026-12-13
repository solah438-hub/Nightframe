using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nightframe;

public sealed partial class MainWindow
{
    private Movie? upcomingEpisode;

    private async Task ShowUpNextAsync(Movie title, CancellationToken token)
    {
        try
        {
            var next = await FindNextEpisodeAsync(title, token);
            if (next is null || token.IsCancellationRequested || !mediaEnded || playing?.PlaybackKey != title.PlaybackKey) return;
            upcomingEpisode = next;
            var source = next.Personal is null ? ProviderNames[activeProvider] : "Jellyfin";
            var detail = next.Runtime > 0 ? $"{next.Runtime} min · {source}" : source;
            UpNextCard.Content = new StackPanel { Spacing = 4, Children =
            {
                new TextBlock { Text = "Up next", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                new TextBlock { Text = next.EpisodeTitle ?? next.Title, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = detail }
            } };
            UpNextCard.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (IsJellyfinMetadataError(ex)) { }
    }

    private async Task<Movie?> FindNextEpisodeAsync(Movie title, CancellationToken token)
    {
        if (title.Personal?.ItemType == "Episode" && nativeServer is { } server &&
            serverItem is { SeriesId: Guid series, ParentIndexNumber: int season, IndexNumber: int episode })
        {
            var seasons = await server.SeasonsAsync(series, token);
            foreach (var entry in seasons.Items.Where(item => item.IndexNumber >= season).OrderBy(item => item.IndexNumber))
            {
                var episodes = await server.EpisodesAsync(series, entry.Id, token);
                var next = episodes.Items.Where(item => item.IndexNumber > (entry.IndexNumber == season ? episode : 0))
                    .OrderBy(item => item.IndexNumber).FirstOrDefault();
                if (next is not null) return JellyfinTitle(server, next);
            }
            return null;
        }
        if (title.Personal is not null || !title.IsSeries || title.SeasonNumber is not int number || title.EpisodeNumber is not int index)
            return null;
        var current = await catalog.SeasonAsync(title.Id, number, token);
        var candidate = current.Episodes.Where(item => item.Number > index).OrderBy(item => item.Number).FirstOrDefault();
        if (candidate is not null) return title.ForEpisode(number, candidate);
        var full = await catalog.DetailsAsync(title, token);
        foreach (var laterSeason in (full.Seasons ?? []).Where(item => item.Number > number).OrderBy(item => item.Number))
        {
            var episodes = await catalog.SeasonAsync(title.Id, laterSeason.Number, token);
            candidate = episodes.Episodes.Where(item => item.Number > 0).OrderBy(item => item.Number).FirstOrDefault();
            if (candidate is not null) return title.ForEpisode(laterSeason.Number, candidate);
        }
        return null;
    }
}
