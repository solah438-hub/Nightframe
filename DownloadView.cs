using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

    private async Task ShowDownloadDialogAsync(Action refresh)
    {
        if (downloadDialogOpen) return;
        downloadDialogOpen = true;
        try
        {
            if (!Directory.Exists(settings.DownloadFolder) && !await ChooseDownloadFolderAsync()) return;
            await ShowDownloadFormAsync(refresh);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            SetStatus("Nightframe couldn’t open the downloader or its download folder.");
        }
        finally { downloadDialogOpen = false; }
    }

    private async Task ShowDownloadFormAsync(Action refresh)
    {
        var folder = settings.DownloadFolder;
        var tool = MediaTools.Find(settings.YtDlp, "yt-dlp.exe");
        var ffmpeg = MediaTools.Find(settings.Ffmpeg, "ffmpeg.exe");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(catalogLifetime.Token);
        var ct = lifetime.Token;
        var link = new TextBox { Header = "Video link", PlaceholderText = "https://…" };
        var inspect = new Button { Content = "Check available qualities", IsEnabled = tool is not null };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        if (tool is null) status.Text = "Install yt-dlp in Settings → Personal media → Media tools, then reopen the downloader.";
        var progress = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var quality = new ComboBox { Header = "Quality", HorizontalAlignment = HorizontalAlignment.Stretch,
            DisplayMemberPath = nameof(MediaDownloads.Quality.Label) };
        var title = new TextBox { Header = "Library title", MaxLength = 200 };
        var description = new TextBox { Header = "Description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 100, MaxLength = 8000 };
        var year = new TextBox { Header = "Release year", Width = 125, MaxLength = 4 };
        var artworkLabel = new TextBlock { Text = "No artwork selected", TextTrimming = TextTrimming.CharacterEllipsis };
        var artwork = new Button { Content = "Choose artwork" };
        var artworkPreview = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
        var artworkRow = new Grid { ColumnSpacing = 12 };
        artworkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        artworkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        artworkRow.Children.Add(new Border { Height = 65, CornerRadius = new CornerRadius(7),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(0x1B1918)), Child = artworkPreview });
        var artworkActions = new StackPanel { Spacing = 4, Children = { artwork, artworkLabel } };
        Grid.SetColumn(artworkActions, 1);
        artworkRow.Children.Add(artworkActions);
        string? artworkFile = null;
        var fields = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed,
            Children = { quality, title, description, year, artworkRow } };
        var content = new StackPanel { Spacing = 10, Children =
        {
            link, inspect, fields,
            new TextBlock { Text = $"Save to {folder}", TextWrapping = TextWrapping.Wrap }, progress, status
        } };
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Download from link",
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ColorOf(ActiveTheme.Panel)),
            Content = new ScrollViewer { Content = content, MaxHeight = 490 },
            PrimaryButtonText = "Download & add", CloseButtonText = "Close", IsPrimaryButtonEnabled = false };
        MediaDownloads.Source? source = null;
        Uri? inspectedUrl = null;
        Task pending = Task.CompletedTask;
        var busy = false;

        void SetBusy(bool value)
        {
            busy = value;
            link.IsEnabled = fields.IsHitTestVisible = !value;
            inspect.IsEnabled = !value && tool is not null;
            dialog.IsPrimaryButtonEnabled = !value && inspectedUrl is not null && quality.SelectedIndex >= 0;
            dialog.CloseButtonText = value ? "Cancel" : "Close";
            progress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        link.TextChanged += (_, _) =>
        {
            inspectedUrl = null;
            fields.Visibility = Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = false;
        };
        async Task InspectAsync()
        {
            if (busy || tool is null) return;
            inspectedUrl = null;
            fields.Visibility = Visibility.Collapsed;
            SetBusy(true);
            status.Text = "Checking the source for available video formats…";
            try
            {
                var url = MediaDownloads.ParseLink(link.Text);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                source = await MediaDownloads.InspectAsync(tool, url, timeout.Token);
                var choices = MediaDownloads.Qualities(source, ffmpeg is not null);
                if (choices.Length == 0)
                {
                    status.Text = ffmpeg is null && MediaDownloads.Qualities(source, true).Length > 0
                        ? "Choose FFmpeg under Settings → Personal media to merge this video’s picture and sound."
                        : "The source returned no supported downloadable video formats.";
                    return;
                }
                inspectedUrl = url;
                quality.ItemsSource = choices;
                quality.SelectedIndex = 0;
                var name = string.IsNullOrWhiteSpace(source.Title) ? "Untitled video" : source.Title;
                title.Text = name[..Math.Min(200, name.Length)];
                var synopsis = source.Description ?? "";
                description.Text = synopsis[..Math.Min(8000, synopsis.Length)];
                fields.Visibility = Visibility.Visible;
                status.Text = ffmpeg is null ? "Configure FFmpeg to see qualities with separate audio and video tracks." : "";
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
                artworkPreview.Source = image;
                artworkFile = file.Path;
                artworkLabel.Text = file.Name;
            }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException)
            { status.Text = "Windows couldn’t open that artwork file."; }
        };

        async Task DownloadAsync()
        {
            if (busy || tool is null || inspectedUrl is not { } url || quality.SelectedItem is not MediaDownloads.Quality choice) return;
            var name = title.Text.Trim();
            var release = year.Text.Trim();
            if (name.Length == 0 || (release.Length != 0 && (release.Length != 4 || !release.All(char.IsAsciiDigit))))
            {
                status.Text = "Enter a title and leave the year blank or use four digits.";
                return;
            }
            SetBusy(true);
            status.Text = $"Downloading {choice.Label}…";
            try
            {
                await MediaDownloads.SaveAsync(tool, ffmpeg, folder, DownloadIndex, url, choice, name,
                    description.Text.Trim(), release, (int)Math.Clamp(Math.Round((source?.Duration ?? 0) / 60), 0, int.MaxValue),
                    artworkFile, ct);
                refresh();
                dialog.Hide();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { status.Text = "Download couldn’t finish. Check the source and available space in the download folder."; }
            finally { SetBusy(false); }
        }
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            pending = DownloadAsync();
        };
        await dialog.ShowAsync();
        lifetime.Cancel();
        await pending;
    }
}
