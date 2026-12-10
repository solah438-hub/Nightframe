using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record TraktSession(string ClientId, string Secret, TraktAccount.Token Token);
    private CancellationTokenSource? traktSignIn;
    private bool traktBusy;

    private static TraktSession? ReadTraktSession()
    {
        try { return JsonSerializer.Deserialize<TraktSession>(IntegrationSecrets.Read("Trakt")); }
        catch (JsonException) { return null; }
    }

    private static void SaveTraktSession(TraktSession session) =>
        IntegrationSecrets.Save("Trakt", JsonSerializer.Serialize(session));

    private void AddTraktSettings()
    {
        var panel = SettingsGroup("Trakt library sync", "Trakt", "RefreshCw");
        var existing = ReadTraktSession();
        var id = new TextBox { Header = "Trakt client ID", Text = existing?.ClientId ?? "", MaxWidth = 470, HorizontalAlignment = HorizontalAlignment.Left };
        var secret = new PasswordBox { Header = "Trakt client secret", Password = existing?.Secret ?? "", MaxWidth = 470, HorizontalAlignment = HorizontalAlignment.Left };
        var status = new TextBlock { Text = existing is null ? "Connect a Trakt account to review and merge My List and watched history." : "Trakt is connected.",
            TextWrapping = TextWrapping.Wrap };
        var link = new HyperlinkButton { Content = "Create a Trakt API application", NavigateUri = new Uri("https://trakt.tv/oauth/applications") };
        var activate = new HyperlinkButton { Content = "Open Trakt activation", NavigateUri = new Uri("https://trakt.tv/activate"),
            Visibility = Visibility.Collapsed };
        var codeField = new TextBox { Header = "Enter this code on Trakt", Visibility = Visibility.Collapsed, IsReadOnly = true,
            Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        var connect = new Button { Content = "Connect Trakt" };
        var disconnect = new Button { Content = "Disconnect", IsEnabled = existing is not null };
        var sync = new Button { Content = "Review sync", IsEnabled = existing is not null };
        var cancel = new Button { Content = "Cancel sign-in", Visibility = Visibility.Collapsed };

        connect.Click += async (_, _) =>
        {
            if (traktSignIn is not null || traktBusy) return;
            var clientId = id.Text.Trim();
            var clientSecret = secret.Password.Trim();
            if (clientId.Length is 0 or > 160 || clientSecret.Length is 0 or > 160)
            { status.Text = "Enter the client ID and secret from your Trakt API application."; return; }
            using var attempt = new CancellationTokenSource(TimeSpan.FromMinutes(32));
            traktSignIn = attempt;
            connect.IsEnabled = sync.IsEnabled = disconnect.IsEnabled = false;
            cancel.Visibility = Visibility.Visible;
            status.Text = "Requesting a Trakt sign-in code…";
            try
            {
                var account = new TraktAccount(clientId, clientSecret);
                var code = await account.BeginAsync(attempt.Token);
                status.Text = "Open Trakt activation, enter the code, and approve Nightframe.";
                codeField.Text = code.UserCode;
                codeField.Visibility = activate.Visibility = Visibility.Visible;
                var token = await account.WaitAsync(code, attempt.Token);
                SaveTraktSession(new TraktSession(clientId, clientSecret, token));
                status.Text = "Trakt is connected. Select Review sync to see what will be added.";
            }
            catch (OperationCanceledException) when (attempt.IsCancellationRequested) { status.Text = "Trakt sign-in stopped."; }
            catch (InvalidOperationException ex) { status.Text = ex.Message; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or
                OperationCanceledException or System.ComponentModel.Win32Exception)
            { status.Text = "Trakt sign-in failed. Check your connection and API application credentials."; }
            finally
            {
                traktSignIn = null;
                connect.IsEnabled = true;
                sync.IsEnabled = disconnect.IsEnabled = ReadTraktSession() is not null;
                cancel.Visibility = activate.Visibility = codeField.Visibility = Visibility.Collapsed;
                codeField.Text = "";
            }
        };
        cancel.Click += (_, _) => traktSignIn?.Cancel();
        disconnect.Click += (_, _) =>
        {
            if (traktBusy || traktSignIn is not null) return;
            try
            {
                IntegrationSecrets.Save("Trakt", "");
                sync.IsEnabled = disconnect.IsEnabled = false;
                secret.Password = "";
                status.Text = "Trakt disconnected.";
            }
            catch (System.ComponentModel.Win32Exception) { status.Text = "Windows couldn’t remove the saved Trakt credential."; }
        };
        sync.Click += async (_, _) =>
        {
            if (traktBusy || ReadTraktSession() is not { } session) return;
            traktBusy = true;
            sync.IsEnabled = connect.IsEnabled = disconnect.IsEnabled = false;
            try { await ReviewTraktSyncAsync(session, status); }
            catch (InvalidOperationException ex) { status.Text = ex.Message; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or
                OperationCanceledException or System.ComponentModel.Win32Exception)
            { status.Text = "Trakt sync couldn’t finish. Review again to see what still needs to sync."; }
            finally { traktBusy = false; sync.IsEnabled = connect.IsEnabled = disconnect.IsEnabled = true; }
        };
        panel.Children.Add(link);
        panel.Children.Add(id);
        panel.Children.Add(secret);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { connect, cancel, sync, disconnect } });
        panel.Children.Add(codeField);
        panel.Children.Add(activate);
        panel.Children.Add(status);
    }

    private async Task ReviewTraktSyncAsync(TraktSession saved, TextBlock status)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        var account = new TraktAccount(saved.ClientId, saved.Secret);
        status.Text = "Reading Trakt watchlist and history…";
        var token = await account.RefreshAsync(saved.Token, ct);
        if (token != saved.Token) SaveTraktSession(saved with { Token = token });
        var remote = await Task.WhenAll(account.ReadEntriesAsync("sync/watchlist", token, ct),
            account.ReadEntriesAsync("sync/history", token, ct));

        var incomingList = remote[0].Where(entry => entry.Type is "movie" or "show").Select(TraktMovie)
            .OfType<Movie>().DistinctBy(movie => movie.TitleKey).ToArray();
        var incomingHistory = remote[1].Select(entry => (Title: TraktMovie(entry), Date: entry.WatchedAt))
            .Where(entry => entry.Title is not null && entry.Date is not null)
            .Select(entry => new WatchProgress(entry.Title!, Math.Max(1, entry.Title!.Runtime * 60),
                Math.Max(1000, entry.Title!.Runtime * 60000L), entry.Date!.Value, Watched: true))
            .OrderByDescending(entry => entry.Updated).DistinctBy(entry => entry.Title.PlaybackKey).ToArray();
        var localWatchlist = watchlist.Where(IsTraktTitle).ToArray();
        var localWatched = history.Where(entry => entry.Watched && IsTraktTitle(entry.Title) &&
            (!entry.Title.IsSeries || entry.Title.SeasonNumber.HasValue && entry.Title.EpisodeNumber.HasValue)).ToArray();
        var localKeys = localWatchlist.Select(title => title.TitleKey).ToHashSet();
        var remoteKeys = incomingList.Select(title => title.TitleKey).ToHashSet();
        var watchedKeys = incomingHistory.Select(entry => entry.Title.PlaybackKey).ToHashSet();
        var checkpoints = history.ToDictionary(entry => entry.Title.PlaybackKey);
        var haveWatched = localWatched.Select(entry => entry.Title.PlaybackKey).ToHashSet();
        var addList = incomingList.Where(title => !localKeys.Contains(title.TitleKey)).ToArray();
        var sendList = localWatchlist.Where(title => !remoteKeys.Contains(title.TitleKey)).ToArray();
        var addHistory = incomingHistory.Where(entry => !haveWatched.Contains(entry.Title.PlaybackKey) &&
            (!checkpoints.TryGetValue(entry.Title.PlaybackKey, out var newer) || newer.Updated < entry.Updated)).ToArray();
        var sendHistory = localWatched.Where(entry => !watchedKeys.Contains(entry.Title.PlaybackKey)).ToArray();
        if (addList.Length + sendList.Length + addHistory.Length + sendHistory.Length == 0)
        { status.Text = "Nightframe and Trakt have no new matching entries to merge."; return; }
        var review = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Review Trakt sync", PrimaryButtonText = "Merge libraries",
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            Content = new TextBlock {
                Text = $"Add to Nightframe: {addList.Length} watchlist and {addHistory.Length} watched entries.\n" +
                    $"Add to Trakt: {sendList.Length} watchlist and {sendHistory.Length} watched entries.\n\n" +
                    "This merge keeps entries on both sides and preserves newer playback checkpoints. Removals and seek positions stay local.",
                TextWrapping = TextWrapping.Wrap } };
        if (await review.ShowAsync() != ContentDialogResult.Primary) { status.Text = "Trakt sync cancelled."; return; }
        status.Text = "Merging libraries…";
        foreach (var batch in sendList.Chunk(100))
            await account.WriteAsync("sync/watchlist", token, new {
                movies = batch.Where(title => !title.IsSeries).Select(title => new { ids = new { tmdb = title.Id } }).ToArray(),
                shows = batch.Where(title => title.IsSeries).Select(title => new { ids = new { tmdb = title.Id } }).ToArray()
            }, ct);
        foreach (var batch in sendHistory.Chunk(100))
            await account.WriteAsync("sync/history", token, new {
                movies = batch.Where(item => !item.Title.IsSeries).Select(item => new { ids = new { tmdb = item.Title.Id }, watched_at = item.Updated }).ToArray(),
                shows = batch.Where(item => item.Title.IsSeries).GroupBy(item => item.Title.Id).Select(show => new {
                    ids = new { tmdb = show.Key },
                    seasons = show.GroupBy(item => item.Title.SeasonNumber).Select(season => new {
                        number = season.Key, episodes = season.Select(item => new { number = item.Title.EpisodeNumber, watched_at = item.Updated }).ToArray()
                    }).ToArray()
                }).ToArray()
            }, ct);

        var nowListed = watchlist.Select(title => title.TitleKey).ToHashSet();
        var mergedList = watchlist.Concat(addList.Where(title => nowListed.Add(title.TitleKey))).ToList();
        var mergedHistory = history.ToDictionary(entry => entry.Title.PlaybackKey);
        foreach (var entry in addHistory)
            if (!mergedHistory.TryGetValue(entry.Title.PlaybackKey, out var old) || old.Updated < entry.Updated && !old.Watched)
                mergedHistory[entry.Title.PlaybackKey] = entry;
        var sortedHistory = mergedHistory.Values.OrderByDescending(entry => entry.Updated).ToList();
        SaveList(WatchlistFile, mergedList);
        SaveList(HistoryFile, sortedHistory);
        watchlist = mergedList;
        history = sortedHistory;
        loadedPages.Clear();
        status.Text = "Trakt merge complete.";
    }

    private static bool IsTraktTitle(Movie title) => title.Personal is null && title.Id > 0;

    private static Movie? TraktMovie(TraktAccount.Entry entry)
    {
        var series = entry.Type is "show" or "episode";
        var item = series ? entry.Show : entry.Movie;
        if (item?.Ids?.Tmdb is not > 0 || string.IsNullOrWhiteSpace(item.Name)) return null;
        if (entry.Type == "episode" && (entry.Episode is null || entry.Episode.Season < 0 || entry.Episode.Number <= 0)) return null;
        var year = item.Year is > 0 and <= 9999 ? $"{item.Year:0000}-01-01" : null;
        return new Movie(item.Ids.Tmdb.Value, item.Name, null, null, null, year,
            ImdbId: item.Ids.Imdb, MediaType: series ? "tv" : "movie", FirstAir: series ? year : null,
            SeasonNumber: entry.Episode?.Season, EpisodeNumber: entry.Episode?.Number, EpisodeTitle: entry.Episode?.Name);
    }
}
