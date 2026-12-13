using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Nightframe;

public sealed partial class MainWindow
{
    private WatchProgress? detailResume;
    private int detailRevision;
    private bool dismissingDetails;
    private Storyboard? detailTransition;
    private TaskCompletionSource? detailAnimation;
    private double? seasonScrollAnchor;
    private bool restoringSeasonScroll;
    private sealed record EpisodeSeason(int? Number, string Name, Guid? ServerId = null);
    private sealed record EpisodeCard(Movie Playback, int? Number, string Name, string? Overview,
        string? Artwork, int? Runtime);
    private EpisodeCard[] loadedEpisodes = [];
    private sealed record DetailLocation(Movie Title, int? Season, int Layout, double Offset, ShelfPosition Shelf, bool ServerOnly);
    private readonly Stack<DetailLocation> detailBack = new();
    private DetailLocation? restoringDetail;
    private DetailLocation? playbackDetail;
    private ShelfPosition detailShelf = new();
    private bool recommendationServerOnly;
    private DetailLocation? CurrentDetailLocation() => selected is { } title && DetailOverlay.Visibility == Visibility.Visible
        ? new(title, (SeasonPicker.SelectedItem as EpisodeSeason)?.Number, EpisodeLayoutPicker.SelectedIndex,
            DetailScroll.VerticalOffset, detailShelf, recommendationServerOnly)
        : null;

    private void DetailScrollChanged(object sender, ScrollViewerViewChangedEventArgs args) =>
        DetailCompactHeader.Visibility = DetailScroll.VerticalOffset >= DetailBanner.ActualHeight
            ? Visibility.Visible : Visibility.Collapsed;

    private void JumpToEpisodes(object sender, RoutedEventArgs args) => JumpToDetailSection(EpisodeSection);
    private void JumpToRecommendations(object sender, RoutedEventArgs args) => JumpToDetailSection(CollectionShelves);

