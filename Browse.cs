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
    private Func<Task>? refreshPage;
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
        refreshPage = null;
        UpdateSearchScope();
        HomeAtmosphere.Visibility = label == Home || InSearchView ? Visibility.Visible : Visibility.Collapsed;
        UpdateNavigationTint();
        RefreshHomeMotion();
    }

    private void UpdateNavigationTint()
    {
        foreach (var button in Navigation.Children.OfType<Button>())
        {
            var isActive = Equals(button.Content, destination);
            button.Foreground = new SolidColorBrush(isActive
                ? ColorOf(ActiveTheme.Accent) : Colors.White);
            button.FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private async Task BrowseAsync(string label = Home, bool refresh = false, bool initial = false)
    {
        if (!await ExitSearchViewAsync()) return;
        var jellyfinServer = label == JellyfinPage ? Jellyfin() : null;
        if (label == JellyfinPage && jellyfinServer is null) label = PersonalPage;
        RememberLoadedPage();
        ClosePlayer();
        CloseDetails();
        homeReturnFocus = null;
        CloseTrailer();
        SettingsPage.Visibility = Visibility.Collapsed;
        suggestionWork?.Cancel();
        Search.Text = "";
        Search.ItemsSource = null;
        var token = BeginCatalogRequest();
        var cacheEpoch = NightframeCache.Epoch;
        SelectDestination(label);
        refreshPage = () => BrowseAsync(label, refresh: true);
        LibraryHeader.Visibility = label == Library ? Visibility.Visible : Visibility.Collapsed;
        highlights = [];
        highlight = 0;
        if (label == Home && !loadedPages.ContainsKey(label)) _ = ShowFeaturedTitleAsync(null, animate: !initial);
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
            OpenPersonalPage(token);
            return;
        }
        if (jellyfinServer is not null)
        {
            await OpenJellyfinPageAsync(jellyfinServer, token, refresh);
            return;
        }
        if (label == Library) return;
        if (!refresh && loadedPages.TryGetValue(label, out var existing) &&
            DateTimeOffset.UtcNow - existing.RefreshedAt < TimeSpan.FromHours(24))
        {
            highlights = existing.Highlights;
            highlight = Math.Clamp(existing.Spotlight, 0, Math.Max(0, highlights.Length - 1));
            if (label == Home) _ = ShowFeaturedTitleAsync(highlights.ElementAtOrDefault(highlight));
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

        var key = CatalogPageKey(label);
        CatalogPage? snapshot = null;
        try
        {
            snapshot = await GetSavedCatalogPageAsync(key, cacheEpoch, token);
            if (token.IsCancellationRequested) return;
            if (!refresh && snapshot is not null)
            {
                var hero = RenderCatalogPage(label, snapshot.Shelves, initial);
                SaveLoadedPage(label, snapshot.RefreshedAt);
                if (!initial && !IsFresh(snapshot)) _ = WarmCatalogPageAsync(label, includeArtwork: false);
                if (initial) await hero;
                return;
            }
            SetCatalogLoading(label == Home ? SkeletonLayout.Home : SkeletonLayout.Shelf);
            var result = await FetchCatalogPageAsync(label, key, cacheEpoch, refresh).WaitAsync(token);
            if (token.IsCancellationRequested) return;
            var page = result.Error is null ? result.Page ?? snapshot : snapshot ?? result.Page;
            if (page is not null)
            {
                if (initial) SetCatalogLoading(null, animate: false);
                var hero = RenderCatalogPage(label, page.Shelves, initial);
                if (cacheEpoch == NightframeCache.Epoch && (result.Error is null || snapshot is not null))
                    SaveLoadedPage(label, page.RefreshedAt);
                if (initial) await hero;
            }
            if (!token.IsCancellationRequested)
            {
                if (result.Error is { } error) SetStatus(error);
                else if (page?.Shelves.Any(shelf => shelf.Titles.Length > 0) != true) SetStatus("No titles are available.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested) SetCatalogLoading(null, animate: !initial);
        }
    }

    private Task RenderCatalogPage(string label, CatalogShelf[] rows, bool initial)
    {
        var hero = Task.CompletedTask;
        if (label == Home)
        {
            highlights = rows.SelectMany(row => row.Titles).Where(title => title.BackdropUri is not null)
                .DistinctBy(title => title.TitleKey).Take(6).ToArray();
            hero = ShowFeaturedTitleAsync(highlights.FirstOrDefault(), animate: !initial);
        }
        if (rows.Length > 0) Shelves.Children.Add(CreateCatalogShelves(rows));
        return hero;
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
        if (destination == JellyfinPage)
        {
            try
            {
                if (query.Length > 0) await Task.Delay(350, token);
                if (!token.IsCancellationRequested && destination == JellyfinPage && sender.Text.Trim() == query)
                    await SubmitHeaderSearchAsync(query);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            return;
        }
        if (query.Length == 0)
        {
            sender.ItemsSource = null;
            OpenSearchLanding();
            return;
        }
        var universe = ResolveUniverse(query);
        var collection = ResolveCollection(query);
        if (query.Length < 2 || universe is not null || collection is not null) OpenSearchLanding();
        sender.ItemsSource = universe is not null ? new[] { universe } :
            collection is not null ? new[] { collection } : null;
        if (universe is not null || collection is not null || query.Length < 2) return;
        try
        {
            await Task.Delay(380, token);
            if (InSearchView && sender.Text.Trim() == query)
                await SearchCatalogAsync(query, inputToken: token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async void SearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        suggestionWork?.Cancel();
        sender.ItemsSource = null;
        if (args.ChosenSuggestion is UniverseShortcut shortcut) { await OpenUniverseAsync(shortcut); return; }
        if (args.ChosenSuggestion is CollectionShortcut franchise) { await OpenDiscoveryCollectionAsync(franchise); return; }
        if (args.ChosenSuggestion is Movie chosen) { await ShowMovieAsync(chosen); return; }
        await SubmitHeaderSearchAsync(args.QueryText);
    }

    private async void SearchClicked(object sender, RoutedEventArgs args)
    {
        suggestionWork?.Cancel();
        await SubmitHeaderSearchAsync(Search.Text);
    }

    private Task SubmitHeaderSearchAsync(string text) => destination == JellyfinPage
        ? searchJellyfin?.Invoke(text.Trim()) ?? Task.CompletedTask
        : SearchCatalogAsync(text);

    private void UpdateSearchScope()
    {
        var prompt = destination == JellyfinPage ? "Search Jellyfin" :
            SearchIncludesServer
                ? "Search catalog and Jellyfin" : "Search films and series";
        Search.PlaceholderText = destination != JellyfinPage && Root.ActualWidth < 520 ? "Search" : prompt;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Search, prompt);
        SearchScopeButton.Content = destination == JellyfinPage ? "Jellyfin library" :
            SearchIncludesServer ? "Catalog + Jellyfin" : "Catalog";
        SearchScopeButton.IsEnabled = destination != JellyfinPage && JellyfinNavigation.Visibility == Visibility.Visible;
        SearchScopeButton.Visibility = Root.ActualWidth is > 0 and < 520 ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool? searchWithServer;
    private bool SearchIncludesServer => (searchWithServer ?? settings.IncludeJellyfinInSearch) &&
        JellyfinNavigation.Visibility == Visibility.Visible;

    private void FocusSearch(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (playing is not null || DetailOverlay.Visibility == Visibility.Visible) return;
        args.Handled = Search.Focus(FocusState.Keyboard);
    }

    private async void ChangeSearchScope(object sender, RoutedEventArgs args)
    {
        searchWithServer = !SearchIncludesServer;
        UpdateSearchScope();
        if (!string.IsNullOrWhiteSpace(Search.Text)) await SearchCatalogAsync(Search.Text);
    }

    private async Task SearchCatalogAsync(string text, bool refresh = false, CancellationToken? inputToken = null)
    {
        if (inputToken is null) suggestionWork?.Cancel();
        Search.ItemsSource = null;
        Search.IsSuggestionListOpen = false;
        var query = text.Trim();
        if (query.Length == 0) { OpenSearchLanding(); return; }
        if (ResolveUniverse(query) is { } shortcut) { await OpenUniverseAsync(shortcut); return; }
        if (ResolveCollection(query) is { } collection) { await OpenDiscoveryCollectionAsync(collection); return; }
        var fromLanding = destination == SearchLanding;
        var updateInPlace = destination == "" && searchResultsHeading is not null && Shelves.Children.Contains(searchResultsHeading);
        if ((!updateInPlace && !await ExitSearchViewAsync()) || inputToken?.IsCancellationRequested == true) return;
        if (!InSearchView) searchReturn = destination is Home or "Series" or "Films" or "New & Popular" or Library or PersonalPage or JellyfinPage ? destination : Home;
        RememberLoadedPage();
        ClosePlayer();
        CloseDetails();
        CloseTrailer();
        SettingsPage.Visibility = Visibility.Collapsed;
        SelectDestination("");
        if (fromLanding) AnimateSearchField(1.035);
        refreshPage = () => SearchCatalogAsync(query, refresh: true);
        LibraryHeader.Visibility = Visibility.Collapsed;
        var pageToken = BeginCatalogRequest();
        using var liveRequest = inputToken is { } typing ? CancellationTokenSource.CreateLinkedTokenSource(pageToken, typing) : null;
        var token = liveRequest?.Token ?? pageToken;
        Hero.Visibility = Visibility.Collapsed;
        if (!updateInPlace) Shelves.Children.Clear();
        personalShelves = null;
        SetCatalogLoading(null);
        if (!updateInPlace) CatalogView.ChangeView(null, 0, null, true);
        SetStatus(updateInPlace ? "Searching…" : "");
        if (!updateInPlace) SetCatalogLoading(SkeletonLayout.Search);
        try
        {
            var connected = catalog.IsConnected;
            var lookup = connected ? catalog.SearchResultsAsync(query, token, refresh) : Task.FromResult(
                Demo.Where(title => title.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray());
            var server = SearchIncludesServer ? Jellyfin() : null;
            var jellyfinLookup = server is null ? Task.FromResult<Movie[]?>([]) :
                SearchJellyfinResultsAsync(server, query, token, refresh);
            var status = connected ? "" : "Connect TMDB in Settings to search the full catalog.";
            Movie[] catalogMatches;
            try { catalogMatches = await Skeletons.WithMinimumAsync(lookup, token); }
            catch (Exception ex) when (server is not null && !token.IsCancellationRequested)
            {
                catalogMatches = [];
                status = ex.Message;
            }
            var personalMatches = await jellyfinLookup;
            if (token.IsCancellationRequested || inputToken?.IsCancellationRequested == true) return;
            var matches = personalMatches is { Length: > 0 } && server is not null && server == Jellyfin()
                ? JellyfinTitleIndex.Merge(catalogMatches, personalMatches, server) : catalogMatches;
            var downloads = MediaDownloads.Library(DownloadIndex).Where(entry => File.Exists(entry.Movie.Personal?.File))
                .Select(entry => entry.Movie).ToArray();
            var localIndex = new JellyfinTitleIndex(matches.Where(title => title.Personal is null));
            var downloaded = downloads.Where(movie => movie.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                localIndex.Find(movie) is not null).ToArray();
            var downloadedKeys = downloaded.Select(movie => localIndex.Find(movie)?.TitleKey ?? movie.TitleKey).ToHashSet();
            matches = matches.Concat(downloaded.Where(movie => localIndex.Find(movie) is null)).DistinctBy(movie => movie.TitleKey).ToArray();
            searchDownloadedKeys = downloadedKeys;
            searchServerIndex = Jellyfin() is { } libraryServer ? await JellyfinAvailabilityAsync(libraryServer).WaitAsync(token) : null;
            if (token.IsCancellationRequested) return;
            AddSearchResults(query, matches);
            if (personalMatches is null) status = (status + " Jellyfin search is unavailable.").Trim();
            SetStatus(status.Length > 0 ? status : matches.Length == 0 ? "No films or series found." : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested && inputToken?.IsCancellationRequested != true) SetStatus(ex.Message); }
        finally { if (!pageToken.IsCancellationRequested) SetCatalogLoading(null); }
    }

    private void SetCatalogLoading(SkeletonLayout? layout, bool animate = true)
    {
        var wasLoading = CatalogLoading.Visibility == Visibility.Visible;
        SetSkeleton(CatalogLoading, layout, Hero.Height);
        Hero.Visibility = layout is null && destination == Home ? Visibility.Visible : Visibility.Collapsed;
        Shelves.Visibility = layout is null ? Visibility.Visible : Visibility.Collapsed;
        if (layout == SkeletonLayout.Search) AnimateSearchElement(CatalogLoading, 0);
        if (animate && wasLoading && layout is null && destination.Length > 0) FadeIn(Shelves, .68);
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
            savedCatalogPages.Clear();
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

    private async Task RefreshCatalogCacheIfDueAsync(bool warmPages = true)
    {
        try
        {
            if (await NightframeCache.RefreshDueAsync() && warmPages)
                await Task.WhenAll(CatalogTabs.Select(label => WarmCatalogPageAsync(label, includeArtwork: false, existingOnly: true))
                    .Append(WarmJellyfinPageAsync(refresh: true)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the current view usable and retry at the next scheduled check.
        }
    }

    private void SetSkeleton(ContentControl host, SkeletonLayout? layout, double height = 360)
    {
        host.Content = layout is { } kind ? Skeletons.Create(kind, height, MotionEnabled) : null;
        host.Visibility = layout is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private TextBlock? searchResultsHeading;
    private Action<Movie[]>? updateSearchResults;
    private HashSet<string> searchDownloadedKeys = [];
    private JellyfinTitleIndex? searchServerIndex;

    private void AddSearchResults(string query, Movie[] matches)
    {
        if (searchResultsHeading is { } active && Shelves.Children.Contains(active) && updateSearchResults is { } update)
        {
            active.Text = $"Results for “{query}”";
            update(matches);
            return;
        }
        var heading = Heading($"Results for “{query}”");
        searchResultsHeading = heading;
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
        var availability = SearchFilter("Availability", ["All", "On Jellyfin", "Downloaded"]);
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { types, genre, year, rating, availability } };
        Shelves.Children.Add(new ScrollViewer
        {
            Content = filters, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled
        });
        var results = new PosterGrid();
        var exiting = new Dictionary<Grid, Storyboard>();
        var empty = new TextBlock { Text = "No titles match these filters.", Visibility = Visibility.Collapsed };
        Shelves.Children.Add(results);
        Shelves.Children.Add(empty);
        void Render()
        {
            var selectedGenre = genres[Math.Max(0, genre.SelectedIndex)];
            var selectedYear = year.SelectedItem as string;
            var minimum = rating.SelectedIndex > 0 ? rating.SelectedIndex + 5 : 0;
            var filtered = matches.Where(title =>
                (availability.SelectedIndex != 1 || title.Personal?.Server is not null || title.JellyfinMatch.HasValue ||
                    title.Personal is null && searchServerIndex?.Find(title) is not null) &&
                (availability.SelectedIndex != 2 || searchDownloadedKeys.Contains(title.TitleKey)) &&
                (types.SelectedIndex <= 0 || title.IsSeries == (types.SelectedIndex == 2)) &&
                (selectedGenre.Codes.Length == 0 || (title.GenreIds ?? []).Intersect(selectedGenre.Codes).Any() ||
                    title.Personal?.Server is not null && MatchesJellyfinGenre(title, selectedGenre.Label)) &&
                (year.SelectedIndex <= 0 || title.Year == selectedYear) && title.Rating >= minimum).ToArray();
            var remaining = filtered.ToDictionary(movie => movie.TitleKey);
            foreach (var tile in results.Children.OfType<Grid>().ToArray())
            {
                if (tile.Tag is string key && remaining.Remove(key))
                {
                    if (exiting.Remove(tile, out var previous)) previous.Stop();
                    tile.Opacity = 1;
                    tile.IsHitTestVisible = true;
                    continue;
                }
                if (!MotionEnabled) { results.Children.Remove(tile); continue; }
                if (exiting.ContainsKey(tile)) continue;
                tile.IsHitTestVisible = false;
                var fade = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(130) };
                Storyboard.SetTarget(fade, tile);
                Storyboard.SetTargetProperty(fade, "Opacity");
                var transition = new Storyboard { Children = { fade } };
                exiting.Add(tile, transition);
                transition.Completed += (_, _) =>
                {
                    if (exiting.Remove(tile)) results.Children.Remove(tile);
                };
                transition.Begin();
            }
            empty.Visibility = filtered.Length == 0 && matches.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (var index = 0; index < filtered.Length; index++)
            {
                var title = filtered[index];
                if (!remaining.ContainsKey(title.TitleKey)) continue;
                var tile = new Grid { Tag = title.TitleKey, Children = { Card(title, fillWidth: true) } };
                results.Children.Add(tile);
                FadeIn(tile, 0);
            }
        }
        foreach (var filter in new[] { types, genre, year, rating, availability }) filter.SelectionChanged += (_, _) => Render();
        updateSearchResults = updated =>
        {
            matches = updated;
            var selectedYear = year.SelectedItem as string;
            var years = new[] { "Any year" }.Concat(matches.Select(item => item.Year)
                .Where(value => value.Length == 4).Distinct().OrderDescending()).ToArray();
            if (year.ItemsSource is not string[] existingYears || !existingYears.SequenceEqual(years))
            {
                year.ItemsSource = years;
                year.SelectedItem = years.Contains(selectedYear) ? selectedYear : "Any year";
            }
            Render();
        };
        Render();
    }

    private static bool MatchesJellyfinGenre(Movie title, string filter) => title.Genres?.Any(genre =>
        filter switch
        {
            "Action & adventure" => genre.Name is "Action" or "Adventure" or "Action & Adventure",
            "Sci-fi & fantasy" => genre.Name is "Science Fiction" or "Sci-Fi" or "Fantasy" or "Sci-Fi & Fantasy",
            _ => string.Equals(genre.Name, filter, StringComparison.OrdinalIgnoreCase)
        }) == true;

    private static ComboBox SearchFilter(string label, IEnumerable<string> options)
    {
        var box = new ComboBox { Header = label, ItemsSource = options.ToArray(), SelectedIndex = 0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, $"Filter by {label.ToLowerInvariant()}");
        return box;
    }

    private void AnimateSearchElement(FrameworkElement element, int delay)
    {
        if (!MotionEnabled) return;
        if (!FullMotion) { FadeIn(element, 0); return; }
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
        _ = ShowFeaturedTitleAsync(highlights[highlight]);
    }

    private int heroRevision;
    private Storyboard? heroTransition;

    private async Task ShowFeaturedTitleAsync(Movie? movie, bool animate = true)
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
        SetHeroAtmosphere(incoming, animate);
        if (!animate || !MotionEnabled)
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
        if (incoming is not null) Animate(HeroImage, "Opacity", 0, 1, 820);
        else Animate(HeroPrevious, "Opacity", 1, 0, 820);
        heroTransition.Completed += (_, _) => { if (revision == heroRevision) HeroPrevious.Source = null; };
        heroTransition.Begin();
    }

    private async void HeroClicked(object sender, RoutedEventArgs args)
    {
        homeReturnFocus = HeroAction;
        await ShowMovieAsync(featured ?? Movie.Bunny);
    }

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
        if (CreateShelf(name, all, savedProgress, source) is { } shelf) target.Children.Add(shelf);
    }

    private UIElement? CreateShelf(string name, Movie[] all, bool savedProgress = false, ShelfSource? source = null,
        ShelfPosition? position = null)
    {
        var cards = savedProgress ? all : all.Take(24).ToArray();
        if (cards.Length == 0)
        {
            if (source is not null && OptionalShelves.Any(item => item.Key == source.Key))
                return new StackPanel { Spacing = 5, Children =
                { Heading(name), new TextBlock { Text = "No titles available for this shelf." } } };
            return null;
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
        if (position is not null)
        {
            rail.ViewChanged += (_, _) =>
            {
                if (rail.IsLoaded && rail.ViewportWidth > 0)
                    position.Offset = rail.HorizontalOffset;
            };
            if (position.Offset > 0)
            {
                var offset = position.Offset;
                rail.Loaded += RestoreOffset;
                void RestoreOffset(object sender, RoutedEventArgs args)
                {
                    rail.Loaded -= RestoreOffset;
                    rail.ChangeView(offset, null, null, true);
                }
            }
        }
        row.ElementPrepared += (_, args) =>
        {
            var title = cards[args.Index];
            var progress = savedProgress ? history.FirstOrDefault(item => item.Title.PlaybackKey == title.PlaybackKey) :
                name == "My List" ? history.FirstOrDefault(item => !item.Watched && item.Title.TitleKey == title.TitleKey) : null;
            ((ContentControl)args.Element).Content = Card(title, progress, landscape: destination == Home && name == "Continue Watching");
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
        return new StackPanel { Spacing = 8, Children = { bar, rail } };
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

    private FrameworkElement Card(Movie title, WatchProgress? progress = null, bool landscape = false, bool fillWidth = false)
    {
        var cover = new Grid { Height = landscape ? 134 : 211, CornerRadius = new CornerRadius(9), Background = ArtworkPlaceholder };
        var fallback = new TextBlock { Text = title.Title, FontSize = 18, Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Bottom };
        cover.Children.Add(fallback);
        var poster = new Image { Stretch = Stretch.UniformToFill };
        SetArtwork(poster, landscape ? title.BackdropUri ?? title.PosterUri : title.PosterUri);
        cover.Children.Add(poster);
        if (progress is { Watched: false })
            cover.Children.Add(new ProgressBar { Value = Math.Clamp(progress.Position * 100000 / progress.Duration, 0, 100), VerticalAlignment = VerticalAlignment.Bottom });
        var body = new StackPanel { Spacing = 5 };
        if (fillWidth)
        {
            cover.Width = 153;
            body.Children.Add(new Viewbox { Child = cover, Stretch = Stretch.Uniform });
        }
        else
        {
            body.Width = landscape ? 238 : 153;
            body.Children.Add(cover);
        }
        body.Children.Add(new TextBlock { Text = title.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var meta = progress is { Title.IsSeries: true }
            ? $"S{progress.Title.SeasonNumber} · E{progress.Title.EpisodeNumber}" : title.Year + (title.IsSeries ? " · Series" : "");
        if (landscape && progress is { Duration: > 0 })
        {
            var minutes = Math.Max(1, (int)Math.Ceiling((progress.Duration / 1000d - progress.Position) / 60d));
            meta = string.IsNullOrEmpty(meta) ? $"{minutes} min left" : $"{meta} · {minutes} min left";
        }
        else if (title.Personal is not null && progress is { Watched: false, Position: > 0 })
        {
            meta = $"Resume at {TimeSpan.FromSeconds(progress.Position):h\\:mm\\:ss}";
        }
        body.Children.Add(new TextBlock { Text = meta, FontSize = 12, Foreground = new SolidColorBrush(Colors.Silver) });
        var button = new Button { Content = body, Padding = new Thickness(0), Background = null, BorderThickness = new Thickness(0), RenderTransform = new TranslateTransform() };
        if (fillWidth)
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, progress?.Title.PlaybackTitle ?? title.Title);
        button.PointerEntered += (_, _) => AnimateCard(button, -4);
        button.PointerExited += (_, _) => AnimateCard(button, 0);
        button.Click += async (_, _) =>
        {
            if (DetailOverlay.Visibility != Visibility.Visible) homeReturnFocus = button;
            await ShowMovieAsync(title, progress);
        };
        button.ContextFlyout = TitleContextMenu(title, progress);
        return title.Personal is { Server: null } ? button : CardSources(title, button, cover);
    }

    private void RenderPersonalShelves()
    {
        if (destination is PersonalPage or JellyfinPage) redrawPersonalHistory?.Invoke();
        if (personalShelves is null) return;
        personalShelves.Children.Clear();
        var unfinished = history.Where(item => !item.Watched).DistinctBy(item =>
            item.Title is { Id: > 0, IsSeries: false, Personal.ItemType: "Movie" } ||
            item.Title is { Id: > 0, IsSeries: false, Personal: null }
                ? $"movie:{item.Title.Id}" : item.Title.PlaybackKey).ToArray();
        if (unfinished.Length > 0) AddShelf(personalShelves, "Continue Watching", unfinished.Select(item => item.Title), savedProgress: true);
        else AddEmptyShelf("Continue Watching", "Start a film or episode and find it here.");
        if (watchlist.Count > 0) AddShelf(personalShelves, "My List", watchlist);
        else AddEmptyShelf("My List", "Save films and series from their details panel.");
        if (destination == Library)
        {
            if (history.Count > 0) AddShelf(personalShelves, "Watch History", history.Select(item => item.Title), savedProgress: true);
            else AddEmptyShelf("Watch History", "Films and episodes you’ve watched appear here.");
            AddCustomLists(personalShelves);
        }
    }

    private void AddHistoryActions(MenuFlyout menu, WatchProgress entry)
    {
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
    }

    private void AddEmptyShelf(string name, string message) =>
        personalShelves?.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children = { Heading(name), new TextBlock { Text = message, Foreground = new SolidColorBrush(Colors.Silver), TextWrapping = TextWrapping.Wrap } }
        });

    private Storyboard? FadeIn(UIElement element, double from)
    {
        if (!MotionEnabled) return null;
        var animation = new DoubleAnimation
        {
            From = from, To = 1, Duration = TimeSpan.FromMilliseconds(260),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, element);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard { Children = { animation } };
        storyboard.Begin();
        return storyboard;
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

    private void SetArtwork(Image image, string? uri) => _ = SetArtworkAsync(image, uri);
    private sealed record ArtworkRequest(int Epoch, string? Uri);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Image, Storyboard> artworkFades = new();

    private async Task SetArtworkAsync(Image image, string? uri)
    {
        var request = new ArtworkRequest(NightframeCache.Epoch, uri);
        if (Equals(image.Tag, request)) return;
        if (artworkFades.TryGetValue(image, out var previous))
        {
            previous.Stop();
            artworkFades.Remove(image);
        }
        image.Tag = request;
        image.Opacity = 0;
        image.Source = null;
        if (uri is null) return;
        try
        {
            var job = LoadArtworkAsync(uri);
            var alreadyDecoded = job.IsCompletedSuccessfully;
            var bitmap = await job;
            if (!ReferenceEquals(image.Tag, request)) return;
            image.Source = bitmap;
            if (image == DetailBackdrop) SetDetailAtmosphere(bitmap);
            image.Opacity = 1;
            if (!alreadyDecoded && FadeIn(image, 0) is { } fade) artworkFades.Add(image, fade);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            if (ReferenceEquals(image.Tag, request)) image.Tag = null;
        }
    }

    private readonly Dictionary<(int Epoch, string Uri), (Task<ImageSource> Image, long Used)> decodedArtwork = [];
    private long artworkUse;

    private Task<ImageSource> LoadArtworkAsync(string uri)
    {
        var key = (NightframeCache.Epoch, uri);
        if (decodedArtwork.TryGetValue(key, out var existing) && !existing.Image.IsFaulted && !existing.Image.IsCanceled)
        {
            decodedArtwork[key] = (existing.Image, ++artworkUse);
            return existing.Image;
        }
        if (decodedArtwork.Count >= 128)
            decodedArtwork.Remove(decodedArtwork.MinBy(entry => entry.Value.Used).Key);
        var job = DecodeArtworkAsync(uri);
        decodedArtwork[key] = (job, ++artworkUse);
        return job;
    }

    private static async Task<ImageSource> DecodeArtworkAsync(string uri)
    {
        var bytes = Path.IsPathFullyQualified(uri) ? await File.ReadAllBytesAsync(uri) : await NightframeCache.ArtworkAsync(uri);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using var writer = new Windows.Storage.Streams.DataWriter(stream);
        writer.WriteBytes(bytes);
        await writer.StoreAsync();
        writer.DetachStream();
        stream.Seek(0);
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        await bitmap.SetSourceAsync(stream);
        if (uri.Contains("/w1280/", StringComparison.Ordinal))
        {
            try { await CacheArtworkToneAsync(bitmap, stream); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        return bitmap;
    }
}
