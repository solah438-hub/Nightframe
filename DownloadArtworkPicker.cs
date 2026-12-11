using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record ArtworkMatch(Movie Title, MediaDownloads.Artwork Artwork);
    private sealed record ArtworkCandidate(Movie Title)
    {
        public string Label => string.Join(" · ", new[] { Title.Title, Title.Year, Title.IsSeries ? "Series" : "Film" }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private async Task<ArtworkMatch?> PickDownloadArtworkAsync(ScrollViewer scroll, Border editorFooter,
        TextBlock heading, string initialTitle, CancellationToken ct)
    {
        using var picker = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = picker.Token;
        var done = new TaskCompletionSource<ArtworkMatch?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => done.TrySetResult(null));
        var query = new TextBox { Header = "Film or series title", MaxLength = 140,
            Text = initialTitle[..Math.Min(initialTitle.Length, 140)] };
        var search = new Button { Content = "Search TMDB", VerticalAlignment = VerticalAlignment.Bottom };
        var back = new Button { Content = "Back to download" };
        var use = new Button { Content = "Use this artwork", IsEnabled = false };
        var status = new TextBlock { Text = "Choose a match to preview its poster and backdrop.", TextWrapping = TextWrapping.Wrap };
        var results = new ListView { DisplayMemberPath = nameof(ArtworkCandidate.Label), MaxHeight = 165,
            SelectionMode = ListViewSelectionMode.Single };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(results, "TMDB artwork matches");
        var poster = new Image { Stretch = Stretch.Uniform };
        var backdrop = new Image { Stretch = Stretch.UniformToFill };
        var previews = new Grid { ColumnSpacing = 8, Height = 112 };
        previews.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        previews.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var posterFrame = new Border { CornerRadius = new CornerRadius(6), Background = ArtworkPlaceholder, Child = poster };
        var backdropFrame = new Border { CornerRadius = new CornerRadius(6), Background = ArtworkPlaceholder, Child = backdrop };
        Grid.SetColumn(backdropFrame, 1);
        previews.Children.Add(posterFrame);
        previews.Children.Add(backdropFrame);
        var searchRow = new Grid { ColumnSpacing = 8 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchRow.Children.Add(query);
        Grid.SetColumn(search, 1);
        searchRow.Children.Add(search);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 7, Children = { back, use } };
        var content = new StackPanel { Spacing = 9, Children = { searchRow, results, previews, status, actions } };
        var editor = scroll.Content;
        var busy = false;

        void SetBusy(bool value)
        {
            busy = value;
            search.IsEnabled = query.IsEnabled = results.IsEnabled = !value;
            use.IsEnabled = !value && results.SelectedItem is ArtworkCandidate;
        }

        results.SelectionChanged += (_, _) =>
        {
            var match = (results.SelectedItem as ArtworkCandidate)?.Title;
            SetArtwork(poster, match?.PosterUri);
            SetArtwork(backdrop, match?.BackdropUri);
            use.IsEnabled = match is not null && !busy;
        };
        async Task SearchAsync()
        {
            if (busy || token.IsCancellationRequested) return;
            var text = query.Text.Trim();
            if (text.Length == 0) return;
            SetBusy(true);
            status.Text = "Searching TMDB…";
            try
            {
                var matches = await catalog.SearchAsync(text, token);
                token.ThrowIfCancellationRequested();
                results.ItemsSource = matches.Where(item => item.PosterUri is not null || item.BackdropUri is not null)
                    .Take(20).Select(item => new ArtworkCandidate(item)).ToArray();
                status.Text = results.Items.Count == 0 ? "No matching titles with artwork." : "Choose a title to preview its artwork.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is HttpRequestException or IOException or
                System.Text.Json.JsonException or OperationCanceledException)
            { status.Text = "TMDB couldn’t complete this search."; }
            finally { SetBusy(false); }
        }

        search.Click += async (_, _) => await SearchAsync();
        query.KeyDown += async (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Enter) return;
            args.Handled = true;
            await SearchAsync();
        };
        back.Click += (_, _) => done.TrySetResult(null);
        use.Click += async (_, _) =>
        {
            if (busy || results.SelectedItem is not ArtworkCandidate selected) return;
            SetBusy(true);
            status.Text = "Saving the selected artwork…";
            try
            {
                async Task<byte[]?> ReadAsync(string? uri) =>
                    uri is null ? null : await NightframeCache.ArtworkAsync(uri).WaitAsync(token);
                var images = await Task.WhenAll(ReadAsync(selected.Title.PosterUri), ReadAsync(selected.Title.BackdropUri));
                token.ThrowIfCancellationRequested();
                if (images.All(image => image is not { Length: > 0 }))
                    throw new IOException("No artwork was returned.");
                done.TrySetResult(new ArtworkMatch(selected.Title, new MediaDownloads.Artwork(images[0], images[1])));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
            { status.Text = "Couldn’t save that artwork. Try again or choose another title."; }
            finally { SetBusy(false); }
        };
        heading.Text = "Match with TMDB";
        editorFooter.Visibility = Visibility.Collapsed;
        scroll.Content = content;
        query.Focus(FocusState.Programmatic);
        try { return await done.Task; }
        finally
        {
            picker.Cancel();
            heading.Text = "Download from link";
            editorFooter.Visibility = Visibility.Visible;
            scroll.Content = editor;
        }
    }
}
