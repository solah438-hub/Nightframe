using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;

namespace Nightframe;

public sealed partial class MainWindow
{
    private void AddMediaToolSettings(StackPanel panel)
    {
        panel.Children.Add(Heading("Local analysis tools"));
        panel.Children.Add(new TextBlock { Text = "Nightframe can use FFmpeg and ffsubsync from PATH or from executable files you select.",
            TextWrapping = TextWrapping.Wrap });
        AddExecutableSetting(panel, "FFmpeg executable", settings.Ffmpeg, file => settings.Ffmpeg = file);
        AddExecutableSetting(panel, "ffsubsync executable", settings.Ffsubsync, file => settings.Ffsubsync = file);
        panel.Children.Add(new HyperlinkButton { Content = "Get FFmpeg", NavigateUri = new Uri("https://ffmpeg.org/download.html#build-windows") });
        panel.Children.Add(new HyperlinkButton { Content = "ffsubsync setup guide", NavigateUri = new Uri("https://ffsubsync.readthedocs.io/en/latest/installation.html") });
    }

    private void AddExecutableSetting(StackPanel panel, string label, string value, Action<string> update)
    {
        var field = new TextBox { Header = label, Text = value, PlaceholderText = "Use PATH", MinWidth = 255 };
        field.TextChanged += (_, _) => { update(field.Text.Trim()); SaveSettings(); };
        var choose = new Button { Content = "Browse", VerticalAlignment = VerticalAlignment.Bottom };
        choose.Click += async (_, _) =>
        {
            try
            {
                var file = await PickFileAsync([".exe"]);
                if (file is not null) field.Text = file.Path;
            }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException) { }
        };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { field, choose } });
    }

    private string? LocalMarkerPath()
    {
        if (nativeFile is null || playbackIdentity is null) return null;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(playbackIdentity)));
        return Path.Combine(stateDirectory, "local-segments", key + ".json");
    }

    private void RestoreLocalMarkers()
    {
        AutoAlignButton.Visibility = AnalyzeMarkersButton.Visibility = Visibility.Visible;
        if (LocalMarkerPath() is not { } path) return;
        try
        {
            var saved = JsonSerializer.Deserialize<SkipMarker[]>(File.ReadAllText(path)) ?? [];
            markers = saved.Where(marker => marker.Source == MarkerSource.Local && marker.Start >= 0 &&
                marker.End > marker.Start && marker.End <= playbackDuration / 1000d + .5).ToArray();
            UpdateSkipButton();
        }
        catch (IOException) { }
        catch (JsonException) { }
    }

    private async void AnalyzeMarkersClicked(object sender, RoutedEventArgs args)
    {
        PlayerOptions.Hide();
        if (nativeFile is not { } file || playbackAttempt is not { } attempt || !nativeReady ||
            LocalMarkerPath() is not { } markerFile) return;
        var ffmpeg = MediaTools.Find(settings.Ffmpeg, "ffmpeg.exe");
        if (ffmpeg is null) { PlayerStatus.Text = "Choose FFmpeg under Settings → Personal media to detect local markers."; return; }
        var choose = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Analyze intro and credits",
            Content = new TextBlock { Text = "Scan this file for named chapters and possible end credits. A second episode lets Nightframe look for a recurring intro.",
                TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Analyze this file", SecondaryButtonText = "Compare an episode",
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        AnalyzeMarkersButton.IsEnabled = false;
        try
        {
            var choice = await choose.ShowAsync();
            if (choice == ContentDialogResult.None || attempt.IsCancellationRequested) return;
            string? reference = null;
            if (choice == ContentDialogResult.Secondary)
            {
                reference = (await PickFileAsync(VideoExtensions))?.Path;
                if (reference is null || attempt.IsCancellationRequested) return;
                if (string.Equals(file.Path, reference, StringComparison.OrdinalIgnoreCase))
                { PlayerStatus.Text = "Choose a different episode as the reference."; return; }
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(6));
            PlayerStatus.Text = "Analyzing local intro and credits…";
            var duration = playbackDuration / 1000d;
            var found = await Task.Run(() => MediaTools.AnalyzeAsync(ffmpeg, file.Path, reference, duration, timeout.Token), timeout.Token);
            if (attempt.IsCancellationRequested) return;
            if (found.Length == 0) { PlayerStatus.Text = "No reliable intro or credits candidates were detected."; return; }
            var confirm = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Review suggested skip markers",
                Content = new TextBlock { Text = string.Join("\n", found.Select(marker =>
                    $"{marker.Kind}: {TimeSpan.FromSeconds(marker.Start):g} to {TimeSpan.FromSeconds(marker.End):g}")), TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Save markers", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || attempt.IsCancellationRequested)
            { if (!attempt.IsCancellationRequested) PlayerStatus.Text = "Local markers were not saved."; return; }
            Directory.CreateDirectory(Path.GetDirectoryName(markerFile)!);
            File.WriteAllText(markerFile + ".tmp", JsonSerializer.Serialize(found));
            File.Move(markerFile + ".tmp", markerFile, true);
            markers = found;
            markerDecision = "Confirmed local skip markers for this file.";
            UpdateSkipButton();
            PlayerStatus.Text = markerDecision;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or
            JsonException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        { if (!attempt.IsCancellationRequested) PlayerStatus.Text = "Local marker analysis couldn’t finish. Check FFmpeg and the selected video."; }
        finally { AnalyzeMarkersButton.IsEnabled = true; }
    }

    private async void AlignSubtitlesClicked(object sender, RoutedEventArgs args)
    {
        SubtitleMenu.Hide();
        if (nativeFile is not { } video || playbackAttempt is not { } attempt || playing is not { } title) return;
        if (subtitleCues.Length == 0)
        {
            PlayerStatus.Text = "Load an SRT or WebVTT subtitle before aligning it.";
            return;
        }
        var ffmpeg = MediaTools.Find(settings.Ffmpeg, "ffmpeg.exe");
        var sync = MediaTools.Find(settings.Ffsubsync, "ffsubsync.exe") ?? MediaTools.Find(settings.Ffsubsync, "ffs.exe");
        if (ffmpeg is null || sync is null)
        { PlayerStatus.Text = "Choose FFmpeg and ffsubsync under Settings → Personal media."; return; }
        var folder = Path.Combine(stateDirectory, "aligned-subtitles", Guid.NewGuid().ToString("N"));
        var original = Path.Combine(folder, "input.srt");
        var aligned = Path.Combine(folder, "Aligned subtitles.srt");
        var retained = false;
        AutoAlignButton.IsEnabled = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(8));
            Directory.CreateDirectory(folder);
            var srt = string.Join("\n\n", subtitleCues.Select((cue, index) =>
                $"{index + 1}\n{SrtTime(cue.Start)} --> {SrtTime(cue.End)}\n{cue.Text}")) + "\n";
            await File.WriteAllTextAsync(original, srt, timeout.Token);
            PlayerStatus.Text = "Aligning subtitle cues with the video’s audio…";
            await MediaTools.AlignAsync(sync, ffmpeg, video.Path, original, aligned, timeout.Token);
            if (attempt.IsCancellationRequested) return;
            var result = await StorageFile.GetFileFromPathAsync(aligned);
            var cues = Subtitles.Parse(await FileIO.ReadTextAsync(result));
            if (cues.Length == 0 || cues.Length < Math.Ceiling(subtitleCues.Length * .7))
            {
                PlayerStatus.Text = "Alignment discarded too many subtitle cues. The current subtitle is still active.";
                return;
            }
            var confirm = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Use aligned subtitles?",
                PrimaryButtonText = "Use aligned copy", CloseButtonText = "Keep current subtitles",
                DefaultButton = ContentDialogButton.Close, Content = new TextBlock {
                    Text = $"ffsubsync aligned {cues.Length} cues to the local audio. The original subtitle file stays unchanged.",
                    TextWrapping = TextWrapping.Wrap } };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || attempt.IsCancellationRequested)
            { if (!attempt.IsCancellationRequested) PlayerStatus.Text = "Current subtitles kept."; return; }
            await ApplySubtitleFileAsync(result, title, 0, remember: true);
            retained = currentSubtitlePath == result.Path;
            if (!attempt.IsCancellationRequested) PlayerStatus.Text = retained ? "Aligned subtitles loaded." : "The aligned copy could not be loaded.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        { if (!attempt.IsCancellationRequested) PlayerStatus.Text = "Automatic alignment couldn’t finish. Check FFmpeg, ffsubsync and the video’s audio."; }
        finally
        {
            AutoAlignButton.IsEnabled = true;
            try
            {
                File.Delete(original);
                if (!retained) { File.Delete(aligned); if (Directory.Exists(folder)) Directory.Delete(folder); }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string SrtTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return FormattableString.Invariant($"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00},{time.Milliseconds:000}");
    }
}
