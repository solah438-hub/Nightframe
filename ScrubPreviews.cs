using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage.Streams;

namespace Nightframe;

public sealed partial class MainWindow
{
    private readonly Dictionary<int, ImageSource> scrubFrames = [];
    private readonly Dictionary<int, byte[]> scrubTiles = [];
    private MediaComposition? scrubComposition;
    private CancellationTokenSource? scrubRequest;
    private int scrubBucket = -1;

    private async void ScrubPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!nativeReady || playbackDuration <= 0 || sender is not Slider { ActualWidth: > 24 } slider) return;
        if (slider == FullscreenNativeTimeline) WakeFullscreenChrome();
        var x = args.GetCurrentPoint(slider).Position.X;
        var trackX = Math.Clamp(x, 9, slider.ActualWidth - 9);
        var ratio = (trackX - 9) / (slider.ActualWidth - 18);
        var second = ratio * playbackDuration / 1000d;
        ScrubTime.Text = TimeSpan.FromSeconds(second).ToString(@"h\:mm\:ss");
        ScrubPreview.Visibility = Visibility.Visible;
        var anchor = slider.TransformToVisual(ScrubPreviewLayer)
            .TransformPoint(new Windows.Foundation.Point(trackX, slider.ActualHeight / 2));
        if (ScrubPreview.DesiredSize.Width == 0)
            ScrubPreview.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = ScrubPreview.DesiredSize;
        Canvas.SetLeft(ScrubPreview, Math.Clamp(anchor.X - size.Width / 2, 0,
            Math.Max(0, ScrubPreviewLayer.ActualWidth - size.Width)));
        Canvas.SetTop(ScrubPreview, Math.Max(0, anchor.Y - size.Height - 12));
        var bucket = (int)(second / 3);
        if (bucket == scrubBucket) return;
        scrubBucket = bucket;
        scrubRequest?.Cancel();
        scrubRequest?.Dispose();
        var request = CancellationTokenSource.CreateLinkedTokenSource(playbackAttempt?.Token ?? CancellationToken.None);
        scrubRequest = request;
        var ct = request.Token;
        if (scrubFrames.TryGetValue(bucket, out var cached)) { ScrubImage.Source = cached; return; }
        try
        {
            await Task.Delay(130, ct);
            var at = Math.Min(bucket * 3 + 1, playbackDuration / 1000d - .05);
            var frame = await ScrubFrameAsync(at, ct);
            if (ct.IsCancellationRequested || scrubRequest != request) return;
            ScrubImage.Source = frame;
            if (frame is null) return;
            if (scrubFrames.Count >= 36) scrubFrames.Remove(scrubFrames.Keys.First());
            scrubFrames[bucket] = frame;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or HttpRequestException or
            OperationCanceledException or System.Runtime.InteropServices.COMException)
        { if (!ct.IsCancellationRequested) ScrubImage.Source = null; }
    }

    private async Task<ImageSource?> ScrubFrameAsync(double seconds, CancellationToken ct)
    {
        if (nativeFile is { } file)
        {
            var composition = scrubComposition;
            if (composition is null)
            {
                var clip = await MediaClip.CreateFromFileAsync(file).AsTask(ct);
                ct.ThrowIfCancellationRequested();
                composition = new();
                composition.Clips.Add(clip);
                scrubComposition = composition;
            }
            using var thumbnail = await composition.GetThumbnailAsync(TimeSpan.FromSeconds(Math.Max(0, seconds)),
                176, 99, VideoFramePrecision.NearestFrame).AsTask(ct);
            var image = new BitmapImage();
            await image.SetSourceAsync(thumbnail).AsTask(ct);
            return image;
        }
        if (nativeServer is not { } server || serverItem is not { } item || nativeMediaSourceId is not { } source ||
            item.Trickplay is null || !item.Trickplay.TryGetValue(source, out var variants)) return null;
        var entry = variants.Values.Where(tile => tile.Width > 0 && tile.Height > 0 && tile.TileWidth > 0 &&
            tile.TileHeight > 0 && tile.Interval > 0 && tile.ThumbnailCount > 0)
            .OrderBy(tile => Math.Abs(tile.Width - 176)).FirstOrDefault();
        if (entry is null) return null;
        var index = Math.Clamp((int)(seconds * 1000 / entry.Interval), 0, entry.ThumbnailCount - 1);
        var tileSize = entry.TileWidth * entry.TileHeight;
        var tile = index / tileSize;
        if (!scrubTiles.TryGetValue(tile, out var bytes))
        {
            bytes = await server.TileAsync(item.Id, source, entry.Width, tile, ct);
            if (bytes.Length > 16_000_000) return null;
            if (scrubTiles.Count >= 4) scrubTiles.Remove(scrubTiles.Keys.First());
            scrubTiles[tile] = bytes;
        }
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer()).AsTask(ct);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
        var position = index % tileSize;
        var bounds = new BitmapBounds { X = (uint)(position % entry.TileWidth * entry.Width),
            Y = (uint)(position / entry.TileWidth * entry.Height), Width = (uint)entry.Width, Height = (uint)entry.Height };
        if (bounds.X + bounds.Width > decoder.PixelWidth || bounds.Y + bounds.Height > decoder.PixelHeight) return null;
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { Bounds = bounds }, ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage).AsTask(ct);
        var still = new SoftwareBitmapSource();
        await still.SetBitmapAsync(bitmap).AsTask(ct);
        return still;
    }

    private void ScrubPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (!ReferenceEquals(draggedTimeline, sender)) HideScrubbing();
    }

    private void HideScrubbing()
    {
        scrubRequest?.Cancel();
        scrubRequest?.Dispose();
        scrubRequest = null;
        scrubBucket = -1;
        ScrubImage.Source = null;
        ScrubPreview.Visibility = Visibility.Collapsed;
    }

    private void ResetScrubbing()
    {
        HideScrubbing();
        scrubFrames.Clear();
        scrubTiles.Clear();
        scrubComposition = null;
    }
}
