using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record ShelfSource(string Key, string Label, string Route, string? Type);
    private sealed record LoadedPage(UIElement[] Rows, Movie[] Highlights, string Status)
    {
        public double Offset { get; set; }
        public int Spotlight { get; set; }
        public DateTimeOffset RefreshedAt { get; init; } = DateTimeOffset.UtcNow;
    }
    private readonly Dictionary<string, LoadedPage> loadedPages = [];

    private sealed class ShelfPosition
    {
        public double Offset { get; set; }
    }

    private ItemsRepeater CreateCatalogShelves(CatalogShelf[] shelves)
    {
        var rows = shelves.Where(shelf => shelf.Titles.Length > 0 ||
            OptionalShelves.Any(optional => optional.Key == shelf.Source.Key)).ToArray();
        var positions = rows.Select(_ => new ShelfPosition()).ToArray();
        var repeater = new ItemsRepeater
        {
            ItemsSource = rows, ItemTemplate = (DataTemplate)Root.Resources["ShelfCardTemplate"],
            Layout = new StackLayout { Spacing = 28 }, VerticalCacheLength = .5
        };
        repeater.ElementPrepared += (_, args) =>
        {
            var row = rows[args.Index];
            ((ContentControl)args.Element).Content = CreateShelf(row.Source.Label, row.Titles,
                source: row.Source, position: positions[args.Index]);
        };
        repeater.ElementClearing += (_, args) => ((ContentControl)args.Element).Content = null;
        return repeater;
    }

    private static readonly (string Key, string Label)[] OptionalShelves =
    [
        ("masterpieces", "Top Rated Masterpieces"), ("action", "Action & Adrenaline"),
        ("binge", "Binge-worthy TV Series"), ("scifi", "Sci-Fi & Future Realms"),
        ("korean", "Korean"), ("japanese", "Japanese"), ("chinese", "Chinese"), ("british", "British"),
        ("period", "Period"), ("crime", "Crime"), ("anime", "Anime")
    ];

    private void RememberLoadedPage()
    {
        if (!loadedPages.TryGetValue(destination, out var page)) return;
        page.Offset = CatalogView.VerticalOffset;
        page.Spotlight = highlight;
    }

    private async Task<ShelfSource[]> PageSourcesAsync(string tab, CancellationToken cancellation, bool refresh)
    {
        ShelfSource Source(string label, string route, string? type) => new(route, label, route, type);
        if (tab == "New & Popular")
            return [Source("Trending this week", "trending/all/week", null),
                    Source("Now playing", "movie/now_playing", "movie"), Source("On TV now", "tv/on_the_air", "tv")];
        if (tab is not ("Series" or "Films"))
            return [Source("Trending this week", "trending/all/week", null), Source("Popular films", "movie/popular", "movie"),
                    Source("Popular series", "tv/popular", "tv"), Source("New releases", "movie/now_playing", "movie")];

        var tv = tab == "Series";
        var type = tv ? "tv" : "movie";
        var suffix = tv ? " Series" : " Films";
        var sources = new List<ShelfSource> { Source(tv ? "Popular series" : "Popular films", $"{type}/popular", type) };
        string Discover(string query) => $"discover/{type}?include_adult=false&{query}";
        var hidden = settings.HiddenShelves.ToHashSet();
        foreach (var (key, label) in OptionalShelves)
        {
            if (hidden.Contains(key)) continue;
            var name = key is "masterpieces" or "binge" ? label : label + suffix;
            var route = key switch
            {
                "masterpieces" => $"{type}/top_rated",
                "action" => Discover(tv ? "with_genres=10759" : "with_genres=28%7C12"),
                "binge" => "discover/tv?sort_by=popularity.desc&vote_average.gte=7.5&vote_count.gte=100",
                "scifi" => Discover(tv ? "with_genres=10765" : "with_genres=878"),
                "korean" => Discover("with_origin_country=KR"),
                "japanese" => Discover("with_origin_country=JP"),
                "chinese" => Discover("with_original_language=zh"),
                "british" => Discover("with_origin_country=GB"),
                "crime" => Discover("with_genres=80"),
                "anime" => Discover("with_genres=16&with_original_language=ja"),
                _ => ""
            };
            if (key == "period")
            {
                var keywords = "";
                try { keywords = await catalog.PeriodKeywordsAsync(cancellation, refresh); }
                catch (HttpRequestException) when (!refresh) { }
                if (keywords.Length > 0) route = Discover($"with_keywords={keywords}");
                else if (!tv) route = Discover("with_genres=36");
            }
            sources.Add(new ShelfSource(key, name, route, key == "binge" ? "tv" : type));
        }
        return sources.ToArray();
    }

    private async Task OpenShelfAsync(string title, Movie[] items, ShelfSource? source, int? collectionId = null,
        string? returnPage = null, bool refresh = false)
    {
        if (!await ExitSearchViewAsync()) return;
        var from = returnPage ?? destination;
        RememberLoadedPage();
        CloseDetails();
        ClosePlayer();
        CloseTrailer();
        var token = BeginCatalogRequest();
        SelectDestination("Category");
        refreshPage = () => OpenShelfAsync(title, items, source, collectionId, from, refresh: true);
        SettingsPage.Visibility = Visibility.Collapsed;
        LibraryHeader.Visibility = Visibility.Collapsed;
        SetCatalogLoading(null);
        personalShelves = null;
        Shelves.Children.Clear();
        SetStatus("");
        CatalogView.ChangeView(null, 0, null, true);
        var back = new Button();
        LucideMotion.SetButton(back, "ArrowLeft", "Back");
        back.Click += async (_, _) =>
        {
            if (from == SearchLanding || collectionId.HasValue)
            {
                Search.Text = "";
                OpenSearchLanding();
            }
            else await BrowseAsync(loadedPages.ContainsKey(from) || from == Library ? from : Home);
        };
        Shelves.Children.Add(back);
        Shelves.Children.Add(Heading(title));
        var tiles = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 169, ItemHeight = 265 };
        Shelves.Children.Add(tiles);
        var seen = new HashSet<string>();
        void Append(Movie[] titles)
        {
            var delay = 0;
            foreach (var movie in titles)
            {
                if (!seen.Add(movie.TitleKey)) continue;
                var tile = new Grid { Children = { Card(movie) } };
                tiles.Children.Add(tile);
                AnimateSearchElement(tile, Math.Min(delay++, 10) * 20);
            }
        }
        if (collectionId.HasValue || (refresh && source is { Route.Length: > 0 } && catalog.IsConnected))
        {
            if (!catalog.IsConnected)
            {
                SetStatus("Connect TMDB in Settings to load this collection.");
                return;
            }
            SetCatalogLoading(SkeletonLayout.Search);
            try
            {
                var load = collectionId is { } id
                    ? catalog.CollectionAsync(id, token, refresh)
                    : catalog.TitlesAsync(source!.Route, source.Type, token, refresh: true);
                items = await Skeletons.WithMinimumAsync(load, token);
                if (token.IsCancellationRequested) return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { if (!token.IsCancellationRequested) SetStatus(ex.Message); }
            finally { if (!token.IsCancellationRequested) SetCatalogLoading(null); }
        }
        Append(items);
        if (source is null || source.Route.Length == 0) return;
        var more = new Button { Content = "Load more" };
        Shelves.Children.Add(more);
        var page = 1;
        more.Click += async (_, _) =>
        {
            more.IsEnabled = false;
            try
            {
                var separator = source.Route.Contains('?') ? "&" : "?";
                var next = await catalog.TitlesAsync($"{source.Route}{separator}page={page + 1}", source.Type, token);
                if (token.IsCancellationRequested) return;
                var count = seen.Count;
                Append(next);
                page++;
                if (seen.Count == count) more.Visibility = Visibility.Collapsed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) SetStatus(ex.Message); }
            finally { more.IsEnabled = true; }
        };
        await Task.CompletedTask;
    }
}