    private void JumpToDetailSection(FrameworkElement section) =>
        section.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, VerticalOffset = 60,
            AnimationDesired = MotionEnabled });

    private async void CloseDetailClicked(object sender, RoutedEventArgs args) => await DismissDetailsAsync();
    private async void DetailBackdropPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        args.Handled = true;
        await DismissDetailsAsync();
    }

    private async void EscapeInvoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen && playing is not null)
        {
            args.Handled = true;
            await ExitFullscreenAsync();
            return;
        }
        if (DetailOverlay.Visibility == Visibility.Visible)
        {
            args.Handled = true;
            await DismissDetailsAsync();
        }
        else if (Search.IsSuggestionListOpen)
        {
            args.Handled = true;
            Search.IsSuggestionListOpen = false;
        }
        else if (InSearchView)
        {
            args.Handled = true;
            await BrowseAsync(searchReturn);
        }
    }

    private void CloseDetails(bool preserveBack = false)
    {
        if (!preserveBack)
        {
            detailBack.Clear();
            restoringDetail = null;
        }
        CloseTrailer();
        detailTrailer = null;
        detailRevision++;
        dismissingDetails = false;
        StopDetailAnimation();
        detailWork?.Cancel();
        detailWork?.Dispose();
        detailWork = null;
        seasonWork?.Cancel();
        seasonWork?.Dispose();
        seasonWork = null;
        selected = null;
        seasonScrollAnchor = null;
        restoringSeasonScroll = false;
        detailResume = null;
        alternateDetailSource = null;
        DetailAlternatePlay.Visibility = Visibility.Collapsed;
        loadedEpisodes = [];
        DetailOverlay.Visibility = Visibility.Collapsed;
        DetailBackdrop.Tag = DetailPoster.Tag = null;
        DetailBackdrop.Source = DetailPoster.Source = null;
        DetailSheet.IsHitTestVisible = true;
        SetSkeleton(DetailLoading, null);
        DetailScroll.Visibility = Visibility.Visible;
        Navigation.IsHitTestVisible = true;
        CatalogView.IsHitTestVisible = true;
        RefreshHomeMotion();
    }

    private async Task DismissDetailsAsync()
    {
        if (dismissingDetails || DetailOverlay.Visibility != Visibility.Visible) return;
        if (detailBack.TryPop(out var previous))
        {
            restoringDetail = previous;
            await ShowMovieAsync(previous.Title);
            return;
        }
        dismissingDetails = true;
        DetailSheet.IsHitTestVisible = false;
        var revision = detailRevision;
        await AnimateDetailsAsync(opening: false);
        if (revision == detailRevision)
        {
            CloseDetails();
            RestoreHomeFocus();
        }
    }

    private Task AnimateDetailsAsync(bool opening)
    {
        var transform = (TranslateTransform)DetailSheet.RenderTransform;
        var opacity = DetailOverlay.Opacity;
        var offset = transform.Y;
        StopDetailAnimation();
        if (!MotionEnabled) return Task.CompletedTask;
        var duration = TimeSpan.FromMilliseconds(opening ? 280 : 175);
        var fade = new DoubleAnimation
        {
            From = opening ? 0 : opacity, To = opening ? 1 : 0, Duration = duration,
            EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn }
        };
        var slide = new DoubleAnimation
        {
            From = FullMotion && opening ? 18 : offset, To = FullMotion && !opening ? 14 : 0, Duration = duration,
            EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn }
        };
        Storyboard.SetTarget(fade, DetailOverlay);
        Storyboard.SetTargetProperty(fade, "Opacity");
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "Y");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        detailAnimation = done;
        detailTransition = new Storyboard { Children = { fade, slide } };
        detailTransition.Completed += (_, _) => done.TrySetResult();
        detailTransition.Begin();
        return done.Task;
    }

    private void StopDetailAnimation()
    {
        detailTransition?.Stop();
        detailTransition = null;
        detailAnimation?.TrySetResult();
        detailAnimation = null;
    }

    private async Task ShowMovieAsync(Movie title, WatchProgress? progress = null)
    {
        if (title.Personal is { Server: null } or { ItemType: "Episode" })
        {
            await OpenPlayerAsync(title, progress);
            return;
        }
        var restore = restoringDetail;
        if (restore is null && CurrentDetailLocation() is { } previous) detailBack.Push(previous);
        if (playing is not null) ClosePlayer();
        CloseDetails(preserveBack: true);
        detailShelf = restore?.Shelf ?? new ShelfPosition();
        recommendationServerOnly = restore?.ServerOnly ?? false;
        if (restore is not null) EpisodeLayoutPicker.SelectedIndex = restore.Layout;
        detailResume = progress is { Watched: false } ? progress :
            history.FirstOrDefault(item => !item.Watched && item.Title.TitleKey == title.TitleKey);
        selected = title;
        detailWork = new CancellationTokenSource();
        var cancellation = detailWork.Token;
        DetailStatus.Text = "";
        EpisodeRows.Children.Clear();
        CollectionShelves.Children.Clear();
        DetailCompactHeader.Visibility = JumpRecommendations.Visibility = Visibility.Collapsed;
        EpisodeRows.MinHeight = 0;
        SeasonPicker.ItemsSource = null;
        SetDetailAtmosphere(null);
        RenderDetails(title);
        var artwork = Task.WhenAll(SetArtworkAsync(DetailBackdrop, title.BackdropUri),
            SetArtworkAsync(DetailPoster, title.PosterUri));
        if (!artwork.IsCompleted) await Task.WhenAny(artwork, Task.Delay(150, cancellation));
        if (cancellation.IsCancellationRequested) return;

        DetailOverlay.Visibility = Visibility.Visible;
        RefreshHomeMotion();
        Navigation.IsHitTestVisible = false;
        CatalogView.IsHitTestVisible = false;
        DetailScroll.ChangeView(null, 0, null, true);
        _ = AnimateDetailsAsync(opening: true);
        if (homeReturnFocus is not null) DetailClose.Focus(FocusState.Programmatic);
        if (title.Personal is null && !catalog.IsConnected)
        {
            if (title.IsSeries) DetailStatus.Text = "Connect TMDB in Settings to load seasons and episodes.";
            return;
        }

        try
        {
            if (title.Personal is { } media)
            {
                if (Jellyfin() is not { } server || server.Url != media.Server)
                {
                    DetailStatus.Text = "Connect this Jellyfin server in Media settings.";
                    return;
                }
                if (!title.IsSeries)
                {
                    var lookupMovie = server.DetailsAsync(media.Item, cancellation);
                    if (!lookupMovie.IsCompleted) SetSkeleton(DetailLoading, SkeletonLayout.Detail);
                    var movie = await lookupMovie;
                    if (cancellation.IsCancellationRequested) return;
                    if (movie is not null)
                    {
                        var jellyfinDetails = JellyfinTitle(server, movie);
                        selected = jellyfinDetails;
                        RenderDetails(jellyfinDetails);
                        if (title.BackdropUri is null) SetArtwork(DetailBackdrop, jellyfinDetails.BackdropUri);
                        if (title.PosterUri is null) SetArtwork(DetailPoster, jellyfinDetails.PosterUri);
                    }
                    var source = selected ?? title;
                    _ = UpdateDetailSourcesAsync(source, cancellation);
                    _ = LoadJellyfinRecommendationsAsync(server, source, cancellation);
                    return;
                }
                _ = UpdateDetailSourcesAsync(title, cancellation);
                _ = LoadJellyfinRecommendationsAsync(server, title, cancellation);
                var lookupSeasons = server.SeasonsAsync(media.Item, cancellation);
                if (!lookupSeasons.IsCompleted) SetSkeleton(DetailLoading, SkeletonLayout.Detail);
                var serverSeasons = await lookupSeasons;
                if (cancellation.IsCancellationRequested) return;
                var available = serverSeasons.Items.Where(item => item.Id != Guid.Empty)
                    .OrderBy(item => item.IndexNumber == 0).ThenBy(item => item.IndexNumber ?? int.MaxValue)
                    .ThenBy(item => item.Name)
                    .Select(item => new EpisodeSeason(item.IndexNumber, item.Name, item.Id)).ToArray();
                SeasonPicker.ItemsSource = available;
                SeasonPicker.SelectedItem = available.FirstOrDefault(season => season.Number == restore?.Season) ?? available.FirstOrDefault();
                if (available.Length == 0) DetailStatus.Text = "No seasons available.";
                return;
            }
            var lookup = catalog.DetailsAsync(title, cancellation);
            if (!lookup.IsCompleted) SetSkeleton(DetailLoading, SkeletonLayout.Detail);
            var details = await lookup;
            if (cancellation.IsCancellationRequested) return;
            details = details with { JellyfinMatch = title.JellyfinMatch };
            selected = details;
            RenderDetails(details);
            _ = UpdateDetailSourcesAsync(details, cancellation);
            if (title.BackdropUri is null) SetArtwork(DetailBackdrop, details.BackdropUri);
            if (title.PosterUri is null) SetArtwork(DetailPoster, details.PosterUri);
            _ = LoadConnectedMoviesAsync(details, cancellation);
            if (details.IsSeries && details.Seasons is { Length: > 0 } seasons)
            {
                var sorted = seasons.OrderBy(season => season.Number == 0).ThenBy(season => season.Number)
                    .Select(season => new EpisodeSeason(season.Number, season.Name)).ToArray();
                SeasonPicker.ItemsSource = sorted;
                SeasonPicker.SelectedItem = sorted.FirstOrDefault(season => season.Number == (restore?.Season ?? detailResume?.Title.SeasonNumber)) ?? sorted[0];
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
                DetailStatus.Text = title.Personal?.Server is null ? ex.Message : "Jellyfin couldn’t load the full details.";
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                if (restore is not null)
                {
                    RestoreDetailOffset();
                }
                SetSkeleton(DetailLoading, null);
                if (settings.AutoTrailer && detailTrailer is not null) _ = OpenTrailerAsync(true);
            }
        }
    }

    private void RestoreDetailOffset()
    {
        if (restoringDetail is not { } location || location.Title.TitleKey != selected?.TitleKey) return;
        DetailScroll.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (restoringDetail != location || selected?.TitleKey != location.Title.TitleKey) return;
            DetailScroll.ChangeView(null, location.Offset, null, true);
            if (DetailScroll.ScrollableHeight >= location.Offset - 1) restoringDetail = null;
        });
    }

    private void RenderDetails(Movie title)
    {
        SetDetailTrailer(title);
        DetailTitle.Text = title.Title;
        DetailCompactTitle.Text = string.IsNullOrEmpty(title.Year) ? title.Title : $"{title.Title} · {title.Year}";
        DetailJumpActions.Visibility = title.IsSeries ? Visibility.Visible : Visibility.Collapsed;
        DetailMeta.Text = TitleMeta(title);
        DetailTagline.Text = title.Tagline ?? "";
        DetailTagline.Visibility = DetailTagline.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailOverview.Text = title.Overview ?? "Synopsis unavailable.";
        var cast = title.Credits?.Cast ?? [];
        DetailCast.Text = cast.Length > 0 ? $"Cast  ·  {string.Join(", ", cast.Take(12).Select(person => person.Name))}" : "";
        DetailCast.Visibility = cast.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailPlay.Visibility = !title.IsSeries || detailResume is not null ? Visibility.Visible : Visibility.Collapsed;
        var format = title.Personal?.ItemType == "Episode" ? "episode" : "film";
        LucideMotion.SetButton(DetailPlay, "Play", detailResume is null ? $"Play {format}" :
            title.IsSeries ? $"Resume S{detailResume.Title.SeasonNumber} E{detailResume.Title.EpisodeNumber}" :
            SourceLabel(title, $"Resume {format}"));
        EpisodeSection.Visibility = title.IsSeries ? Visibility.Visible : Visibility.Collapsed;
        UpdateMyListButton(title);
    }

    private void UpdateMyListButton(Movie title)
    {
        var saved = watchlist.Any(item => item.TitleKey == title.TitleKey);
        LucideMotion.SetButton(WatchlistAction, saved ? "Check" : "Plus", saved ? "In My List" : "My List");
    }

    private void WatchlistClicked(object sender, RoutedEventArgs args)
    {
        if (selected is { } title) ToggleWatchlist(title);
    }

    private void ToggleWatchlist(Movie title)
    {
        if (watchlist.RemoveAll(item => item.TitleKey == title.TitleKey) == 0)
            watchlist.Insert(0, title with { SeasonNumber = null, EpisodeNumber = null, EpisodeTitle = null });
        try { SaveList(WatchlistFile, watchlist); }
        catch (IOException) { DetailStatus.Text = "My List could not be saved."; }
        if (selected?.TitleKey == title.TitleKey) UpdateMyListButton(title);
        RenderPersonalShelves();
    }

    private async void DetailPlayClicked(object sender, RoutedEventArgs args)
    {
        if (detailResume is { } progress) await OpenPlayerAsync(selected is { IsSeries: false } movie ? movie : progress.Title, progress);
        else if (selected is { IsSeries: false } title) await OpenPlayerAsync(title);
    }

    private async void SeasonChanged(object sender, SelectionChangedEventArgs args)
    {
        if (SeasonPicker.SelectedItem is not EpisodeSeason season || selected is not { IsSeries: true } series) return;
        var anchor = seasonScrollAnchor;
        seasonScrollAnchor = null;
        restoringSeasonScroll = anchor.HasValue;
        seasonWork?.Cancel();
        seasonWork?.Dispose();
        seasonWork = new CancellationTokenSource();
        var cancellation = seasonWork.Token;
        EpisodeRows.MinHeight = Math.Max(EpisodeRows.MinHeight, EpisodeRows.ActualHeight);
        loadedEpisodes = [];
        EpisodeRows.Children.Clear();
        EpisodeRows.Children.Add(Skeletons.Create(SkeletonLayout.Episodes, animate: MotionEnabled));
        DetailStatus.Text = "";
        try
        {
            if (series.Personal is { } media && season.ServerId is Guid seasonId &&
                Jellyfin() is { } server && server.Url == media.Server)
            {
                var episodes = await Skeletons.WithMinimumAsync(server.EpisodesAsync(media.Item, seasonId, cancellation), cancellation);
                if (cancellation.IsCancellationRequested) return;
                loadedEpisodes = episodes.Items.Where(item => item.Id != Guid.Empty && item.Type == "Episode")
                    .OrderBy(item => item.IndexNumber ?? int.MaxValue).ThenBy(item => item.Name)
                    .Select(item => new EpisodeCard(JellyfinTitle(server, item), item.IndexNumber, item.Name,
                        item.Overview, server.Poster(item.Id).AbsoluteUri, JellyfinMinutes(item))).ToArray();
            }
            else if (series.Personal is null && season.Number is int number)
            {
                var details = await Skeletons.WithMinimumAsync(catalog.SeasonAsync(series.Id, number, cancellation), cancellation);
                if (cancellation.IsCancellationRequested) return;
                loadedEpisodes = (details.Episodes ?? []).Where(item => item.Number > 0)
                    .Select(item => new EpisodeCard(series.ForEpisode(number, item), item.Number, item.Name,
                        item.Overview, Movie.ImageUrl(item.Still, "w300"), item.Runtime)).ToArray();
            }
            RenderEpisodeLayout(anchor);
            RestoreDetailOffset();
            DetailStatus.Text = loadedEpisodes.Length == 0 ? "No episodes available." : "";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (cancellation.IsCancellationRequested) return;
            ReplaceEpisodeRows([], anchor);
            DetailStatus.Text = series.Personal is not null ? "Jellyfin couldn’t load episodes for this season." : ex.Message;
        }
        finally { if (!cancellation.IsCancellationRequested) restoringSeasonScroll = false; }
    }

    private void SeasonDropDownOpened(object sender, object args) => seasonScrollAnchor = DetailScroll.VerticalOffset;

    private void SeasonBringIntoViewRequested(UIElement sender, BringIntoViewRequestedEventArgs args)
    {
        if (restoringSeasonScroll || SeasonPicker.IsDropDownOpen) args.Handled = true;
    }

    private void EpisodeLayoutChanged(object sender, SelectionChangedEventArgs args)
    {
        if (EpisodeLayoutPicker is null || EpisodeLayoutPicker.SelectedIndex < 0 ||
            selected is not { IsSeries: true } || SeasonPicker.SelectedItem is not EpisodeSeason) return;
        settings.EpisodeLayout = EpisodeLayoutPicker.SelectedIndex;
        SaveSettings();
        if (loadedEpisodes.Length > 0) RenderEpisodeLayout(DetailScroll.VerticalOffset);
    }

    private void RenderEpisodeLayout(double? anchor)
    {
        if (loadedEpisodes.Length == 0)
        {
            ReplaceEpisodeRows([], anchor);
            return;
        }
        if (EpisodeLayoutPicker.SelectedIndex != 1)
        {
            ReplaceEpisodeRows(loadedEpisodes.Select(item => BuildEpisode(item)), anchor);
            return;
        }
        const double gap = 12;
        const double minimumCardWidth = 184;
        var grid = new Grid { ColumnSpacing = gap, RowSpacing = gap };
        var cards = loadedEpisodes.Select(item => BuildEpisode(item, gridCard: true)).ToArray();
        foreach (var card in cards) grid.Children.Add(card);
        void ArrangeColumns(double width)
        {
            var columns = Math.Clamp((int)((width + gap) / (minimumCardWidth + gap)), 1, 4);
            if (columns == grid.ColumnDefinitions.Count) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var column = 0; column < columns; column++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var index = 0; index < cards.Length; index++)
            {
                if (index % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(cards[index], index / columns);
                Grid.SetColumn(cards[index], index % columns);
            }
        }
        ArrangeColumns(EpisodeRows.ActualWidth);
        grid.SizeChanged += (_, args) => ArrangeColumns(args.NewSize.Width);
        ReplaceEpisodeRows([grid], anchor);
    }

    private void ReplaceEpisodeRows(IEnumerable<UIElement> episodes, double? anchor)
    {
        var offset = anchor ?? DetailScroll.VerticalOffset;
        var otherContent = DetailScroll.ExtentHeight - EpisodeRows.ActualHeight;
        EpisodeRows.MinHeight = Math.Max(0, offset + DetailScroll.ViewportHeight - otherContent + 2);
        EpisodeRows.Children.Clear();
        foreach (var episode in episodes) EpisodeRows.Children.Add(episode);
        if (anchor.HasValue)
        {
            DetailScroll.UpdateLayout();
            if (Math.Abs(DetailScroll.VerticalOffset - offset) > .5)
                DetailScroll.ChangeView(null, offset, null, true);
        }
        FadeIn(EpisodeRows, .52);
    }

    private Button BuildEpisode(EpisodeCard episode, bool gridCard = false)
    {
        var tile = new Grid { ColumnSpacing = 12 };
        tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var still = new Image { Stretch = Stretch.UniformToFill };
        SetArtwork(still, episode.Artwork);
        var image = new Border { CornerRadius = new CornerRadius(7), Background = ArtworkPlaceholder, Child = still,
            Width = gridCard ? 192 : 140, Height = gridCard ? 108 : 79 };
        var description = new StackPanel { Spacing = 4 };
        var name = episode.Number is int number ? $"{number}. {episode.Name}" : episode.Name;
        description.Children.Add(new TextBlock { Text = name, FontSize = 16, TextWrapping = TextWrapping.Wrap,
            MaxLines = gridCard ? 2 : 0, TextTrimming = gridCard ? TextTrimming.CharacterEllipsis : TextTrimming.None,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (episode.Runtime is > 0)
            description.Children.Add(new TextBlock { Text = $"{episode.Runtime} min", Foreground = new SolidColorBrush(Colors.Silver) });
        description.Children.Add(new TextBlock { Text = episode.Overview ?? "Synopsis unavailable.", TextWrapping = TextWrapping.Wrap,
            MaxLines = gridCard ? 3 : 0, TextTrimming = gridCard ? TextTrimming.CharacterEllipsis : TextTrimming.None });
        FrameworkElement body;
        if (gridCard) body = new StackPanel { Spacing = 7, Children =
            { new Viewbox { Stretch = Stretch.Uniform, Child = image }, description } };
        else
        {
            Grid.SetColumn(description, 1);
            tile.Children.Add(image);
            tile.Children.Add(description);
            body = tile;
        }
        var button = new Button { Content = body, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = gridCard ? VerticalAlignment.Top : VerticalAlignment.Center,
            Padding = new Thickness(gridCard ? 9 : 10) };
        if (gridCard && episode.Overview is { Length: > 0 } synopsis) ToolTipService.SetToolTip(button, synopsis);
        var title = episode.Playback;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Play {name}");
        button.Click += async (_, _) => await OpenPlayerAsync(title, history.FirstOrDefault(item => item.Title.PlaybackKey == title.PlaybackKey));
        return button;
    }
}
