using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Nightframe;

public sealed partial class MainWindow
{
    private SubtitleCue[] subtitleCues = [];
    private double subtitleDelay;

    private async void PickSubtitleClicked(object sender, RoutedEventArgs args)
    {
        SubtitleMenu.Hide();
        var title = playing;
        if (title is null) return;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".srt");
            picker.FileTypeFilter.Add(".vtt");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file is null || playing?.PlaybackKey != title.PlaybackKey) return;
            await ApplySubtitleFileAsync(file, title, 0, remember: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            PlayerStatus.Text = "Nightframe couldn’t open that subtitle file.";
        }
    }

    private async Task RestoreSubtitleAsync(Movie title)
    {
        var saved = Preference(title);
        if (saved.SubtitleFile is null) return;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(saved.SubtitleFile);
            if (currentSubtitlePath is null) await ApplySubtitleFileAsync(file, title, saved.Offset, remember: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
    }

    private async Task ApplySubtitleFileAsync(StorageFile file, Movie title, double offset, bool remember)
    {
        var properties = await file.GetBasicPropertiesAsync();
        if (properties.Size > 8_000_000)
        {
            if (remember) PlayerStatus.Text = "Choose an SRT or WebVTT file smaller than 8 MB.";
            return;
        }
        var cues = Subtitles.Parse(await FileIO.ReadTextAsync(file));
        if (playing?.PlaybackKey != title.PlaybackKey || !remember && currentSubtitlePath is not null) return;
        if (cues.Length == 0)
        {
            if (remember) PlayerStatus.Text = "No valid subtitle cues were found in that file.";
            return;
        }
        subtitleCues = cues;
        subtitleDelay = offset;
        currentSubtitlePath = file.Path;
        SubtitleFileLabel.Text = file.Name;
        SetSubtitleControls(true);
        UpdateSubtitleTiming();
        if (remember) StorePreference(old => old with { SubtitleFile = file.Path, Offset = offset });
    }

    private void SubtitleEarlierClicked(object sender, RoutedEventArgs args) => AdjustSubtitle(-.25);
    private void SubtitleLaterClicked(object sender, RoutedEventArgs args) => AdjustSubtitle(.25);
    private void SubtitleResetClicked(object sender, RoutedEventArgs args)
    {
        subtitleDelay = 0;
        UpdateSubtitleTiming();
        StorePreference(old => old with { Offset = 0 });
    }

    private void StopSubtitlesClicked(object sender, RoutedEventArgs args)
    {
        StorePreference(old => old with { SubtitleFile = null, Offset = 0 });
        ClearSubtitles();
    }

    private void AdjustSubtitle(double adjustment)
    {
        subtitleDelay = Math.Clamp(subtitleDelay + adjustment, -600, 600);
        UpdateSubtitleTiming();
        StorePreference(old => old with { Offset = subtitleDelay });
    }

    private void UpdateSubtitleTiming()
    {
        SubtitleOffset.Text = $"{subtitleDelay:+0.00;-0.00;0.00} s";
        UpdateSubtitleOverlay();
    }

    private void UpdateSubtitleOverlay()
    {
        var caption = markerTrack is null ? "" : Subtitles.CaptionAt(subtitleCues, playbackPosition, subtitleDelay);
        if (SubtitleText.Text != caption) SubtitleText.Text = caption;
        SubtitleOverlay.Visibility = caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearSubtitles()
    {
        subtitleCues = [];
        currentSubtitlePath = null;
        subtitleDelay = 0;
        SubtitleFileLabel.Text = "No local subtitles loaded";
        SetSubtitleControls(false);
        UpdateSubtitleTiming();
    }

    private void SetSubtitleControls(bool enabled)
    {
        SubtitleTiming.Opacity = enabled ? 1 : .5;
        SubtitleEarlier.IsEnabled = enabled;
        SubtitleLater.IsEnabled = enabled;
        SubtitleReset.IsEnabled = enabled;
        StopSubtitles.IsEnabled = enabled;
    }
}
