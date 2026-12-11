using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Nightframe;

public sealed partial class MainWindow
{
    private const string PersonalPage = "Personal media";
    private JellyfinConnection? jellyfin;
    private JellyfinConnection? preloadedServer;
    private Task<JellyfinConnection.ItemsResponse>? preloadedLibrary;
    private DateTimeOffset libraryRequestedAt;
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

    private Task<JellyfinConnection.ItemsResponse> GetPersonalLibraryAsync(JellyfinConnection server, bool refresh)
    {
        if (!refresh && ReferenceEquals(server, preloadedServer) &&
            preloadedLibrary is { IsCanceled: false, IsFaulted: false } saved &&
            DateTimeOffset.UtcNow - libraryRequestedAt < TimeSpan.FromMinutes(15)) return saved;
        preloadedServer = server;
        libraryRequestedAt = DateTimeOffset.UtcNow;
        return preloadedLibrary = server.ListAsync(0, "", catalogLifetime.Token);
    }

    private async Task WarmPersonalPageAsync()
    {
        if (catalogLifetime.IsCancellationRequested || Jellyfin() is not { } server) return;
        try { await GetPersonalLibraryAsync(server, refresh: false); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException) { }
    }

    private Task OpenPersonalPageAsync(CancellationToken ct, bool refresh)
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
        var server = Jellyfin();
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
            AddShelf(personalHistory, "Recent personal media", history.Where(entry => entry.Title.Personal is { } media &&
                (media.File is not null || server is not null && media.Server == server.Url))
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
        if (server is null)
        {
            Shelves.Children.Add(local);
            return Task.CompletedTask;
        }
        var localTab = new SelectorBarItem { Text = "Local library" };
        var jellyfinTab = new SelectorBarItem { Text = "Jellyfin" };
        var tabs = new SelectorBar { Items = { localTab, jellyfinTab }, SelectedItem = localTab };
        var jellyfinPanel = new StackPanel { Spacing = 14, Visibility = Visibility.Collapsed };
        Shelves.Children.Add(tabs);
        Shelves.Children.Add(new Grid { Children = { local, jellyfinPanel } });
        jellyfinPanel.Children.Add(Heading("Jellyfin library"));
        var queryBox = new TextBox { PlaceholderText = "Search the server library", Width = 275 };
        var search = new Button { Content = "Search server" };
        var more = new Button { Content = "Load more", Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var tiles = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 165, ItemHeight = 264 };
        jellyfinPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { queryBox, search } });
        jellyfinPanel.Children.Add(status);
        jellyfinPanel.Children.Add(tiles);
        jellyfinPanel.Children.Add(more);
        var offset = 0;
        var busy = false;
        var query = "";
        async Task LoadAsync(bool reset)
        {
            if (busy || ct.IsCancellationRequested) return;
            busy = true;
            search.IsEnabled = more.IsEnabled = false;
            if (reset) { offset = 0; query = queryBox.Text.Trim(); tiles.Children.Clear(); }
            status.Text = "Loading Jellyfin…";
            try
            {
                var lookup = offset == 0 && query.Length == 0
                    ? GetPersonalLibraryAsync(server, refresh)
                    : server.ListAsync(offset, query, ct);
                refresh = false;
                var page = await lookup.WaitAsync(ct);
                if (ct.IsCancellationRequested) return;
                foreach (var item in page.Items)
                {
                    var title = item.Type == "Episode" && item.SeriesName is not null
                        ? $"{item.SeriesName} · S{item.ParentIndexNumber} E{item.IndexNumber} · {item.Name}" : item.Name;
                    var movie = new Movie(0, title, null, null, null, null,
                        Personal: new PersonalMedia(null, server.Url, item.Id, item.Etag));
                    var card = Card(movie, history.FirstOrDefault(row => row.Title.PlaybackKey == movie.PlaybackKey));
                    if (card.Content is StackPanel { Children.Count: > 0 } body && body.Children[0] is Grid cover)
                        cover.Children.Add(new Image { Source = new BitmapImage(server.Poster(item.Id)), Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill });
                    tiles.Children.Add(card);
                }
                offset += page.Items.Length;
                more.Visibility = page.Items.Length > 0 && offset < page.TotalRecordCount ? Visibility.Visible : Visibility.Collapsed;
                status.Text = offset == 0 ? "No matching movies or episodes." : "";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException)
            { status.Text = "The Jellyfin library could not be loaded. Check the server and sign-in under Media settings."; }
            finally { search.IsEnabled = more.IsEnabled = true; busy = false; }
        }
        search.Click += async (_, _) => await LoadAsync(true);
        queryBox.KeyDown += async (_, args) => { if (args.Key == Windows.System.VirtualKey.Enter) await LoadAsync(true); };
        more.Click += async (_, _) => await LoadAsync(false);
        var opened = false;
        tabs.SelectionChanged += async (_, _) =>
        {
            var showServer = tabs.SelectedItem == jellyfinTab;
            local.Visibility = showServer ? Visibility.Collapsed : Visibility.Visible;
            jellyfinPanel.Visibility = showServer ? Visibility.Visible : Visibility.Collapsed;
            if (showServer && !opened)
            {
                opened = true;
                await LoadAsync(true);
            }
        };
        return Task.CompletedTask;
    }

    private void AddPersonalMediaSettings()
    {
        var panel = SettingsGroup("Personal media", "Personal media", "Folder");
        var address = new TextBox { Header = "Jellyfin server URL", Text = Jellyfin()?.Url ?? "", MaxWidth = 510, HorizontalAlignment = HorizontalAlignment.Left };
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
                password.Password = "";
                status.Text = "Jellyfin connected. Open Personal media to browse.";
            }
            catch (FormatException ex) { status.Text = ex.Message; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or
                OperationCanceledException or System.ComponentModel.Win32Exception)
            { status.Text = "Jellyfin sign-in failed. Check the address, username, password and connection."; }
            finally { connect.IsEnabled = true; disconnect.IsEnabled = Jellyfin() is not null; }
        };
        disconnect.Click += (_, _) =>
        {
            try
            {
                IntegrationSecrets.Save("Jellyfin", "");
                jellyfin = null;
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
        AddManagedMediaToolSettings(panel);
        AddDownloaderSettings(panel);
        AddMediaToolSettings(panel);
    }
}
