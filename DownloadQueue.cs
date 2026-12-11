using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record DownloadRequest(Uri Link, string Title, string Folder, string Tool, string? Ffmpeg,
        MediaDownloads.Quality? Quality, int? MaxHeight, string? Description, string? Year, int Runtime,
        string? Artwork, bool SourceArtwork, MediaDownloads.Artwork? MatchedArtwork = null);

    private enum DownloadState { Queued, Paused, Failed, Cancelled, Completed }

    private sealed record DownloadCheckpoint(Guid Id, DownloadRequest Request,
        DownloadState State = DownloadState.Queued, double? Percent = null, string? Detail = null);

    private sealed class DownloadJob(DownloadCheckpoint checkpoint)
    {
        public DownloadCheckpoint Checkpoint { get; set; } = checkpoint;
        public CancellationTokenSource? Work { get; set; }
        public Action? Render { get; set; }
    }

    private readonly List<DownloadJob> downloadJobs = [];
    private bool runningDownloadQueue;
    private DateTimeOffset downloadQueueSaved;
    private string DownloadQueueFile => Path.Combine(stateDirectory, "download-queue.json");
    private Action? redrawDownloadQueue;
    private Action? redrawFinishedDownloads;

    private void QueueDownloads(IEnumerable<DownloadRequest> requests)
    {
        downloadJobs.AddRange(requests.Select(request => new DownloadJob(new(Guid.NewGuid(), request))));
        SaveDownloadQueue();
        redrawDownloadQueue?.Invoke();
        _ = RunDownloadQueueAsync();
    }

    private void LoadDownloadQueue()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<List<DownloadCheckpoint>>(File.ReadAllText(DownloadQueueFile)) ?? [];
            foreach (var checkpoint in saved.Where(item => item.Id != Guid.Empty))
            {
                var job = new DownloadJob(checkpoint);
                downloadJobs.Add(job);
                if (checkpoint.State == DownloadState.Cancelled) DiscardDownloadPartial(job);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void SaveDownloadQueue()
    {
        if (downloadJobs.Count == 0 && !File.Exists(DownloadQueueFile)) return;
        try
        {
            SaveList(DownloadQueueFile, downloadJobs.Select(job => job.Checkpoint).ToList());
            downloadQueueSaved = DateTimeOffset.UtcNow;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Nightframe couldn’t save the download queue for the next launch.");
        }
    }

    private static void DiscardDownloadPartial(DownloadJob job)
    {
        try { MediaDownloads.DiscardPartial(job.Checkpoint.Request.Folder, job.Checkpoint.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task RunDownloadQueueAsync()
    {
        if (runningDownloadQueue) return;
        runningDownloadQueue = true;
        try
        {
            while (!catalogLifetime.IsCancellationRequested &&
                downloadJobs.FirstOrDefault(job => job.Checkpoint.State == DownloadState.Queued) is { } job)
            {
                using var work = CancellationTokenSource.CreateLinkedTokenSource(catalogLifetime.Token);
                job.Work = work;
                var request = job.Checkpoint.Request;
                job.Checkpoint = job.Checkpoint with { Detail = "Preparing" };
                job.Render?.Invoke();
                try
                {
                    var quality = request.Quality;
                    if (quality is null)
                    {
                        using var inspection = CancellationTokenSource.CreateLinkedTokenSource(work.Token);
                        inspection.CancelAfter(TimeSpan.FromSeconds(65));
                        var source = await MediaDownloads.InspectAsync(request.Tool, request.Link, inspection.Token);
                        quality = MediaDownloads.ChooseQuality(source, request.Ffmpeg is not null, request.MaxHeight)
                            ?? throw new InvalidDataException("No downloadable format matches the selected quality.");
                        request = request with
                        {
                            Quality = quality, Description = source.Description, Runtime = MediaDownloads.Minutes(source)
                        };
                        job.Checkpoint = job.Checkpoint with { Request = request };
                        SaveDownloadQueue();
                    }
                    var progress = new Progress<MediaDownloads.Transfer>(update =>
                    {
                        if (job.Work != work || work.IsCancellationRequested) return;
                        job.Checkpoint = job.Checkpoint with
                        {
                            Percent = update.Percent ?? job.Checkpoint.Percent, Detail = update.Status
                        };
                        if (DateTimeOffset.UtcNow - downloadQueueSaved > TimeSpan.FromSeconds(5)) SaveDownloadQueue();
                        job.Render?.Invoke();
                    });
                    await MediaDownloads.SaveAsync(request.Tool, request.Ffmpeg, request.Folder, DownloadIndex,
                        request.Link, quality, request.Title, request.Description, request.Year, request.Runtime,
                        request.Artwork, work.Token, request.SourceArtwork, progress, request.MatchedArtwork,
                        job.Checkpoint.Id);
                    job.Checkpoint = job.Checkpoint with
                    {
                        State = DownloadState.Completed, Percent = 100, Detail = null,
                        Request = request with { MatchedArtwork = null }
                    };
                    redrawFinishedDownloads?.Invoke();
                }
                catch (OperationCanceledException) when (work.IsCancellationRequested) { }
                catch (OperationCanceledException)
                {
                    SetFailure("The source took too long to respond");
                }
                catch (InvalidDataException ex)
                {
                    SetFailure(ex.Message);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
                {
                    SetFailure("Download failed. Check the link and the save folder.");
                }
                finally
                {
                    job.Work = null;
                    if (job.Checkpoint.State == DownloadState.Cancelled) DiscardDownloadPartial(job);
                    if (!catalogLifetime.IsCancellationRequested) SaveDownloadQueue();
                    job.Render?.Invoke();
                }
                void SetFailure(string detail)
                {
                    if (!work.IsCancellationRequested)
                        job.Checkpoint = job.Checkpoint with { State = DownloadState.Failed, Detail = detail };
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
                var title = new TextBlock { Text = job.Checkpoint.Request.Title, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
                var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
                var progress = new ProgressBar { Maximum = 100 };
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7,
                    VerticalAlignment = VerticalAlignment.Center };
                var action = new Button();
                var cancel = new Button { Content = "Cancel" };
                var dismiss = new Button { Content = "Dismiss" };
                actions.Children.Add(action);
                actions.Children.Add(cancel);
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
                    var checkpoint = job.Checkpoint;
                    var state = checkpoint.State;
                    var canCancel = state is DownloadState.Queued or DownloadState.Paused;
                    var busy = job.Work is not null;
                    status.Text = state switch
                    {
                        DownloadState.Completed => "Added to Personal Media",
                        DownloadState.Cancelled => busy ? "Cancelling" : "Cancelled",
                        DownloadState.Paused => busy ? "Pausing" : "Paused",
                        DownloadState.Failed => checkpoint.Detail ?? "Download failed",
                        _ => busy ? checkpoint.Detail ?? "Preparing" : "Queued"
                    };
                    if (canCancel && checkpoint.Percent is double percent) status.Text += $" · {percent:0}%";
                    progress.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
                    progress.IsIndeterminate = state == DownloadState.Queued && busy && checkpoint.Percent is null;
                    progress.Value = checkpoint.Percent ?? 0;
                    action.Content = state switch
                    {
                        DownloadState.Queued => "Pause",
                        DownloadState.Paused => "Resume",
                        _ => "Retry"
                    };
                    action.Visibility = state == DownloadState.Completed ? Visibility.Collapsed : Visibility.Visible;
                    action.IsEnabled = state == DownloadState.Queued || !busy;
                    cancel.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
                    dismiss.Visibility = !canCancel && !busy ? Visibility.Visible : Visibility.Collapsed;
                };
                action.Click += (_, _) =>
                {
                    var pause = job.Checkpoint.State == DownloadState.Queued;
                    job.Checkpoint = job.Checkpoint with
                    {
                        State = pause ? DownloadState.Paused : DownloadState.Queued, Detail = null
                    };
                    SaveDownloadQueue();
                    if (pause) job.Work?.Cancel();
                    else _ = RunDownloadQueueAsync();
                    job.Render?.Invoke();
                };
                cancel.Click += (_, _) =>
                {
                    job.Checkpoint = job.Checkpoint with { State = DownloadState.Cancelled, Percent = null, Detail = null };
                    SaveDownloadQueue();
                    if (job.Work is { } work) work.Cancel();
                    else DiscardDownloadPartial(job);
                    job.Render?.Invoke();
                };
                dismiss.Click += (_, _) =>
                {
                    if (job.Checkpoint.State != DownloadState.Completed) DiscardDownloadPartial(job);
                    downloadJobs.Remove(job);
                    SaveDownloadQueue();
                    Rebuild();
                };
                job.Render();
            }
        }
        redrawDownloadQueue = Rebuild;
        Rebuild();
    }
}
