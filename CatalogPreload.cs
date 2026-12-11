using System.Text.Json;

namespace Nightframe;

public sealed partial class MainWindow
{
    private sealed record CatalogShelf(ShelfSource Source, Movie[] Titles);
    private sealed record CatalogPage(CatalogShelf[] Shelves, DateTimeOffset RefreshedAt);
    private sealed record CatalogLoad(CatalogPage? Page, string? Error);
    private static readonly string[] CatalogTabs = [Home, "Series", "Films", "New & Popular"];
    private readonly Dictionary<(int Epoch, string Key), CatalogPage> savedCatalogPages = [];
    private readonly Dictionary<(int Epoch, string Key, bool Refresh), Task<CatalogLoad>> catalogLoads = [];
    private readonly CancellationTokenSource catalogLifetime = new();

    private string CatalogPageKey(string label) => "shelves/v1/" + label + "/" +
        (label is "Films" or "Series" ? string.Join(",", settings.HiddenShelves.Order()) : "");

    private static bool IsFresh(CatalogPage page) => DateTimeOffset.UtcNow - page.RefreshedAt < TimeSpan.FromHours(24);

    private async Task<CatalogPage?> GetSavedCatalogPageAsync(string key, int epoch, CancellationToken token)
    {
        if (savedCatalogPages.TryGetValue((epoch, key), out var page)) return page;
        try
        {
            var bytes = await NightframeCache.ReadPageAsync(key, token);
            if (epoch != NightframeCache.Epoch) return null;
            if (savedCatalogPages.TryGetValue((epoch, key), out page)) return page;
            if (bytes is not null && JsonSerializer.Deserialize<CatalogPage>(bytes) is { } snapshot)
                return savedCatalogPages[(epoch, key)] = snapshot;
        }
        catch (JsonException) { }
        return null;
    }

    private Task<CatalogLoad> FetchCatalogPageAsync(string label, string key, int epoch, bool refresh)
    {
        var id = (epoch, key, refresh);
        if (catalogLoads.TryGetValue(id, out var job)) return job;
        if (!refresh && catalogLoads.TryGetValue((epoch, key, true), out job)) return job;
        return catalogLoads[id] = LoadAsync();

        async Task<CatalogLoad> LoadAsync()
        {
            var credential = catalog.Credential;
            var token = catalogLifetime.Token;
            try
            {
                await Task.Yield();
                if (refresh && catalogLoads.TryGetValue((epoch, key, false), out var pending)) await pending;
                if (epoch != NightframeCache.Epoch || credential != catalog.Credential || key != CatalogPageKey(label))
                    return new CatalogLoad(null, null);
                var sources = await PageSourcesAsync(label, token, refresh);
                var rows = await Task.WhenAll(sources.Select(async source =>
                {
                    try
                    {
                        var titles = source.Route.Length == 0 ? [] : await catalog.TitlesAsync(source.Route, source.Type, token, refresh);
                        return (Shelf: new CatalogShelf(source, titles), Error: (string?)null);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
                    {
                        return (Shelf: new CatalogShelf(source, []), Error: (string?)ex.Message);
                    }
                }));
                token.ThrowIfCancellationRequested();
                var error = rows.Select(row => row.Error).FirstOrDefault(message => message is not null);
                if (error is not null && rows.All(row => row.Shelf.Titles.Length == 0)) return new CatalogLoad(null, error);
                var page = new CatalogPage(rows.Select(row => row.Shelf).ToArray(), DateTimeOffset.UtcNow);
                if (error is null && epoch == NightframeCache.Epoch && credential == catalog.Credential)
                {
                    savedCatalogPages[(epoch, key)] = page;
                    if (loadedPages.TryGetValue(label, out var onscreen) && onscreen.RefreshedAt < page.RefreshedAt &&
                        key == CatalogPageKey(label))
                        loadedPages.Remove(label);
                    await NightframeCache.SavePageAsync(key, JsonSerializer.SerializeToUtf8Bytes(page), epoch);
                }
                return new CatalogLoad(page, error);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return new CatalogLoad(null, null); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
            { return new CatalogLoad(null, ex.Message); }
            finally { catalogLoads.Remove(id); }
        }
    }

    private async Task WarmCatalogPageAsync(string label, bool includeArtwork, bool existingOnly = false)
    {
        var token = catalogLifetime.Token;
        if (!catalog.IsConnected || token.IsCancellationRequested) return;
        var key = CatalogPageKey(label);
        var epoch = NightframeCache.Epoch;
        try
        {
            var page = await GetSavedCatalogPageAsync(key, epoch, token);
            if (epoch != NightframeCache.Epoch || (existingOnly && page is null)) return;
            if (page is null || !IsFresh(page))
                page = (await FetchCatalogPageAsync(label, key, epoch, refresh: false)).Page ?? page;
            if (!includeArtwork || page is null || epoch != NightframeCache.Epoch || token.IsCancellationRequested) return;
            var posters = page.Shelves.SelectMany(shelf => shelf.Titles.Take(4)).Select(title => title.PosterUri)
                .OfType<string>().Distinct().Take(8);
            foreach (var poster in posters)
            {
                if (epoch != NightframeCache.Epoch || token.IsCancellationRequested) return;
                try { await NightframeCache.ArtworkAsync(poster).WaitAsync(token); }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private Task WarmOtherPagesAsync() => Task.WhenAll(
        CatalogTabs.Skip(1).Select(label => WarmCatalogPageAsync(label, includeArtwork: true))
            .Append(WarmCatalogPageAsync(Home, includeArtwork: false, existingOnly: true))
            .Append(WarmPersonalPageAsync()));
}
