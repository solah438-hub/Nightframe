using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Text.Json;

namespace Nightframe;

public sealed partial class MainWindow
{
    private const string Home = "Home";
    private const string Library = "My Nightframe";
    private string destination = Home;
    private Movie[] highlights = [];
    private int highlight;
    private CancellationTokenSource? detailWork;
    private CancellationTokenSource? seasonWork;
    private CancellationTokenSource? suggestionWork;

    private sealed record WatchProgress(Movie Title, double Position, long Duration, DateTimeOffset Updated,
        string? Identity = null, bool Watched = false);
    private List<WatchProgress> history = [];
    private DateTimeOffset historySaved;
    private WatchProgress? resume;
    private StackPanel? personalShelves;
    private string HistoryFile => Path.Combine(stateDirectory, "playback.json");

    private void LoadHistory()
    {
        try { history = JsonSerializer.Deserialize<List<WatchProgress>>(File.ReadAllText(HistoryFile)) ?? []; }
        catch (IOException) { }
        catch (JsonException) { }
    }

    private static void SaveList<T>(string path, List<T> entries)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(entries));
        File.Move(path + ".tmp", path, true);
    }

    private void RecordProgress(WatchProgress checkpoint, bool force = false)
    {
        if (checkpoint.Duration < 1000 || (!force && DateTimeOffset.UtcNow - historySaved < TimeSpan.FromSeconds(4))) return;
        historySaved = checkpoint.Updated;
        history.RemoveAll(row => row.Title.PlaybackKey == checkpoint.Title.PlaybackKey);
        history.Insert(0, checkpoint);
        try { SaveList(HistoryFile, history); }
        catch (IOException) { }
    }

    private async void HomeClicked(object sender, RoutedEventArgs args) => await BrowseAsync();

    private async void NavClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Content: string label }) await BrowseAsync(label);
    }

    private void SelectDestination(string label)
    {
        destination = label;
        foreach (var button in Navigation.Children.OfType<Button>())
        {
            var isActive = Equals(button.Content, label);
            button.Foreground = new SolidColorBrush(isActive
                ? Windows.UI.Color.FromArgb(255, 235, 194, 130) : Colors.White);
            button.FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private async Task BrowseAsync(string label = Home)
    {
        if (!await ExitSearchViewAsync()) return;
        RememberLoadedPage();
        ClosePlayer();
        CloseDetails();
        CloseTrailer();
        SettingsPage.Visibility = Visibility.Collapsed;
        suggestionWork?.Cancel();
        Search.Text = "";
        Search.ItemsSource = null;
        var token = BeginCatalogRequest();
        var cacheEpoch = NightframeCache.Epoch;
        SelectDestination(label);
        LibraryHeader.Visibility = label == Library ? Visibility.Visible : Visibility.Collapsed;
        highlights = [];
        highlight = 0;
        if (label == Home && !loadedPages.ContainsKey(label)) ShowFeaturedTitle(null);
        Hero.Visibility = label == Home ? Visibility.Visible : Visibility.Collapsed;
        Shelves.Children.Clear();
        personalShelves = label is Home or Library ? new StackPanel { Spacing = 22 } : null;
        if (personalShelves is not null) Shelves.Children.Add(personalShelves);
        RenderPersonalShelves();
        SetStatus("");
        CatalogView.ChangeView(null, 0, null, true);
        SetCatalogLoading(null);

        if (label == PersonalPage)
        {
            await OpenPersonalPageAsync(token);
            return;
        }
        if (label == Library) return;
        if (loadedPages.TryGetValue(label, out var existing) &&
            DateTimeOffset.UtcNow - existing.RefreshedAt < TimeSpan.FromHours(24))
        {
            highlights = existing.Highlights;
            highlight = Math.Clamp(existing.Spotlight, 0, Math.Max(0, highlights.Length - 1));
            if (label == Home) ShowFeaturedTitle(highlights.ElementAtOrDefault(highlight));
            foreach (var row in existing.Rows) Shelves.Children.Add(row);
            SetStatus(existing.Status);
            CatalogView.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => { if (!token.IsCancellationRequested) CatalogView.ChangeView(null, existing.Offset, null, true); });
            return;
        }
        if (!catalog.IsConnected)
        {
            if (label is Home or "Films") AddShelf(Shelves, "Films to try", Demo);
            SetStatus("Connect TMDB in Settings to browse films and series.");
            SaveLoadedPage(label);
            return;
        }

        var pageKey = CatalogPageKey(label);
        var shownSnapshot = false;
        try
        {
            var snapshot = await ReadCatalogPageAsync(pageKey, token);
            if (token.IsCancellationRequested) return;
            if (snapshot is not null)
            {
                RenderCatalogPage(label, snapshot.Shelves);
                SaveLoadedPage(label, snapshot.RefreshedAt);
                shownSnapshot = true;
                if (DateTimeOffset.UtcNow - snapshot.RefreshedAt < TimeSpan.FromHours(24)) return;
            }
            else SetCatalogLoading(label == Home ? SkeletonLayout.Home : SkeletonLayout.Shelf);
            var sources = await PageSourcesAsync(label, token);
            var rows = await Task.WhenAll(sources.Select(async source =>
            {
                if (source.Route.Length == 0) return (source, Array.Empty<Movie>(), (string?)null);
                try { return (source, await catalog.TitlesAsync(source.Route, source.Type, token), (string?)null); }
                catch (HttpRequestException ex) { return (source, Array.Empty<Movie>(), ex.Message); }
            }));
            if (token.IsCancellationRequested) return;
            var shelves = rows.Select(row => new CatalogShelf(row.source, row.Item2)).ToArray();
            var now = DateTimeOffset.UtcNow;
            if (rows.All(row => row.Item2.Length == 0))
            {
                if (!shownSnapshot) SetStatus(rows.FirstOrDefault().Item3 ?? "No titles are available.");
                return;
            }
            if (!shownSnapshot)
            {
                RenderCatalogPage(label, shelves);
                if (cacheEpoch == NightframeCache.Epoch) SaveLoadedPage(label, now);
            }
            else if (rows.All(row => row.Item3 is null))
            {
                // Keep the currently displayed shelves and scroll positions until the next visit.
                loadedPages.Remove(label);
            }
            if (rows.All(row => row.Item3 is null))
                await NightframeCache.SavePageAsync(pageKey, JsonSerializer.SerializeToUtf8Bytes(new CatalogPage(shelves, now)), cacheEpoch);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested && !shownSnapshot) SetStatus(ex.Message); }
        finally { if (!token.IsCancellationRequested) SetCatalogLoading(null); }
    }

    private sealed record CatalogShelf(ShelfSource Source, Movie[] Titles);
    private sealed record CatalogPage(CatalogShelf[] Shelves, DateTimeOffset RefreshedAt);
    private string CatalogPageKey(string label) => "shelves/v1/" + label + "/" +
        (label is "Films" or "Series" ? string.Join(",", settings.HiddenShelves.Order()) : "");

    private static async Task<CatalogPage?> ReadCatalogPageAsync(string key, CancellationToken token)
    {
        try
        {
            var data = await NightframeCache.ReadPageAsync(key, token);
            return data is null ? null : JsonSerializer.Deserialize<CatalogPage>(data);
        }
        catch (JsonException) { return null; }
    }

    private void RenderCatalogPage(string label, CatalogShelf[] rows)
    {
        if (label == Home)
        {
            highlights = rows.SelectMany(row => row.Titles).Where(title => title.BackdropUri is not null)
                .DistinctBy(title => title.TitleKey).Take(6).ToArray();
            ShowFeaturedTitle(highlights.FirstOrDefault());
        }
        foreach (var row in rows) AddShelf(Shelves, row.Source.Label, row.Titles, source: row.Source);
    }

    private void SaveLoadedPage(string label, DateTimeOffset? refreshedAt = null)
    {
        loadedPages[label] = new LoadedPage(Shelves.Children.Where(row => row != personalShelves).ToArray(),
            highlights, Status.Text) { RefreshedAt = refreshedAt ?? DateTimeOffset.UtcNow };
    }

    private async void SearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        suggestionWork?.Cancel();
        suggestionWork?.Dispose();
        suggestionWork = new CancellationTokenSource();
        var token = suggestionWork.Token;
        var query = sender.Text.Trim();
        if (query.Length == 0)
        {
            sender.ItemsSource = null;
            OpenSearchLanding();
            return;
        }
        var universe = ResolveUniverse(query);
        var collection = ResolveCollection(query);
        sender.ItemsSource = universe is not null ? new[] { universe } :
            collection is not null ? new[] { collection } : BuiltInSuggestions(query);
        if (universe is not null || collection is not null) return;
        if (query.Length < 2 || !catalog.IsConnected) return;
        try
        {
            await Task.Delay(325, token);
            var results = await catalog.SearchAsync(query, token);
            if (!token.IsCancellationRequested && sender.Text.Trim() == query)
                sender.ItemsSource = BuiltInSuggestions(query).Concat(results.Take(7)).ToArray();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
    }

    private async void SearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        suggestionWork?.Cancel();
        sender.ItemsSource = null;
        if (args.ChosenSuggestion is UniverseShortcut shortcut) { await OpenUniverseAsync(shortcut); return; }
        if (args.ChosenSuggestion is CollectionShortcut franchise) { await OpenDiscoveryCollectionAsync(franchise); return; }
        if (args.ChosenSuggestion is Movie chosen) { await ShowMovieAsync(chosen); return; }
        await SearchCatalogAsync(args.QueryText);
    }

    private async void SearchClicked(object sender, RoutedEventArgs args) => await SearchCatalogAsync(Search.Text);

    private async Task SearchCatalogAsync(string text)
    {
        suggestionWork?.Cancel();
        Search.ItemsSource = null;
        var query = text.Trim();
        if (query.Length == 0) { OpenSearchLanding(); return; }
        if (ResolveUniverse(query) is { } shortcut) { await OpenUniverseAsync(shortcut); return; }
        if (ResolveCollection(query) is { } collection) { await OpenDiscoveryCollectionAsync(collection); return; }
        if (!await ExitSearchViewAsync()) return;
        if (!InSearchView) searchReturn = destination is Home or "Series" or "Films" or "New & Popular" or Library or PersonalPage ? destination : Home;
        RememberLoadedPage();
        ClosePlayer();
        CloseDetails();
        CloseTrailer();
        SettingsPage.Visibility = Visibility.Collapsed;
        SelectDestination("");
        LibraryHeader.Visibility = Visibility.Collapsed;
        var token = BeginCatalogRequest();
        Hero.Visibility = Visibility.Collapsed;
        Shelves.Children.Clear();
        personalShelves = null;
        SetCatalogLoading(null);
        CatalogView.ChangeView(null, 0, null, true);
        SetStatus("");
        SetCatalogLoading(SkeletonLayout.Search);
        try
        {
            var connected = catalog.IsConnected;
            var lookup = connected ? catalog.SearchResultsAsync(query, token) : Task.FromResult(
                Demo.Where(title => title.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray());
            var matches = await Skeletons.WithMinimumAsync(lookup, token);
            if (token.IsCancellationRequested) return;
            AddSearchResults(query, matches);
            SetStatus(!connected ? "Connect TMDB in Settings to search the full catalog." :
                matches.Length == 0 ? "No films or series found." : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) SetStatus(ex.Message); }
        finally { if (!token.IsCancellationRequested) SetCatalogLoading(null); }
    }

    private void SetCatalogLoading(SkeletonLayout? layout)
    {
        SetSkeleton(CatalogLoading, layout, Hero.Height);
        Hero.Visibility = layout is null && destination == Home ? Visibility.Visible : Visibility.Collapsed;
        Shelves.Visibility = layout is null ? Visibility.Visible : Visibility.Collapsed;
        if (layout == SkeletonLayout.Search) AnimateSearchElement(CatalogLoading, 0);
        if (layout is null && destination.Length > 0) FadeIn(Shelves, .68);
    }

    private async void ReloadCacheClicked(object sender, RoutedEventArgs args)
    {
        ReloadCacheButton.IsEnabled = false;
        SetStatus("");
        SetCatalogLoading(SkeletonLayout.Shelf);
        try
        {
            await Task.WhenAll(NightframeCache.ReloadAsync(), Task.Delay(380));
            loadedPages.Clear();
            if (destination != Library) return;
            await BrowseAsync(Library);
            SetStatus("Cache refreshed. Catalog pages and artwork will update as you open them.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (destination == Library)
            {
                SetCatalogLoading(null);
                SetStatus("The cache could not be refreshed. Try again after closing any other Nightframe window.");
            }
        }
        finally { ReloadCacheButton.IsEnabled = true; }
    }

    private async Task RefreshCatalogCacheIfDueAsync()
    {
        try
        {
            if (await NightframeCache.RefreshDueAsync() && catalog.IsConnected)
                _ = RefreshSavedCatalogAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the current view usable and retry at the next scheduled check.
        }
    }

    private async Task RefreshSavedCatalogAsync()
    {
        var epoch = NightframeCache.Epoch;
        foreach (var label in new[] { Home, "Series", "Films", "New & Popular" })
        {
            if (epoch != NightframeCache.Epoch) return;
            var key = CatalogPageKey(label);
            try
            {
                var existing = await ReadCatalogPageAsync(key, CancellationToken.None);
                if (existing is null || DateTimeOffset.UtcNow - existing.RefreshedAt < TimeSpan.FromHours(24)) continue;
                var sources = await PageSourcesAsync(label, CancellationToken.None);
                var shelves = await Task.WhenAll(sources.Select(async source => new CatalogShelf(source, source.Route.Length == 0
                    ? [] : await catalog.TitlesAsync(source.Route, source.Type, CancellationToken.None))));
                if (shelves.Any(shelf => shelf.Titles.Length > 0))
                    await NightframeCache.SavePageAsync(key,
                        JsonSerializer.SerializeToUtf8Bytes(new CatalogPage(shelves, DateTimeOffset.UtcNow)), epoch);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException) { }
        }
    }

    private void SetSkeleton(ContentControl host, SkeletonLayout? layout, double height = 360)
    {
        host.Content = layout is { } kind ? Skeletons.Create(kind, height, MotionEnabled) : null;
        host.Visibility = layout is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddSearchResults(string query, Movie[] matches)
    {
        var heading = Heading($"Results for “{query}”");
        Shelves.Children.Add(heading);
        AnimateSearchElement(heading, 0);
        var genres = new (string Label, int[] Codes)[]
        {
            ("All genres", []), ("Action & adventure", [28, 12, 10759]), ("Animation", [16]),
            ("Comedy", [35]), ("Crime", [80]), ("Documentary", [99]), ("Drama", [18]), ("Family", [10751]),
            ("Horror", [27]), ("Mystery", [9648]), ("Romance", [10749]), ("Sci-fi & fantasy", [878, 14, 10765]),
            ("Thriller", [53])
        };
        var types = SearchFilter("Format", ["Films and series", "Films", "Series"]);
        var genre = SearchFilter("Genre", genres.Select(item => item.Label));
        var year = SearchFilter("Year", new[] { "Any year" }.Concat(matches.Select(item => item.Year)
            .Where(value => value.Length == 4).Distinct().OrderDescending()));
        var rating = SearchFilter("Rating", ["Any rating", "6+", "7+", "8+", "9+"]);
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { types, genre, year, rating } };
        Shelves.Children.Add(new ScrollViewer
        {
            Content = filters, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled
        });
        var results = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 169, ItemHeight = 265 };
        var empty = new TextBlock { Text = "No titles match these filters.", Visibility = Visibility.Collapsed };
        Shelves.Children.Add(results);
        Shelves.Children.Add(empty);
        void Render()
        {
            var genreCodes = genres[Math.Max(0, genre.SelectedIndex)].Codes;
            var selectedYear = year.SelectedItem as string;
            var minimum = rating.SelectedIndex > 0 ? rating.SelectedIndex + 5 : 0;
            var filtered = matches.Where(title =>
                (types.SelectedIndex <= 0 || title.IsSeries == (types.SelectedIndex == 2)) &&
                (genreCodes.Length == 0 || (title.GenreIds ?? []).Intersect(genreCodes).Any()) &&
                (year.SelectedIndex <= 0 || title.Year == selectedYear) && title.Rating >= minimum).ToArray();
            results.Children.Clear();
            empty.Visibility = filtered.Length == 0 && matches.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (var index = 0; index < filtered.Length; index++)
            {
                var tile = new Grid { Children = { Card(filtered[index]) } };
                results.Children.Add(tile);
                AnimateSearchElement(tile, Math.Min(index, 10) * 24 + 30);
            }
        }
        foreach (var filter in new[] { types, genre, year, rating }) filter.SelectionChanged += (_, _) => Render();
        Render();
    }

    private static ComboBox SearchFilter(string label, IEnumerable<string> options)
    {
        var box = new ComboBox { Header = label, ItemsSource = options.ToArray(), SelectedIndex = 0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, $"Filter by {label.ToLowerInvariant()}");
        return box;
    }

    private void AnimateSearchElement(FrameworkElement element, int delay)
    {
        if (!MotionEnabled) return;
        var translate = new TranslateTransform { Y = 12 };
        element.RenderTransform = translate;
        element.Opacity = 0;
        var duration = TimeSpan.FromMilliseconds(255);
        var start = TimeSpan.FromMilliseconds(delay);
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, BeginTime = start };
        var motion = new DoubleAnimation
        {
            From = 12, To = 0, Duration = duration, BeginTime = start,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        Storyboard.SetTarget(motion, translate);
        Storyboard.SetTargetProperty(motion, "Y");
        new Storyboard { Children = { fade, motion } }.Begin();
    }

    private void PreviousHeroClicked(object sender, RoutedEventArgs args) => MoveHero(-1);
    private void NextHeroClicked(object sender, RoutedEventArgs args) => MoveHero(1);

    private void MoveHero(int steps)
    {
        if (highlights.Length == 0) return;
        highlight = (highlight + steps + highlights.Length) % highlights.Length;
        ShowFeaturedTitle(highlights[highlight]);
    }

    private int heroRevision;
    private Storyboard? heroTransition;

    private async void ShowFeaturedTitle(Movie? movie)
    {
        var revision = ++heroRevision;
        if (movie is not null && featured?.TitleKey == movie.TitleKey && HeroImage.Source is not null)
        {
            HeroControls.Visibility = highlights.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            HeroIndex.Text = $"{highlight + 1} / {highlights.Length}";
            return;
        }
        ImageSource? incoming = null;
        if (movie?.BackdropUri is { } uri)
        {
            try { incoming = await LoadArtworkAsync(uri); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or System.Runtime.InteropServices.COMException) { }
        }
        if (revision != heroRevision || destination != Home) return;
        var same = featured?.TitleKey == movie?.TitleKey && HeroImage.Source is not null && incoming is not null;
        featured = movie;
        HeroTitle.Text = movie?.Title ?? "Nightframe";
        HeroOverview.Text = movie?.Overview ?? "Find your next film or series.";
        HeroMeta.Text = movie is null ? "" : TitleMeta(movie);
        HeroAction.Content = movie is null ? "Explore a film" : "More details";
        HeroControls.Visibility = highlights.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        HeroIndex.Text = highlights.Length > 0 ? $"{highlight + 1} / {highlights.Length}" : "";
        if (same) return;
        if (!MotionEnabled)
        {
            heroTransition?.Stop();
            HeroPrevious.Source = null;
            HeroImage.Source = incoming;
            return;
        }
        var outgoing = HeroImage.Source ?? HeroPrevious.Source;
        heroTransition?.Stop();
        HeroPrevious.Source = outgoing;
        HeroImage.Source = incoming;
        var transform = new TranslateTransform();
        HeroCopy.RenderTransform = transform;
        heroTransition = new Storyboard();
        void Animate(DependencyObject target, string property, double from, double to, int time, int delay = 0)
        {
            var timeline = new DoubleAnimation
            {
                From = from, To = to, Duration = TimeSpan.FromMilliseconds(time), BeginTime = TimeSpan.FromMilliseconds(delay),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            Storyboard.SetTarget(timeline, target);
            Storyboard.SetTargetProperty(timeline, property);
            heroTransition.Children.Add(timeline);
        }
        if (incoming is not null) Animate(HeroImage, "Opacity", 0, 1, 1050);
        else Animate(HeroPrevious, "Opacity", 1, 0, 1050);
        Animate(HeroCopy, "Opacity", .3, 1, 620, 145);
        Animate(transform, "Y", 12, 0, 670, 145);
        heroTransition.Completed += (_, _) => { if (revision == heroRevision) HeroPrevious.Source = null; };
        heroTransition.Begin();
    }

    private async void HeroClicked(object sender, RoutedEventArgs args) => await ShowMovieAsync(featured ?? Movie.Bunny);

    private static string TitleMeta(Movie title) => string.Join("  •  ", new[]
    {
        title.Year, title.IsSeries ? "Series" : "Film",
        title.Runtime > 0 ? $"{title.Runtime} min" : "",
        title.Rating > 0 ? $"Rating {title.Rating:F1}" : "",
        string.Join(", ", title.Genres?.Take(3).Select(genre => genre.Name) ?? [])
    }.Where(piece => piece.Length > 0));

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 21, FontFamily = new FontFamily("ms-appx:///Assets/Fonts/Geist.ttf#Geist"),
        CharacterSpacing = -12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void AddShelf(StackPanel target, string name, IEnumerable<Movie> titles, bool savedProgress = false, ShelfSource? source = null)
    {
        var all = titles.ToArray();
        var cards = savedProgress ? all : all.Take(24).ToArray();
        if (cards.Length == 0)
        {
            if (source is not null && OptionalShelves.Any(item => item.Key == source.Key))
                target.Children.Add(new StackPanel { Spacing = 5, Children =
                { Heading(name), new TextBlock { Text = "No titles available for this shelf." } } });
            return;
        }
        var row = new ItemsRepeater
        {
            ItemsSource = cards,
            ItemTemplate = (DataTemplate)Root.Resources["ShelfCardTemplate"],
            Layout = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 12 },
            HorizontalCacheLength = .75,
            Margin = new Thickness(0, 5, 0, 5)
        };
        var rail = new ScrollViewer
        {
            Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled
        };
        row.ElementPrepared += (_, args) =>
        {
            var title = cards[args.Index];
            var progress = savedProgress ? history.FirstOrDefault(item => item.Title.PlaybackKey == title.PlaybackKey) :
                name == "My List" ? history.FirstOrDefault(item => !item.Watched && item.Title.TitleKey == title.TitleKey) : null;
            ((ContentControl)args.Element).Content = Card(title, progress);
        };
        row.ElementClearing += (_, args) => ((ContentControl)args.Element).Content = null;
        row.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) => ScrollPosterRail(rail, args)), true);

        var bar = new Grid();
        var label = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { Heading(name), LucideMotion.Create("ChevronRight", 17) } },
            Padding = new Thickness(0, 2, 10, 2),
            BorderThickness = new Thickness(0), Background = null
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(label, "View all " + name);
        label.Click += async (_, _) => await OpenShelfAsync(name, all, source);
        bar.Children.Add(label);
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6 };
        foreach (var direction in new[] { -1, 1 })
        {
            var arrow = new Button { Content = LucideMotion.Create(direction < 0 ? "ChevronLeft" : "ChevronRight") };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(arrow, direction < 0 ? $"Previous {name}" : $"Next {name}");
            arrow.Click += (_, _) => rail.ChangeView(Math.Clamp(rail.HorizontalOffset + direction * Math.Max(164, rail.ViewportWidth * .8), 0, rail.ScrollableWidth), null, null);
            arrows.Children.Add(arrow);
        }
        bar.Children.Add(arrows);
        target.Children.Add(new StackPanel { Spacing = 8, Children = { bar, rail } });
    }

    private void ScrollPosterRail(ScrollViewer rail, PointerRoutedEventArgs args)
    {
        var wheel = args.GetCurrentPoint(rail).Properties;
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0) return;
        var change = -wheel.MouseWheelDelta * 1.3;
        if (settings.HorizontalPosterWheel)
        {
            var target = Math.Clamp(rail.HorizontalOffset + change, 0, rail.ScrollableWidth);
            if (Math.Abs(target - rail.HorizontalOffset) > .1)
            {
                args.Handled = true;
                rail.ChangeView(target, null, null);
                return;
            }
        }
        for (var parent = VisualTreeHelper.GetParent(rail); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer vertical || vertical.VerticalScrollMode == ScrollMode.Disabled) continue;
            args.Handled = true;
            vertical.ChangeView(null, Math.Clamp(vertical.VerticalOffset + change, 0, vertical.ScrollableHeight), null);
            return;
        }
    }

    private Button Card(Movie title, WatchProgress? progress = null)
    {
        var cover = new Grid { Height = 211, CornerRadius = new CornerRadius(9), Background = ArtworkPlaceholder };
        var fallback = new TextBlock { Text = title.Title, FontSize = 18, Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Bottom };
        cover.Children.Add(fallback);
        var poster = new Image { Stretch = Stretch.UniformToFill };
        SetArtwork(poster, title.PosterUri);
        cover.Children.Add(poster);
        if (progress is { Watched: false })
            cover.Children.Add(new ProgressBar { Value = Math.Clamp(progress.Position * 100000 / progress.Duration, 0, 100), VerticalAlignment = VerticalAlignment.Bottom });
        var body = new StackPanel { Spacing = 5, Width = 153 };
        body.Children.Add(cover);
        body.Children.Add(new TextBlock { Text = title.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = progress is { Title.IsSeries: true } ? $"S{progress.Title.SeasonNumber} · E{progress.Title.EpisodeNumber}" : title.Year + (title.IsSeries ? " · Series" : ""), FontSize = 12, Foreground = new SolidColorBrush(Colors.Silver) });
        var button = new Button { Content = body, Padding = new Thickness(0), Background = null, BorderThickness = new Thickness(0), RenderTransform = new TranslateTransform() };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, progress?.Title.PlaybackTitle ?? title.Title);
        button.PointerEntered += (_, _) => AnimateCard(button, -4);
        button.PointerExited += (_, _) => AnimateCard(button, 0);
        button.Click += async (_, _) => await ShowMovieAsync(title, progress);
        button.ContextFlyout = TitleContextMenu(title, progress);
        return button;
    }

    private void RenderPersonalShelves()
    {
        if (personalShelves is null) return;
        personalShelves.Children.Clear();
        var unfinished = history.Where(item => !item.Watched).ToArray();
        if (unfinished.Length > 0) AddShelf(personalShelves, "Continue Watching", unfinished.Select(item => item.Title), savedProgress: true);
        else AddEmptyShelf("Continue Watching", "Start a film or episode and find it here.");
        if (watchlist.Count > 0) AddShelf(personalShelves, "My List", watchlist);
        else AddEmptyShelf("My List", "Save films and series from their details panel.");
        if (destination == Library)
        {
            if (history.Count > 0) AddShelf(personalShelves, "Watch History", history.Select(item => item.Title), savedProgress: true);
            else AddEmptyShelf("Watch History", "Films and episodes you’ve watched appear here.");
        }
    }

    private MenuFlyout HistoryActions(WatchProgress entry)
    {
        var menu = new MenuFlyout();
        var restart = new MenuFlyoutItem { Text = "Start over", Icon = LucideMotion.Create("RotateCcw") };
        restart.Click += async (_, _) => await OpenPlayerAsync(entry.Title, restart: true);
        var watched = new MenuFlyoutItem { Text = entry.Watched ? "Mark unwatched" : "Mark watched",
            Icon = LucideMotion.Create(entry.Watched ? "X" : "Check") };
        watched.Click += (_, _) =>
        {
            RecordProgress(entry with { Watched = !entry.Watched, Updated = DateTimeOffset.UtcNow }, force: true);
            RenderPersonalShelves();
        };
        var remove = new MenuFlyoutItem { Text = "Remove from watch history", Icon = LucideMotion.Create("X") };
        remove.Click += (_, _) =>
        {
            history.RemoveAll(item => item.Title.PlaybackKey == entry.Title.PlaybackKey);
            try { SaveList(HistoryFile, history); }
            catch (IOException) { }
            RenderPersonalShelves();
        };
        menu.Items.Add(restart);
        menu.Items.Add(watched);
        menu.Items.Add(remove);
        return menu;
    }

    private void AddEmptyShelf(string name, string message) =>
        personalShelves?.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children = { Heading(name), new TextBlock { Text = message, Foreground = new SolidColorBrush(Colors.Silver), TextWrapping = TextWrapping.Wrap } }
        });

    private void FadeIn(UIElement element, double from)
    {
        if (!MotionEnabled) return;
        var animation = new DoubleAnimation
        {
            From = from, To = 1, Duration = TimeSpan.FromMilliseconds(260),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, element);
        Storyboard.SetTargetProperty(animation, "Opacity");
        new Storyboard { Children = { animation } }.Begin();
    }

    private static Brush ArtworkPlaceholder { get; } = new LinearGradientBrush
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(1, 1),
        GradientStops =
        {
            new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(255, 47, 67, 69) },
            new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(255, 24, 36, 40) }
        }
    };

    private async void SetArtwork(Image image, string? uri)
    {
        var request = $"{NightframeCache.Epoch}|{uri}";
        if (Equals(image.Tag, request)) return;
        image.Tag = request;
        image.Opacity = 0;
        image.Source = null;
        if (uri is null) return;
        try
        {
            var job = LoadArtworkAsync(uri);
            var alreadyDecoded = job.IsCompletedSuccessfully;
            var bitmap = await job;
            if (!Equals(image.Tag, request)) return;
            image.Source = bitmap;
            image.Opacity = 1;
            if (!alreadyDecoded) FadeIn(image, 0);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            if (Equals(image.Tag, request)) image.Tag = null;
        }
    }

    private readonly Dictionary<(int Epoch, string Uri), Task<ImageSource>> decodedArtwork = [];

    private Task<ImageSource> LoadArtworkAsync(string uri)
    {
        var key = (NightframeCache.Epoch, uri);
        if (decodedArtwork.TryGetValue(key, out var existing) && !existing.IsFaulted && !existing.IsCanceled)
            return existing;
        if (decodedArtwork.Count >= 96) decodedArtwork.Remove(decodedArtwork.Keys.First());
        return decodedArtwork[key] = DecodeArtworkAsync(uri);
    }

    private static async Task<ImageSource> DecodeArtworkAsync(string uri)
    {
        var bytes = await NightframeCache.ArtworkAsync(uri);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using var writer = new Windows.Storage.Streams.DataWriter(stream);
        writer.WriteBytes(bytes);
        await writer.StoreAsync();
        writer.DetachStream();
        stream.Seek(0);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }
}
