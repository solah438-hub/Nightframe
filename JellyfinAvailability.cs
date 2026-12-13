using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record AvailabilitySnapshot(JellyfinConnection Server, int Epoch, DateTimeOffset Started, Task<JellyfinTitleIndex?> Index);
    private AvailabilitySnapshot? jellyfinAvailability;
    private Movie? alternateDetailSource;

    private Task<JellyfinTitleIndex?> JellyfinAvailabilityAsync(JellyfinConnection server, bool refresh = false)
    {
        var epoch = NightframeCache.Epoch;
        var now = DateTimeOffset.UtcNow;
        if (!refresh && jellyfinAvailability is { } saved && saved.Server == server && saved.Epoch == epoch)
        {
            var lifetime = saved.Index.IsCompletedSuccessfully && saved.Index.Result is null
                ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(12);
            if (!saved.Index.IsCompleted || now - saved.Started < lifetime) return saved.Index;
        }

        var load = LoadAsync();
        jellyfinAvailability = new(server, epoch, now, load);
        return load;

        async Task<JellyfinTitleIndex?> LoadAsync()
        {
            try
            {
                var items = await server.AvailabilityAsync(catalogLifetime.Token, refresh).ConfigureAwait(false);
                return new JellyfinTitleIndex(items.Where(item => item.Id != Guid.Empty && item.Type is "Movie" or "Series")
                    .DistinctBy(item => item.Id).Select(item => JellyfinTitle(server, item)).ToArray());
            }
            catch (Exception ex) when (IsJellyfinMetadataError(ex)) { return null; }
        }
    }

    private static bool IsJellyfinMetadataError(Exception ex) => ex is
        HttpRequestException or JsonException or IOException or InvalidDataException or OperationCanceledException or InvalidOperationException;

    private async Task<Movie?> AvailabilityForAsync(Movie title, JellyfinConnection server)
    {
        if (title.Personal is not null) return null;
        if (title.JellyfinMatch is { } match && match.Server == server) return match.Title;
        return (await JellyfinAvailabilityAsync(server))?.Find(title);
    }

    private Movie? ToCatalogSource(Movie title) =>
        catalog.IsConnected && title.Id > 0 && title.Personal is { ItemType: "Movie" or "Series" }
            ? title with { Personal = null, JellyfinMatch = null } : null;

    private WatchProgress? SourceProgress(Movie title) => history.FirstOrDefault(item =>
        !item.Watched && item.Position > 0 && item.Title.PlaybackKey == title.PlaybackKey);

    private static string PlaybackTime(double seconds) =>
        TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");

    private string SourceLabel(Movie title, string action) => SourceProgress(title) is { } progress
        ? $"{action} · {PlaybackTime(progress.Position)}" : action;

    private async Task OpenCardSourceAsync(Movie title)
    {
        if (title.IsSeries)
            await ShowMovieAsync(title);
        else
            await OpenPlayerAsync(title, SourceProgress(title));
    }

    private event Action? SourceHistoryChanged;

    private FrameworkElement CardSources(Movie title, Button card, Grid cover)
    {
        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8), Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(ColorOf(0x141117)),
            BorderBrush = new SolidColorBrush(ColorOf(0x716493)), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = "Jellyfin", FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(ColorOf(0xECE4FF)) },
            IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        cover.Children.Add(badge);
        var actions = new Grid
        {
            ColumnSpacing = 5, Visibility = Visibility.Collapsed,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() }
        };
        var sources = new StackPanel { Spacing = 5, Children = { card, actions } };
        var revision = 0;
        var refreshButtons = new List<Action>(2);
        void RefreshButtons() { foreach (var refresh in refreshButtons) refresh(); }
        sources.Unloaded += (_, _) =>
        {
            revision++;
            SourceHistoryChanged -= RefreshButtons;
        };
        sources.Loaded += async (_, _) =>
        {
            var current = ++revision;
            badge.Visibility = actions.Visibility = Visibility.Collapsed;
            actions.Children.Clear();
            refreshButtons.Clear();
            AutomationProperties.SetName(card, title.PlaybackTitle);
            if (JellyfinNavigation.Visibility != Visibility.Visible || Jellyfin() is not { } server) return;
            var local = title.Personal is null ? await AvailabilityForAsync(title, server) :
                title.Personal.Server == server.Url ? title : null;
            if (current != revision || local is null || server != Jellyfin()) return;

            badge.Visibility = Visibility.Visible;
            AutomationProperties.SetName(card, title.PlaybackTitle + ", available on Jellyfin");
            var stream = title.Personal is null ? title : ToCatalogSource(title);
            if (stream is { IsSeries: false })
                actions.Children.Add(SourceButton(stream, local, "Stream", "Stream", server));
            var jellyfinButton = SourceButton(local, stream, "Jellyfin", title.IsSeries ? "Browse Jellyfin episodes for" : "Play from Jellyfin", server);
            if (actions.Children.Count > 0) Grid.SetColumn(jellyfinButton, 1);
            else Grid.SetColumnSpan(jellyfinButton, 2);
            actions.Children.Add(jellyfinButton);
            actions.Visibility = Visibility.Visible;
            SourceHistoryChanged -= RefreshButtons;
            SourceHistoryChanged += RefreshButtons;
        };
        return sources;

        Button SourceButton(Movie source, Movie? other, string label, string action, JellyfinConnection server)
        {
            var button = new Button
            {
                FontSize = 12, Padding = new Thickness(4, 5, 4, 5), MinWidth = 0, MinHeight = 34,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
            };
            void Refresh()
            {
                button.Content = SourceProgress(source) is { } progress ? $"{label}\n{PlaybackTime(progress.Position)}" : label;
                var accessibleLabel = SourceLabel(source, $"{action} {title.Title}");
                AutomationProperties.SetName(button, accessibleLabel);
                ToolTipService.SetToolTip(button, accessibleLabel);
                var lastUsed = history.FirstOrDefault(row => row.Title.PlaybackKey == source.PlaybackKey ||
                    row.Title.PlaybackKey == other?.PlaybackKey);
                if (destination == JellyfinPage ? source.Personal?.Server is not null :
                    lastUsed?.Title.PlaybackKey == source.PlaybackKey)
                    button.BorderBrush = new SolidColorBrush(ColorOf(ActiveTheme.Accent));
                else button.ClearValue(Control.BorderBrushProperty);
            }
            refreshButtons.Add(Refresh);
            Refresh();
            button.Click += async (_, _) =>
            {
                if (server != Jellyfin()) return;
                if (DetailOverlay.Visibility != Visibility.Visible) homeReturnFocus = card;
                await OpenCardSourceAsync(source);
            };
            return button;
        }
    }

    private async Task UpdateDetailSourcesAsync(Movie title, CancellationToken ct)
    {
        var server = Jellyfin();
        if (server is null) return;
        var other = title.Personal is null ? await AvailabilityForAsync(title, server) :
            title.Personal.Server == server.Url ? ToCatalogSource(title) : null;
        if (ct.IsCancellationRequested || other is null || server != Jellyfin()) return;

        alternateDetailSource = other;
        var onServer = title.Personal?.Server is not null;
        LucideMotion.SetButton(DetailAlternatePlay, onServer ? "Play" : "Layers",
            title.IsSeries ? (onServer ? "Catalog episodes" : "Jellyfin episodes") :
            SourceLabel(other, onServer ? "Stream" : "Play from Jellyfin"));
        DetailAlternatePlay.Visibility = Visibility.Visible;
        if (!title.IsSeries)
            LucideMotion.SetButton(DetailPlay, "Play", SourceLabel(title, onServer
                ? (detailResume is null ? "Play from Jellyfin" : "Resume on Jellyfin")
                : (detailResume is null ? "Stream" : "Resume stream")));
    }

    private async void DetailAlternatePlayClicked(object sender, RoutedEventArgs args)
    {
        if (alternateDetailSource is { } title) await OpenCardSourceAsync(title);
    }
}
