using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Nightframe;

public sealed partial class MainWindow
{
    private const string SearchLanding = "Search";
    private int searchTransition;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? searchExit;
    private string searchReturn = Home;

    private bool InSearchView => destination is SearchLanding or "";

    private async Task<bool> ExitSearchViewAsync()
    {
        var revision = ++searchTransition;
        searchExit?.Stop();
        if (!InSearchView || !MotionEnabled || Shelves.Children.Count == 0 ||
            CatalogView.Visibility != Visibility.Visible) return true;
        var subtree = Shelves;
        var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = 0, Duration = TimeSpan.FromMilliseconds(135),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
                { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn }
        };
        var transition = new Microsoft.UI.Xaml.Media.Animation.Storyboard { Children = { fade } };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, subtree);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
        searchExit = transition;
        transition.Begin();
        await Task.Delay(135);
        transition.Stop();
        return revision == searchTransition;
    }
    private sealed record CollectionShortcut(int Id, int LeadFilm, string Title, string Initials, params string[] Aliases)
    {
        public string PlaybackTitle => Title + " Collection";
    }

    private static readonly CollectionShortcut[] DiscoveryCollections =
    [
        new(1241, 671, "Harry Potter", "HP", "wizarding world"),
        new(119, 120, "The Lord of the Rings", "LOTR", "lord of the rings", "lotr"),
        new(121938, 49051, "The Hobbit", "TH", "hobbit"),
        new(8650, 1858, "Transformers", "TF"),
        new(10, 11, "Star Wars", "SW"),
        new(328, 329, "Jurassic Park", "JP", "jurassic world"),
        new(295, 22, "Pirates of the Caribbean", "POTC"),
        new(87359, 954, "Mission: Impossible", "MI", "mission impossible"),
        new(9485, 9799, "Fast & Furious", "F&F", "fast and furious"),
        new(404609, 245891, "John Wick", "JW"),
        new(131635, 70160, "The Hunger Games", "HG", "hunger games"),
        new(2344, 603, "The Matrix", "TM", "matrix")
    ];

    private static CollectionShortcut? ResolveCollection(string query) =>
        DiscoveryCollections.FirstOrDefault(item =>
            item.Title.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            item.PlaybackTitle.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            item.Aliases.Contains(query, StringComparer.OrdinalIgnoreCase));

    private static object[] BuiltInSuggestions(string query) => UniverseShortcuts
        .Where(item => item.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        .Cast<object>()
        .Concat(DiscoveryCollections.Where(item => item.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase)))
        .Take(6).ToArray();

    private void SearchFocused(object sender, RoutedEventArgs args)
    {
        if (destination is SearchLanding or "" || DetailOverlay.Visibility == Visibility.Visible) return;
        Search.Text = "";
        OpenSearchLanding();
    }

    private void OpenSearchLanding() => ShowSearchLanding(refresh: false);

    private void ShowSearchLanding(bool refresh)
    {
        if (destination == SearchLanding && !refresh) return;
        if (!InSearchView) searchReturn = destination is Home or "Series" or "Films" or "New & Popular" or Library or PersonalPage ? destination : Home;
        searchTransition++;
        searchExit?.Stop();
        RememberLoadedPage();
        CloseDetails();
        ClosePlayer();
        CloseTrailer();
        BeginCatalogRequest();
        SelectDestination(SearchLanding);
        refreshPage = () => { ShowSearchLanding(refresh: true); return Task.CompletedTask; };
        SettingsPage.Visibility = Visibility.Collapsed;
        LibraryHeader.Visibility = Visibility.Collapsed;
        personalShelves = null;
        Shelves.Children.Clear();
        SetCatalogLoading(null);
        SetStatus("");
        Search.IsSuggestionListOpen = false;
        if (!refresh && loadedPages.TryGetValue(SearchLanding, out var saved))
        {
            foreach (var row in saved.Rows) Shelves.Children.Add(row);
            AnimateSearchElement(Shelves, 0);
            if (saved.Rows.LastOrDefault() is VariableSizedWrapGrid cachedGrid)
                for (var index = 0; index < cachedGrid.Children.Count; index++)
                    if (cachedGrid.Children[index] is FrameworkElement tile)
                        AnimateSearchElement(tile, Math.Min(index, 10) * 18);
            CatalogView.ChangeView(null, saved.Offset, null, true);
            return;
        }
        CatalogView.ChangeView(null, 0, null, true);
        var heading = new TextBlock { Text = "Explore collections", FontSize = 35 };
        AnimateSearchElement(Shelves, 0);
        Shelves.Children.Add(heading);
        AnimateSearchElement(heading, 0);
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 218, ItemHeight = 151 };
        Shelves.Children.Add(grid);
        var artworkJobs = new List<(CollectionShortcut? Collection, int Company, Image Background, Image Logo)>();
        void AddTile(string label, string initials, Func<Task> open, CollectionShortcut? collection, int company)
        {
            var index = grid.Children.Count;
            var art = new Image { Stretch = Stretch.UniformToFill };
            var logo = new Image { Width = 128, Height = 52, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
            var gradient = new Rectangle
            {
                Fill = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(136, 12, 19, 21) },
                        new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(242, 8, 15, 18) }
                    }
                }
            };
            var content = new Grid
            {
                Width = 205, Height = 137, CornerRadius = new CornerRadius(9), Background = ArtworkPlaceholder,
                Children = { art, gradient }
            };
            var copy = new StackPanel { Padding = new Thickness(12, 6, 10, 9), VerticalAlignment = VerticalAlignment.Bottom, Spacing = 3 };
            var brand = new Grid { Height = 53 };
            brand.Children.Add(new TextBlock { Text = initials, FontSize = 25, Foreground = new SolidColorBrush(Colors.LightGoldenrodYellow), VerticalAlignment = VerticalAlignment.Center });
            brand.Children.Add(logo);
            logo.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                if (brand.Children[0] is TextBlock mark) mark.Visibility = logo.Source is null ? Visibility.Visible : Visibility.Collapsed;
            });
            copy.Children.Add(brand);
            copy.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            content.Children.Add(copy);
            var tile = new Button
            {
                Content = content, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = null,
                ContextFlyout = CatalogSurfaceMenu()
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, label);
            tile.Click += async (_, _) => await open();
            var slot = new Border { Child = tile };
            grid.Children.Add(slot);
            AnimateSearchElement(slot, Math.Min(index, 10) * 25);
            artworkJobs.Add((collection, company, art, logo));
        }

        AddTile("Marvel Cinematic Universe", "MARVEL", () => OpenUniverseAsync(MarvelShortcut), null, 420);
        AddTile("DC Cinematic Universes", "DC", () => OpenUniverseAsync(DcShortcut), null, 9993);
        foreach (var collection in DiscoveryCollections)
            AddTile(collection.Title, collection.Initials, () => OpenDiscoveryCollectionAsync(collection), collection, 0);
        var page = new LoadedPage(Shelves.Children.ToArray(), [], "");
        loadedPages[SearchLanding] = page;
        if (catalog.IsConnected) _ = LoadDiscoveryArtAsync(page, artworkJobs);
    }

    private async Task LoadDiscoveryArtAsync(LoadedPage page,
        List<(CollectionShortcut? Collection, int Company, Image Background, Image Logo)> jobs)
    {
        using var slots = new SemaphoreSlim(6);
        async Task LoadArt((CollectionShortcut? Collection, int Company, Image Background, Image Logo) job)
        {
            await slots.WaitAsync();
            try
            {
                if (loadedPages.GetValueOrDefault(SearchLanding) != page) return;
                if (job.Collection is not { } collection)
                {
                    var logo = await catalog.CompanyLogoAsync(job.Company, CancellationToken.None);
                    if (loadedPages.GetValueOrDefault(SearchLanding) == page) SetArtwork(job.Logo, logo);
                    return;
                }
                var info = catalog.CollectionPreviewAsync(collection.Id, CancellationToken.None);
                var wordmark = catalog.FilmLogoAsync(collection.LeadFilm, CancellationToken.None);
                await Task.WhenAll(info, wordmark);
                if (loadedPages.GetValueOrDefault(SearchLanding) != page) return;
                SetArtwork(job.Background, info.Result.TileArtwork);
                SetArtwork(job.Logo, wordmark.Result);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or OperationCanceledException) { }
            finally { slots.Release(); }
        }
        await Task.WhenAll(jobs.Select(LoadArt));
    }

    private Task OpenDiscoveryCollectionAsync(CollectionShortcut collection) =>
        OpenShelfAsync(collection.PlaybackTitle, [], null, collection.Id);
}
