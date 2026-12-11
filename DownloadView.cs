using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;

namespace Nightframe;

public sealed partial class MainWindow
{
    private string DownloadIndex => Path.Combine(stateDirectory, "downloads");
    private bool downloadDialogOpen;

    private async Task<bool> ChooseDownloadFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return false;
        settings.DownloadFolder = folder.Path;
        SaveSettings();
        return true;
    }

    private void AddDownloaderSettings(StackPanel panel)
    {
        panel.Children.Add(Heading("Downloads"));
        var path = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void ShowPath() => path.Text = string.IsNullOrWhiteSpace(settings.DownloadFolder)
            ? "Choose a folder here or the first time you use the downloader." : settings.DownloadFolder;
        ShowPath();
        var choose = new Button { Content = "Choose download folder" };
        choose.Click += async (_, _) =>
        {
            try { if (await ChooseDownloadFolderAsync()) ShowPath(); }
            catch (System.Runtime.InteropServices.COMException) { path.Text = "Windows couldn’t open the folder picker."; }
        };
        panel.Children.Add(path);
        panel.Children.Add(choose);
        AddExecutableSetting(panel, "yt-dlp executable", settings.YtDlp, file => settings.YtDlp = file);
        panel.Children.Add(new HyperlinkButton
        {
            Content = "Get yt-dlp for Windows",
            NavigateUri = new Uri("https://github.com/yt-dlp/yt-dlp/releases/latest")
        });
    }

    private async Task ShowDownloadDialogAsync()
    {
        if (downloadDialogOpen) return;
        downloadDialogOpen = true;
        try
        {
            if (!Directory.Exists(settings.DownloadFolder) && !await ChooseDownloadFolderAsync()) return;
            await ShowDownloadFormAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            SetStatus("Nightframe couldn’t open the downloader or its download folder.");
        }
        finally { downloadDialogOpen = false; }
    }

    private async Task ShowDownloadFormAsync()
    {
        var folder = settings.DownloadFolder;
        var tool = MediaTools.Find(settings.YtDlp, "yt-dlp.exe");
        var ffmpeg = MediaTools.Find(settings.Ffmpeg, "ffmpeg.exe");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(catalogLifetime.Token);
        var ct = lifetime.Token;
        var link = new TextBox { Header = "Video or playlist link", PlaceholderText = "Paste a link" };
        var playlist = new CheckBox { Content = "Use playlist", MinWidth = 0 };
        var inspect = new Button { Content = "Inspect link", IsEnabled = tool is not null };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = tool is null ? "Install yt-dlp under Settings → Personal media → Media tools." : "" };
        var working = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var quality = new ComboBox { Header = "Quality", HorizontalAlignment = HorizontalAlignment.Stretch,
            DisplayMemberPath = nameof(MediaDownloads.Quality.Label) };
        var cap = new ComboBox { Header = "Playlist quality", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Best available", "Up to 2160p", "Up to 1080p", "Up to 720p", "Up to 480p" }, SelectedIndex = 0 };
        int?[] heights = [null, 2160, 1080, 720, 480];
        var title = new TextBox { Header = "Library title", MaxLength = 200 };
        var description = new TextBox { Header = "Description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 72, MaxHeight = 78, MaxLength = 8000 };
        var year = new TextBox { Header = "Release year", Width = 115, MaxLength = 4, HorizontalAlignment = HorizontalAlignment.Left };
        var sourceArtwork = new CheckBox { Content = "Use source thumbnails", IsChecked = true, MinWidth = 0 };
        var artwork = new Button { Content = "Choose image" };
        var matchArtwork = new Button { Content = "Match with TMDB", IsEnabled = catalog.IsConnected };
        ToolTipService.SetToolTip(matchArtwork, catalog.IsConnected ? "Search for a poster and backdrop" : "Connect TMDB in Settings to match artwork");
        var resetArtwork = new Button { Content = "Clear selected artwork", Visibility = Visibility.Collapsed };
        var artworkPreview = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
        var artworkLabel = new TextBlock { Text = "Source artwork preview", TextTrimming = TextTrimming.CharacterEllipsis };
        var artworkBox = new Border { Height = 100, CornerRadius = new CornerRadius(8),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(0x191818)), Child = artworkPreview };
        var destination = new TextBlock { Text = folder, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(destination, folder);
        string? artworkFile = null;
        BitmapSource? artworkOverride = null;
        ArtworkMatch? match = null;
        MediaDownloads.Source? source = null;
        Uri? inspectedUrl = null;
        DownloadRequest[] submission = [];
        Task pending = Task.CompletedTask;
        var busy = false;
        var showPlaylist = false;

        var playlistTitle = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 180,
            DisplayMemberPath = nameof(MediaDownloads.PlaylistEntry.Title), IsMultiSelectCheckBoxEnabled = true };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Playlist videos");
        var selectAll = new Button { Content = "Select all" };
        var selectNone = new Button { Content = "Clear selection" };
        var selectionCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var items = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed, Children =
        {
            playlistTitle,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { selectAll, selectNone, selectionCount } },
            list
        } };
        var details = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed, Children = { title, description, year } };
        var left = new StackPanel { Spacing = 8, Children =
        {
            link, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { inspect, playlist } },
            items, details
        } };
        var artTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { artwork, matchArtwork } };
        var single = new StackPanel { Spacing = 6, Children = { artTools, artworkLabel, resetArtwork, quality } };
        var imageOptions = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed,
            Children = { artworkBox, sourceArtwork, single, cap } };
        var right = new StackPanel { Spacing = 7, Children =
        {
            imageOptions, new TextBlock { Text = "Save to", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
            destination, working, status
        } };
        var columns = new Grid { ColumnSpacing = 24, RowSpacing = 10 };
        columns.Children.Add(left);
        columns.Children.Add(right);
        var scroll = new ScrollViewer
        {
            Content = columns, Padding = new Thickness(24, 10, 24, 14),
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var queue = new Button
        {
            Content = "Add to download queue", IsEnabled = false,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(ActiveTheme.Accent)),
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(ActiveTheme.Ink))
        };
        var close = new Button { Content = "Close" };
        var footer = new Border
        {
            BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(0x292323)),
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 12, 20, 12),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right, Children = { close, queue } }
        };
        var heading = Heading("Download from link");
        heading.Margin = new Thickness(24, 18, 24, 2);
        var sheet = new Border
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(ActiveTheme.Panel)),
            BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(0x383030)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Children = { heading, scroll, footer } }
        };
        var overlay = new Grid
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(190, 0, 0, 0)),
            Children = { sheet }
        };
        var popup = new Popup { XamlRoot = Root.XamlRoot, Child = overlay };
        var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        popup.Closed += (_, _) => dismissed.TrySetResult();
        close.Click += (_, _) => popup.IsOpen = false;
        overlay.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape) return;
            args.Handled = true;
            popup.IsOpen = false;
        };
        var layoutWidth = false;
        void Fit()
        {
            overlay.Width = Root.ActualWidth;
            overlay.Height = Root.ActualHeight;
            sheet.Width = Math.Min(950, Math.Max(1, overlay.Width - 32));
            scroll.MaxHeight = Math.Max(90, overlay.Height - 145);
            var twoColumns = sheet.Width >= 660;
            if (twoColumns == layoutWidth && columns.ColumnDefinitions.Count + columns.RowDefinitions.Count > 0) return;
            layoutWidth = twoColumns;
            columns.ColumnDefinitions.Clear();
            columns.RowDefinitions.Clear();
            Grid.SetColumn(right, twoColumns ? 1 : 0);
            Grid.SetRow(right, twoColumns ? 0 : 1);
            if (twoColumns)
            {
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            else
            {
                columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
        }

        void RefreshAction()
        {
            selectionCount.Text = $"{list.SelectedItems.Count} selected";
            queue.IsEnabled = !busy && inspectedUrl is not null &&
                (showPlaylist ? list.SelectedItems.Count > 0 : quality.SelectedIndex >= 0);
        }

        void ClearInspection()
        {
            inspectedUrl = null;
            details.Visibility = items.Visibility = imageOptions.Visibility = Visibility.Collapsed;
            list.ItemsSource = null;
            RefreshAction();
        }

        void SetBusy(bool value)
        {
            busy = value;
            link.IsEnabled = playlist.IsEnabled = !value;
            inspect.IsEnabled = !value && tool is not null;
            working.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            RefreshAction();
        }

        void ShowPreview()
        {
            artworkPreview.Tag = null;
            artworkPreview.Opacity = 1;
            if (artworkOverride is not null) artworkPreview.Source = artworkOverride;
            else if (match is not null) SetArtwork(artworkPreview, match.Title.PosterUri ?? match.Title.BackdropUri);
            else if (sourceArtwork.IsChecked == true && MediaDownloads.WebLink(source?.Thumbnail) is { } thumbnail)
                SetArtwork(artworkPreview, thumbnail.AbsoluteUri);
            else artworkPreview.Source = null;
            resetArtwork.Visibility = artworkOverride is null && match is null ? Visibility.Collapsed : Visibility.Visible;
            artworkLabel.Text = artworkFile is not null ? Path.GetFileName(artworkFile)
                : match is not null ? $"TMDB · {match.Title.Title}"
                : sourceArtwork.IsChecked == true ? "Source thumbnail, when available" : "No artwork selected";
        }

        link.TextChanged += (_, _) => ClearInspection();
        playlist.Checked += (_, _) => ClearInspection();
        playlist.Unchecked += (_, _) => ClearInspection();
        list.SelectionChanged += (_, _) => RefreshAction();
        selectAll.Click += (_, _) => list.SelectAll();
        selectNone.Click += (_, _) => list.SelectedItems.Clear();
        quality.SelectionChanged += (_, _) => RefreshAction();
        sourceArtwork.Checked += (_, _) => ShowPreview();
        sourceArtwork.Unchecked += (_, _) => ShowPreview();
        resetArtwork.Click += (_, _) => { artworkFile = null; artworkOverride = null; match = null; ShowPreview(); };

        async Task InspectAsync()
        {
            if (busy || tool is null) return;
            ClearInspection();
            SetBusy(true);
            status.Text = "Reading the source…";
            try
            {
                var url = MediaDownloads.ParseLink(link.Text);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(75));
                var result = await MediaDownloads.InspectLinkAsync(tool, url, playlist.IsChecked == true, timeout.Token);
                if (ct.IsCancellationRequested) return;
                source = result;
                match = null;
                artworkFile = null;
                artworkOverride = null;
                showPlaylist = result.Entries is not null;
                if (showPlaylist)
                {
                    var entries = MediaDownloads.PlaylistItems(result);
                    if (entries.Length == 0)
                        throw new InvalidDataException("This playlist has no available video links.");
                    playlistTitle.Text = result.Title ?? "Playlist";
                    list.ItemsSource = entries;
                    items.Visibility = Visibility.Visible;
                    status.Text = "Select the videos to queue.";
                }
                else
                {
                    var choices = MediaDownloads.Qualities(result, ffmpeg is not null);
                    if (choices.Length == 0)
                        throw new InvalidDataException(ffmpeg is null && MediaDownloads.Qualities(result, true).Length > 0
                            ? "Install FFmpeg under Media tools to combine picture and sound."
                            : "The source returned no supported downloadable video formats.");
                    quality.ItemsSource = choices;
                    quality.SelectedIndex = 0;
                    var name = string.IsNullOrWhiteSpace(result.Title) ? "Untitled video" : result.Title;
                    title.Text = name[..Math.Min(200, name.Length)];
                    var synopsis = result.Description ?? "";
                    description.Text = synopsis[..Math.Min(8000, synopsis.Length)];
                    year.Text = "";
                    details.Visibility = Visibility.Visible;
                    status.Text = "";
                }
                cap.Visibility = showPlaylist ? Visibility.Visible : Visibility.Collapsed;
                single.Visibility = showPlaylist ? Visibility.Collapsed : Visibility.Visible;
                imageOptions.Visibility = Visibility.Visible;
                inspectedUrl = url;
                ShowPreview();
            }
            catch (ArgumentException ex) { status.Text = ex.Message; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (OperationCanceledException) { status.Text = "The source took too long to respond."; }
            catch (InvalidDataException ex) { status.Text = ex.Message; }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
            { status.Text = "Couldn’t read this link. Check the URL or update yt-dlp and try again."; }
            finally { SetBusy(false); }
        }
        inspect.Click += (_, _) => pending = InspectAsync();
        link.KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter || busy || tool is null) return;
            args.Handled = true;
            pending = InspectAsync();
        };
        artwork.Click += async (_, _) =>
        {
            try
            {
                var file = await PickFileAsync([".jpg", ".jpeg", ".png", ".webp"]);
                if (file is null || ct.IsCancellationRequested) return;
                var image = await ReadLocalImageAsync(file);
                if (ct.IsCancellationRequested) return;
                artworkFile = file.Path;
                artworkOverride = image;
                match = null;
                ShowPreview();
            }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException)
            { status.Text = "Windows couldn’t open that artwork file."; }
        };
        matchArtwork.Click += async (_, _) =>
        {
            var selected = await PickDownloadArtworkAsync(scroll, footer, heading, title.Text.Trim(), ct);
            if (selected is null || ct.IsCancellationRequested) return;
            match = selected;
            artworkFile = null;
            artworkOverride = null;
            ShowPreview();
            matchArtwork.Focus(FocusState.Programmatic);
        };

        queue.Click += (_, _) =>
        {
            if (busy || tool is null || inspectedUrl is not { } url) return;
            if (showPlaylist)
            {
                var selected = list.SelectedItems.OfType<MediaDownloads.PlaylistEntry>().ToHashSet();
                submission = MediaDownloads.PlaylistItems(source!).Where(selected.Contains).Select(item =>
                    new DownloadRequest(item.Link, item.Title, folder, tool, ffmpeg, null, heights[cap.SelectedIndex],
                        null, null, 0, null, sourceArtwork.IsChecked == true)).ToArray();
                if (submission.Length > 0) popup.IsOpen = false;
                return;
            }
            var name = title.Text.Trim();
            var release = year.Text.Trim();
            if (quality.SelectedItem is not MediaDownloads.Quality choice ||
                name.Length == 0 || (release.Length != 0 && (release.Length != 4 || !release.All(char.IsAsciiDigit))))
            {
                status.Text = "Enter a title, choose a quality, and leave the year blank or enter four digits.";
                return;
            }
            submission = [new DownloadRequest(url, name, folder, tool, ffmpeg, choice, null, description.Text.Trim(),
                release, source is null ? 0 : MediaDownloads.Minutes(source), artworkFile, sourceArtwork.IsChecked == true,
                match?.Artwork)];
            popup.IsOpen = false;
        };

        void Resized(object sender, SizeChangedEventArgs args) => Fit();
        Fit();
        Root.SizeChanged += Resized;
        using var closedWithWindow = ct.Register(() => Root.DispatcherQueue.TryEnqueue(() => popup.IsOpen = false));
        try
        {
            popup.IsOpen = true;
            link.Focus(FocusState.Programmatic);
            await dismissed.Task;
        }
        finally
        {
            Root.SizeChanged -= Resized;
            lifetime.Cancel();
        }
        await pending;
        if (submission.Length > 0 && !catalogLifetime.IsCancellationRequested) QueueDownloads(submission);
    }
}
