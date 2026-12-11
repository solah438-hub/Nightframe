using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record DownloadRequest(Uri Link, string Title, string Folder, string Tool, string? Ffmpeg,
        MediaDownloads.Quality? Quality, int? MaxHeight, string? Description, string? Year, int Runtime,
        string? Artwork, bool SourceArtwork, MediaDownloads.Artwork? MatchedArtwork = null);

    private sealed class DownloadJob(DownloadRequest request)
    {
        public DownloadRequest Request { get; } = request;
        public CancellationTokenSource? Work { get; set; }
        public string Status { get; set; } = "Queued";
        public double? Percent { get; set; }
        public bool Finished { get; set; }
        public bool Retryable { get; set; }
        public Action? Render { get; set; }
    }

    private readonly List<DownloadJob> downloadJobs = [];
    private bool runningDownloadQueue;
    private Action? redrawDownloadQueue;
    private Action? redrawFinishedDownloads;

    private void QueueDownloads(IEnumerable<DownloadRequest> requests)
    {
        downloadJobs.AddRange(requests.Select(request => new DownloadJob(request)));
        redrawDownloadQueue?.Invoke();
        _ = RunDownloadQueueAsync();
    }

    private async Task RunDownloadQueueAsync()
    {
        if (runningDownloadQueue) return;
        runningDownloadQueue = true;
        try
        {
            while (!catalogLifetime.IsCancellationRequested &&
                downloadJobs.FirstOrDefault(job => !job.Finished) is { } job)
            {
                using var work = CancellationTokenSource.CreateLinkedTokenSource(catalogLifetime.Token);
                job.Work = work;
                var request = job.Request;
                job.Status = "Preparing";
                job.Render?.Invoke();
                try
                {
                    var quality = request.Quality;
                    var description = request.Description;
                    var runtime = request.Runtime;
                    if (quality is null)
                    {
                        using var inspection = CancellationTokenSource.CreateLinkedTokenSource(work.Token);
                        inspection.CancelAfter(TimeSpan.FromSeconds(65));
                        var source = await MediaDownloads.InspectAsync(request.Tool, request.Link, inspection.Token);
                        quality = MediaDownloads.ChooseQuality(source, request.Ffmpeg is not null, request.MaxHeight)
                            ?? throw new InvalidDataException("No downloadable format matches the selected quality.");
                        description = source.Description;
                        runtime = MediaDownloads.Minutes(source);
                    }
                    var progress = new Progress<MediaDownloads.Transfer>(update =>
                    {
                        if (job.Finished || work.IsCancellationRequested) return;
                        job.Percent = update.Percent;
                        job.Status = update.Percent is double percent ? $"{update.Status} · {percent:0}%" : update.Status;
                        job.Render?.Invoke();
                    });
                    await MediaDownloads.SaveAsync(request.Tool, request.Ffmpeg, request.Folder, DownloadIndex,
                        request.Link, quality, request.Title, description, request.Year, runtime, request.Artwork,
                        work.Token, request.SourceArtwork, progress, request.MatchedArtwork);
                    job.Status = "Added to Personal Media";
                    job.Percent = 100;
                    redrawFinishedDownloads?.Invoke();
                }
                catch (OperationCanceledException) when (work.IsCancellationRequested)
                {
                    job.Status = "Cancelled";
                    job.Retryable = true;
                }
                catch (OperationCanceledException)
                {
                    job.Status = "The source took too long to respond";
                    job.Retryable = true;
                }
                catch (InvalidDataException ex)
                {
                    job.Status = ex.Message;
                    job.Retryable = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
                {
                    job.Status = "Download failed. Check the link and the save folder.";
                    job.Retryable = true;
                }
                finally
                {
                    job.Finished = true;
                    job.Work = null;
                    job.Render?.Invoke();
                }
            }
        }
        finally { runningDownloadQueue = false; }
    }

    private void AttachDownloadQueue(StackPanel container, CancellationToken ct)
    {
        void Rebuild()
        {
            if (ct.IsCancellationRequested) return;
            container.Children.Clear();
            if (downloadJobs.Count == 0) return;
            container.Children.Add(Heading("Download queue"));
            foreach (var job in downloadJobs)
            {
                var title = new TextBlock { Text = job.Request.Title, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
                var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var progress = new ProgressBar { Maximum = 100 };
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7,
                    VerticalAlignment = VerticalAlignment.Center };
                var action = new Button();
                var dismiss = new Button { Content = "Dismiss" };
                actions.Children.Add(action);
                actions.Children.Add(dismiss);
                var row = new Grid { ColumnSpacing = 14 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new StackPanel { Spacing = 5, Children = { title, status, progress } });
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
                container.Children.Add(new Border
                {
                    Background = new SolidColorBrush(ColorOf(0x111112)), CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12, 9, 12, 9), Child = row
                });
                job.Render = () =>
                {
                    if (ct.IsCancellationRequested) return;
                    status.Text = job.Status;
                    progress.Visibility = job.Finished ? Visibility.Collapsed : Visibility.Visible;
                    progress.IsIndeterminate = job.Work is not null && job.Percent is null;
                    progress.Value = job.Percent ?? 0;
                    action.Content = job.Finished ? "Retry" : "Cancel";
                    action.Visibility = !job.Finished || job.Retryable ? Visibility.Visible : Visibility.Collapsed;
                    action.IsEnabled = job.Work?.IsCancellationRequested != true;
                    dismiss.Visibility = job.Finished ? Visibility.Visible : Visibility.Collapsed;
                };
                action.Click += (_, _) =>
                {
                    if (job.Finished)
                    {
                        job.Finished = job.Retryable = false;
                        job.Percent = null;
                        job.Status = "Queued";
                        job.Render?.Invoke();
                        _ = RunDownloadQueueAsync();
                    }
                    else if (job.Work is { } work)
                    {
                        work.Cancel();
                        job.Status = "Cancelling";
                        job.Render?.Invoke();
                    }
                    else
                    {
                        job.Finished = job.Retryable = true;
                        job.Status = "Cancelled";
                        job.Render?.Invoke();
                    }
                };
                dismiss.Click += (_, _) =>
                {
                    downloadJobs.Remove(job);
                    Rebuild();
                };
                job.Render();
            }
        }
        redrawDownloadQueue = Rebuild;
        Rebuild();
    }
}
