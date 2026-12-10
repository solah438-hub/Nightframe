using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record StreamEdition(int Provider, long Duration, int Width, int Height, string? Identity);
    private sealed record MediaChapter(double Start, double End, string Title, string? Thumbnail = null);
    private readonly Dictionary<string, Dictionary<int, StreamEdition>> editions = [];
    private MediaChapter[] chapters = [];
    private MediaChapter[] importedChapters = [];
    private bool castDismissed;
    private bool pausedCastOpen;
    private string? castTitleKey;
    private bool embeddedCaptionsAvailable;
    private int extrasProbeStep;
    private bool fullscreenProbeStarted;

    private void AdvanceExtrasProbe(PlaybackMessage message)
    {
        if (failoverProbe != "extras" || !message.Advancing) return;
        if (!fullscreenProbeStarted && message.Position >= 3)
        {
            fullscreenProbeStarted = true;
            _ = ProbeFullscreenAsync();
        }
        if (extrasProbeStep == 0 && chapters.Length > 0 && embeddedCaptionsAvailable && message.Position >= 12)
        {
            extrasProbeStep = 1;
            ReplayWithCaptions();
        }
        else if (extrasProbeStep == 1 && message.TemporaryCaptions && message.Position < 6 && seekRequest is null)
        {
            extrasProbeStep = 2;
            LogProbe("Replay verified: media clock rewound and temporary captions are showing.");
        }
        else if (extrasProbeStep == 2 && message.Position >= 12.5 && !message.TemporaryCaptions)
        {
            extrasProbeStep = 3;
            LogProbe("Temporary captions restored after the replay window.");
        }
    }

    private async Task ProbeFullscreenAsync()
    {
        ToggleFullscreen();
        await Task.Delay(350);
        var entered = AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen &&
            NavigationStrip.Visibility == Visibility.Collapsed && PlayerActions.Visibility == Visibility.Collapsed &&
            FullscreenChrome.Visibility == Visibility.Visible;
        await Task.Delay(3700);
        var hidden = FullscreenChrome.Visibility == Visibility.Collapsed;
        LogProbe($"Fullscreen only-player chrome: {entered}. Overlay hid during playback: {hidden}.");
        await ExitFullscreenAsync();
    }

    private void ReplayCaptionsClicked(object sender, RoutedEventArgs args) => ReplayWithCaptions();

    private void ReplayWithCaptions()
    {
        if (player?.CoreWebView2 is not { } core || markerTrack is not { } track || playbackPosition <= 0) return;
        if (subtitleCues.Length == 0 && embeddedCaptionsAvailable)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "temporaryCaptions", track, until = playbackPosition }));
        SeekRelative(-10);
        if (subtitleCues.Length == 0 && !embeddedCaptionsAvailable)
            PlayerStatus.Text = "Rewound 10 seconds. This source offers no exposed captions. You can load a subtitle file.";
    }

    private void ObserveEdition(Movie movie, int provider, long duration, PlaybackMessage message)
    {
        if (!editions.TryGetValue(movie.PlaybackKey, out var versions)) editions[movie.PlaybackKey] = versions = [];
        var edition = new StreamEdition(provider, duration, message.Width, message.Height, message.Identity);
        if (!versions.TryGetValue(provider, out var last) || edition != last) versions[provider] = edition;
        embeddedCaptionsAvailable = message.CaptionAvailable;
    }

    private async void EditionsClicked(object sender, RoutedEventArgs args)
    {
        if (playing is not { } title) return;
        editions.TryGetValue(title.PlaybackKey, out var known);
        var versions = new StackPanel { Spacing = 9 };
        var dialog = new ContentDialog { Title = "Playback editions", XamlRoot = Root.XamlRoot, CloseButtonText = "Done", Content = versions };
        versions.Children.Add(new TextBlock { Text = "Use measured runtimes and aspect ratios to compare sources. Sources without a direct-asset identity cannot be verified as the same cut.", TextWrapping = TextWrapping.Wrap });
        foreach (var (name, index) in ProviderNames.Select((name, index) => (name, index)))
        {
            var label = "Measure on playback";
            if (known is not null && known.TryGetValue(index, out var item))
            {
                var runtime = TimeSpan.FromMilliseconds(item.Duration);
                var aspect = item.Height > 0 ? $"  ·  {(double)item.Width / item.Height:F2}:1  ·  {item.Width}×{item.Height}" : "";
                label = $"{runtime:h\\:mm\\:ss}{aspect}  ·  {(item.Identity is null ? "Unverified asset" : "Direct asset")}";
            }
            var button = new Button { Content = $"{name}  ·  {label}", HorizontalAlignment = HorizontalAlignment.Stretch };
            if (index == Provider.SelectedIndex) LucideMotion.SetButton(button, "Check", $"{name}  ·  {label}");
            button.Click += (_, _) =>
            {
                dialog.Hide();
                if (playing?.PlaybackKey == title.PlaybackKey) Provider.SelectedIndex = index;
            };
            versions.Children.Add(button);
        }
        await dialog.ShowAsync();
    }

    private async void ChaptersClicked(object sender, RoutedEventArgs args)
    {
        if (playing is not { } title) return;
        var panel = new StackPanel { Spacing = 8 };
        var dialog = new ContentDialog { Title = "Chapters", CloseButtonText = "Done", XamlRoot = Root.XamlRoot,
            Content = new ScrollViewer { Content = panel, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        var items = importedChapters.Length > 0 ? importedChapters : chapters;
        panel.Children.Add(new TextBlock
        {
            Text = items.Length == 0 ? "This stream exposes no chapter cues. Load a chapter WebVTT file to add navigation." :
                "Chapter frames appear when captured from the stream. Other chapters use title artwork.",
            TextWrapping = TextWrapping.Wrap
        });
        var open = new Button { Content = "Load chapter WebVTT…" };
        open.Click += async (_, _) => { dialog.Hide(); await ImportChaptersAsync(title); };
        panel.Children.Add(open);
        foreach (var item in items.Where(item => item.Start < playbackDuration / 1000d).Take(150))
        {
            var art = new Image { Width = 104, Height = 58, Stretch = Stretch.UniformToFill };
            if (item.Thumbnail is { } thumbnail) SetChapterThumbnail(art, thumbnail);
            else SetArtwork(art, title.BackdropUri ?? title.PosterUri);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            row.Children.Add(new Border { Background = ArtworkPlaceholder, CornerRadius = new CornerRadius(5), Child = art });
            row.Children.Add(new TextBlock { Text = $"{TimeSpan.FromSeconds(item.Start):h\\:mm\\:ss}   {item.Title}", VerticalAlignment = VerticalAlignment.Center });
            var jump = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch };
            jump.Click += (_, _) =>
            {
                dialog.Hide();
                if (playing?.PlaybackKey == title.PlaybackKey) RequestSeek(0, item.Start, relative: true);
            };
            panel.Children.Add(jump);
        }
        await dialog.ShowAsync();
    }

    private async Task ImportChaptersAsync(Movie title)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".vtt");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null || playing?.PlaybackKey != title.PlaybackKey) return;
            if ((await file.GetBasicPropertiesAsync()).Size > 2_000_000) { PlayerStatus.Text = "Choose a chapter file smaller than 2 MB."; return; }
            var cues = Subtitles.Parse(await FileIO.ReadTextAsync(file));
            if (playing?.PlaybackKey != title.PlaybackKey) return;
            importedChapters = cues.Select(cue => new MediaChapter(cue.Start, cue.End, cue.Text)).ToArray();
            ChaptersClicked(ChaptersButton, new RoutedEventArgs());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { PlayerStatus.Text = "Nightframe couldn’t open that chapter file."; }
    }

    private static async void SetChapterThumbnail(Image target, string data)
    {
        if (!data.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) || data.Length > 18000) return;
        try
        {
            var bytes = Convert.FromBase64String(data[23..]);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using var writer = new Windows.Storage.Streams.DataWriter(stream);
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
            stream.Seek(0);
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bitmap.SetSourceAsync(stream);
            target.Source = bitmap;
        }
        catch (Exception ex) when (ex is FormatException or IOException or System.Runtime.InteropServices.COMException) { }
    }

    private void DismissCastClicked(object sender, RoutedEventArgs args)
    {
        castDismissed = true;
        PauseCastPanel.Visibility = Visibility.Collapsed;
        pausedCastOpen = false;
    }

    private void HidePauseCast()
    {
        PauseCastPanel.Visibility = Visibility.Collapsed;
        pausedCastOpen = false;
    }

    private async Task ShowPauseCastAsync(Movie title, CancellationToken cancellation)
    {
        if (pausedCastOpen || castDismissed || !settings.PauseCast || !mediaPaused || mediaEnded || !confirmedPlaying ||
            AppWindow.Presenter.Kind is Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay or
                Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) return;
        pausedCastOpen = true;
        PauseCastPanel.Visibility = Visibility.Visible;
        if (castTitleKey == title.TitleKey) return;
        CastStrip.Children.Clear();
        try
        {
            var cast = title.Credits?.Cast;
            if (cast is null && catalog.IsConnected) cast = (await catalog.DetailsAsync(title, cancellation)).Credits?.Cast;
            if (cancellation.IsCancellationRequested) return;
            castTitleKey = title.TitleKey;
            foreach (var actor in (cast ?? []).Take(10))
            {
                var portrait = new Image { Width = 66, Height = 88, Stretch = Stretch.UniformToFill };
                SetArtwork(portrait, Movie.ImageUrl(actor.Profile, "w185"));
                CastStrip.Children.Add(new StackPanel { Width = 99, Spacing = 4, Children =
                {
                    new Border { Background = ArtworkPlaceholder, CornerRadius = new CornerRadius(6), Child = portrait },
                    new TextBlock { Text = actor.Name, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = actor.Character ?? "", Opacity = .72, TextTrimming = TextTrimming.CharacterEllipsis }
                } });
            }
            if (CastStrip.Children.Count == 0) CastStrip.Children.Add(new TextBlock { Text = "Cast details are unavailable." });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception) { if (!cancellation.IsCancellationRequested) HidePauseCast(); }
    }
}
