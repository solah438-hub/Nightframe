using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Nightframe;

public sealed partial class MainWindow
{
    private const string PersonalPage = "Personal media";
    private const string JellyfinPage = "Jellyfin";
    private JellyfinConnection? jellyfin;
    private Func<string, Task>? searchJellyfin;
    private Action? redrawPersonalHistory;
    private sealed record JellyfinAccount(string Url, Guid UserId, string Token);
    private static readonly string[] VideoExtensions = [".mp4", ".m4v", ".mkv", ".mov", ".wmv", ".avi", ".webm", ".ts"];

    private JellyfinConnection? Jellyfin()
    {
        if (jellyfin is not null) return jellyfin;
        try
        {
            var saved = JsonSerializer.Deserialize<JellyfinAccount>(IntegrationSecrets.Read("Jellyfin"));
            if (saved is not null) jellyfin = new(JellyfinConnection.Normalize(saved.Url), saved.UserId, saved.Token);
        }
        catch (Exception ex) when (ex is JsonException or FormatException) { }
        return jellyfin;
    }

    private async Task<StorageFile?> PickFileAsync(IEnumerable<string> extensions)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return await picker.PickSingleFileAsync();
    }

    private async Task OpenLocalFileAsync()
    {
        try
        {
            var file = await PickFileAsync(VideoExtensions);
            if (file is null) return;
            await OpenLocalVideoAsync(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { SetStatus("Nightframe couldn’t open that video file."); }
    }

    private async Task OpenLocalVideoAsync(StorageFile file)
    {
        var details = await file.GetBasicPropertiesAsync();
        var media = new PersonalMedia(file.Path, null, Guid.Empty, Length: (long)details.Size, Modified: details.DateModified.UtcTicks);
        var movie = new Movie(0, file.DisplayName, null, null, null, null, Personal: media);
        await OpenPlayerAsync(movie);
    }

    private async Task OpenLocalPathAsync(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || !VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            {
                SetStatus("Choose an absolute path to a supported video file.");
                return;
            }
            await OpenLocalVideoAsync(await StorageFile.GetFileFromPathAsync(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        { SetStatus("Nightframe couldn’t open that video file."); }
    }

    private void UpdateJellyfinNavigation()
    {
        JellyfinNavigation.Visibility = Jellyfin() is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateSearchScope();
    }

    private async Task WarmJellyfinPageAsync(bool refresh = false)
    {
        if (catalogLifetime.IsCancellationRequested || Jellyfin() is not { } server) return;
        var ct = catalogLifetime.Token;
        try { await Task.WhenAll(server.ListAsync(JellyfinConnection.LibraryCategory.Movie, 0, "", ct, refresh),
            server.ListAsync(JellyfinConnection.LibraryCategory.Series, 0, "", ct, refresh),
            JellyfinAvailabilityAsync(server, refresh)); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidDataException or OperationCanceledException) { }
    }

    private void OpenPersonalPage(CancellationToken ct)
    {
        var open = new Button();
        LucideMotion.SetButton(open, "Folder", "Open video file");
        open.Click += async (_, _) => await OpenLocalFileAsync();
        var configure = new Button();
        var download = new Button();
        LucideMotion.SetButton(download, "Download", "Download from link");
        var local = new StackPanel { Spacing = 16 };
        var queue = new StackPanel { Spacing = 8 };
        var downloads = new StackPanel { Spacing = 12 };
        var personalHistory = new StackPanel { Spacing = 12 };
        void RenderDownloads()
        {
            if (ct.IsCancellationRequested) return;
            downloads.Children.Clear();
            AddShelf(downloads, "Downloads", MediaDownloads.Library(DownloadIndex).Select(entry => entry.Movie), savedProgress: true);
        }
        redrawPersonalHistory = () =>
        {
            if (ct.IsCancellationRequested) return;
            RenderDownloads();
            personalHistory.Children.Clear();
            AddShelf(personalHistory, "Recent personal media", history.Where(entry => entry.Title.Personal?.File is not null)
                .Select(entry => entry.Title), savedProgress: true);
        };
        download.Click += async (_, _) => await ShowDownloadDialogAsync();
        LucideMotion.SetButton(configure, "Settings", "Media settings");
        configure.Click += (_, _) => { SettingsClicked(SettingsButton, new RoutedEventArgs()); SettingsCategories.SelectedIndex = SettingsCategories.Items.Count - 1; };
        Shelves.Children.Add(Heading(PersonalPage));
        local.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { open, download, configure } });
        local.Children.Add(queue);
        local.Children.Add(downloads);
        local.Children.Add(personalHistory);
        AttachDownloadQueue(queue, ct);
        redrawFinishedDownloads = RenderDownloads;
        redrawPersonalHistory();
        Shelves.Children.Add(local);
    }

    private async Task OpenJellyfinPageAsync(JellyfinConnection server, CancellationToken ct, bool refresh)
    {
        var jellyfinPanel = new StackPanel { Spacing = 14 };
        Shelves.Children.Add(jellyfinPanel);
        const JellyfinConnection.LibraryCategory movies = JellyfinConnection.LibraryCategory.Movie;
        const JellyfinConnection.LibraryCategory series = JellyfinConnection.LibraryCategory.Series;
        var films = new Button { MinWidth = 116, Padding = new Thickness(16, 9, 16, 9) };
        var shows = new Button { MinWidth = 116, Padding = new Thickness(16, 9, 16, 9) };
        LucideMotion.SetButton(films, "Clapperboard", "Movies");
        LucideMotion.SetButton(shows, "Layers", "Series");
        var more = new Button { Content = "Load more", Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var tiles = new PosterGrid();
        jellyfinPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { films, shows } });
        jellyfinPanel.Children.Add(status);
        jellyfinPanel.Children.Add(tiles);
        jellyfinPanel.Children.Add(more);
        var recent = new StackPanel { Spacing = 12 };
        jellyfinPanel.Children.Add(recent);
        redrawPersonalHistory = () =>
        {
            if (ct.IsCancellationRequested) return;
            recent.Children.Clear();
            AddShelf(recent, "Recent Jellyfin playback", history
                .Where(entry => entry.Title.Personal?.Server == server.Url).Select(entry => entry.Title),
                savedProgress: true);
        };
        redrawPersonalHistory();
        var offset = 0;
        var busy = false;
        var query = "";
        var revision = 0;
        var category = movies;
        var sort = new ComboBox { ItemsSource = new[] { "A–Z", "Recently added", "Unwatched", "In progress" } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sort, "Jellyfin sort and progress filter");
        ((StackPanel)jellyfinPanel.Children[0]).Children.Add(sort);
        var settingSort = false;
        int View(JellyfinConnection.LibraryCategory type) => Math.Clamp(
            type == movies ? settings.JellyfinMovieView : settings.JellyfinSeriesView, 0, 3);
        void SelectCategory(JellyfinConnection.LibraryCategory selected)
        {
            category = selected;
            settingSort = true;
            sort.SelectedIndex = View(selected);
            settingSort = false;
            var accent = ColorOf(ActiveTheme.Accent);
            foreach (var (button, active) in new[] { (films, selected == movies), (shows, selected == series) })
            {
                button.Foreground = new SolidColorBrush(active ? accent : ColorOf(0xE2DEE0));
                button.Background = new SolidColorBrush(active
                    ? Windows.UI.Color.FromArgb(28, accent.R, accent.G, accent.B) : ColorOf(0x111112));
                button.BorderBrush = new SolidColorBrush(active
                    ? Windows.UI.Color.FromArgb(153, accent.R, accent.G, accent.B) : ColorOf(0x2C282B));
                button.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(button, active ? "Selected category" : "");
            }
        }
        SelectCategory(movies);
        async Task LoadAsync(bool reset, bool force = false, bool searchBoth = false)
        {
            if ((!reset && busy) || ct.IsCancellationRequested) return;
            var load = ++revision;
            var requestedCategory = category;
            var label = category == series ? "series" : "movies";
            busy = true;
            more.IsEnabled = false;
            if (reset)
            {
                offset = 0;
                more.Visibility = Visibility.Collapsed;
            }
            status.Visibility = Visibility.Visible;
            status.Text = $"Loading {label}…";
            try
            {
                var page = await server.ListAsync(requestedCategory, offset, query, ct, force, View(requestedCategory));
                if (ct.IsCancellationRequested || load != revision) return;
                if (searchBoth && page.Items.Length == 0)
                {
                    var other = requestedCategory == movies ? series : movies;
                    var alternate = await server.ListAsync(other, 0, query, ct, force, View(other));
                    if (ct.IsCancellationRequested || load != revision) return;
                    if (alternate.Items.Length > 0)
                    {
                        SelectCategory(other);
                        page = alternate;
                    }
                }
                if (reset) tiles.Children.Clear();
                foreach (var item in page.Items)
                {
                    var movie = JellyfinTitle(server, item);
                    tiles.Children.Add(Card(movie, history.FirstOrDefault(row => row.Title.PlaybackKey == movie.PlaybackKey), fillWidth: true));
                }
                offset += page.Items.Length;
                more.Visibility = page.Items.Length > 0 && offset < page.TotalRecordCount ? Visibility.Visible : Visibility.Collapsed;
                status.Text = offset == 0 ? $"No {label} found." : "";
                status.Visibility = offset == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (reset && offset > 0) FadeIn(tiles, .48);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidDataException or OperationCanceledException)
            {
                if (load != revision || ct.IsCancellationRequested) return;
                if (reset) tiles.Children.Clear();
                status.Text = $"Jellyfin {label} couldn’t be loaded. Try searching again.";
            }
            finally { if (load == revision) { more.IsEnabled = true; busy = false; } }
        }
        searchJellyfin = text =>
        {
            if (ct.IsCancellationRequested) return Task.CompletedTask;
            var changed = query != text;
            if (!changed && (busy || offset > 0)) return Task.CompletedTask;
            query = text;
            recent.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            return LoadAsync(true, searchBoth: query.Length > 0);
        };
        films.Click += async (_, _) => { if (category != movies) { SelectCategory(movies); await LoadAsync(true); } };
        shows.Click += async (_, _) => { if (category != series) { SelectCategory(series); await LoadAsync(true); } };
        more.Click += async (_, _) => await LoadAsync(false);
        sort.SelectionChanged += async (_, _) =>
        {
            if (settingSort || sort.SelectedIndex < 0) return;
            if (category == movies) settings.JellyfinMovieView = sort.SelectedIndex;
            else settings.JellyfinSeriesView = sort.SelectedIndex;
            SaveSettings();
            await LoadAsync(true);
        };
        refreshPage = () => Task.WhenAll(LoadAsync(true, force: true), JellyfinAvailabilityAsync(server, refresh: true));
        await LoadAsync(true, force: refresh);
    }

    private static Movie JellyfinTitle(JellyfinConnection server, JellyfinConnection.Item item)
    {
        var title = item.Type == "Episode" && item.SeriesName is { Length: > 0 } series
            ? $"{series} · S{item.ParentIndexNumber} E{item.IndexNumber} · {item.Name}" : item.Name;
        var year = item.ProductionYear?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var isSeries = item.Type == "Series";
        var cast = item.People?.Where(person => person.Type is "Actor" or "GuestStar")
            .Select(person => new CastMember(person.Name, person.Role, null)).ToArray();
        int.TryParse(item.ProviderIds?.Tmdb, out var tmdbId);
        return new Movie(tmdbId, title, item.Overview, null, null, isSeries ? null : year, JellyfinMinutes(item) ?? 0,
            Genres: item.Genres?.Select(name => new Genre(name)).ToArray(),
            Credits: cast is { Length: > 0 } ? new Credits(cast) : null,
            ImdbId: item.ProviderIds?.Imdb, MediaType: isSeries ? "tv" : "movie", FirstAir: isSeries ? year : null,
            Rating: item.CommunityRating ?? 0, Tagline: item.Taglines?.FirstOrDefault(),
            Personal: new PersonalMedia(null, server.Url, item.Id, item.Etag, Artwork: server.Poster(item.Id).AbsoluteUri,
                BackgroundArtwork: item.BackdropImageTags is { Length: > 0 } ? server.Backdrop(item.Id).AbsoluteUri : null,
                ItemType: item.Type));
    }

    private static int? JellyfinMinutes(JellyfinConnection.Item item) =>
        item.RunTimeTicks is > 0 ? Math.Max(1, (int)Math.Round(TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalMinutes)) : null;

    private static async Task<Movie[]?> SearchJellyfinResultsAsync(JellyfinConnection server, string query,
        CancellationToken ct, bool refresh)
    {
        try
        {
            var pages = await Task.WhenAll(
                server.ListAsync(JellyfinConnection.LibraryCategory.Movie, 0, query, ct, refresh),
                server.ListAsync(JellyfinConnection.LibraryCategory.Series, 0, query, ct, refresh));
            return pages.SelectMany(page => page.Items).DistinctBy(item => item.Id)
                .Select(item => JellyfinTitle(server, item)).ToArray();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or JsonException or IOException or InvalidDataException or OperationCanceledException)
        { return null; }
    }

    private void AddPersonalMediaSettings()
    {
        var panel = SettingsGroup("Personal media", "Personal media", "Folder");
        var address = new TextBox { Header = "Jellyfin server URL", PlaceholderText = "Paste the URL from your browser",
            Text = Jellyfin()?.Url ?? "", MaxWidth = 510, HorizontalAlignment = HorizontalAlignment.Left };
        var user = new TextBox { Header = "Jellyfin username", MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Left };
        var password = new PasswordBox { Header = "Jellyfin password", MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Left };
        var status = new TextBlock { Text = Jellyfin() is null ? "No Jellyfin server connected." : "Jellyfin is connected.",
            TextWrapping = TextWrapping.Wrap };
        var connect = new Button { Content = "Connect to Jellyfin" };
        var disconnect = new Button { Content = "Disconnect Jellyfin", IsEnabled = Jellyfin() is not null };
        connect.Click += async (_, _) =>
        {
            connect.IsEnabled = disconnect.IsEnabled = false;
            status.Text = "Signing in to Jellyfin…";
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(23));
                var connection = await JellyfinConnection.SignInAsync(address.Text, user.Text.Trim(), password.Password, timeout.Token);
                IntegrationSecrets.Save("Jellyfin", JsonSerializer.Serialize(new JellyfinAccount(connection.Url, connection.UserId, connection.Token)));
                jellyfin = connection;
                UpdateJellyfinNavigation();
                _ = WarmJellyfinPageAsync();
                address.Text = connection.Url;
                password.Password = "";
                status.Text = "Jellyfin connected. Open Jellyfin from the navigation bar to browse.";
            }
            catch (FormatException ex) { status.Text = ex.Message; }
            catch (HttpRequestException ex) { status.Text = JellyfinConnection.SignInError(ex); }
            catch (InvalidDataException ex) { status.Text = ex.Message; }
            catch (OperationCanceledException) { status.Text = "Jellyfin didn’t respond in time. Try the same URL that works in your browser."; }
            catch (Exception ex) when (ex is IOException or JsonException)
            { status.Text = "The address didn’t return a valid Jellyfin sign-in response."; }
            catch (System.ComponentModel.Win32Exception)
            { status.Text = "Jellyfin accepted the sign-in, but Windows couldn’t save it. Try signing in again."; }
            finally { connect.IsEnabled = true; disconnect.IsEnabled = Jellyfin() is not null; }
        };
        disconnect.Click += (_, _) =>
        {
            try
            {
                IntegrationSecrets.Save("Jellyfin", "");
                jellyfin = null;
                UpdateJellyfinNavigation();
                disconnect.IsEnabled = false;
                status.Text = "Jellyfin disconnected.";
            }
            catch (System.ComponentModel.Win32Exception) { status.Text = "Windows couldn’t remove the saved Jellyfin credential."; }
        };
        panel.Children.Add(address);
        panel.Children.Add(user);
        panel.Children.Add(password);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { connect, disconnect } });
        panel.Children.Add(status);
        AddSettingToggle(panel, "Include Jellyfin in global search", settings.IncludeJellyfinInSearch, value =>
        {
            settings.IncludeJellyfinInSearch = value;
            UpdateSearchScope();
        });
        AddManagedMediaToolSettings(panel);
        AddDownloaderSettings(panel);
        AddMediaToolSettings(panel);
    }
}
