namespace Nightframe;

// Match IDs within the same media type. Only use title and year when the match is
// unambiguous and the metadata does not identify a different title.
internal sealed class JellyfinTitleIndex(IEnumerable<Movie> titles)
{
    private readonly ILookup<(bool Series, int Id), Movie> byTmdb = titles
        .Where(title => title.Id > 0).ToLookup(title => (title.IsSeries, title.Id));
    private readonly ILookup<(bool Series, string Id), Movie> byImdb = titles
        .Where(title => !string.IsNullOrWhiteSpace(title.ImdbId)).ToLookup(title => (title.IsSeries, title.ImdbId!.ToLowerInvariant()));
    private readonly ILookup<(bool Series, string Title, string Year), Movie> byTitle = titles
        .Where(title => title.Year.Length == 4).ToLookup(TitleAndYear);

    private static (bool, string, string) TitleAndYear(Movie title) =>
        (title.IsSeries, string.Concat(title.Title.ToUpperInvariant().Where(char.IsLetterOrDigit)), title.Year);

    private static bool Compatible(Movie first, Movie second) =>
        (first.Id <= 0 || second.Id <= 0 || first.Id == second.Id) &&
        (string.IsNullOrWhiteSpace(first.ImdbId) || string.IsNullOrWhiteSpace(second.ImdbId) ||
            string.Equals(first.ImdbId, second.ImdbId, StringComparison.OrdinalIgnoreCase));

    internal Movie? Find(Movie title)
    {
        if (title.Id > 0 && byTmdb[(title.IsSeries, title.Id)].FirstOrDefault() is { } byId) return byId;
        if (!string.IsNullOrWhiteSpace(title.ImdbId) &&
            byImdb[(title.IsSeries, title.ImdbId.ToLowerInvariant())].FirstOrDefault(other => Compatible(title, other)) is { } byExternalId)
            return byExternalId;
        var key = TitleAndYear(title);
        if (key.Item2.Length == 0 || key.Item3.Length != 4) return null;
        var candidates = byTitle[key].Where(other => Compatible(title, other)).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    internal static Movie[] Merge(Movie[] catalogTitles, Movie[] serverTitles, JellyfinConnection server)
    {
        var serverIndex = new JellyfinTitleIndex(serverTitles);
        var catalogIndex = new JellyfinTitleIndex(catalogTitles);
        var paired = catalogTitles.Select(title =>
            serverIndex.Find(title) is { } match && catalogIndex.Find(match)?.TitleKey == title.TitleKey
                ? title with { JellyfinMatch = (server, match) } : title).ToArray();
        var matchedItems = paired.Where(title => title.JellyfinMatch.HasValue)
            .Select(title => title.JellyfinMatch!.Value.Title).ToArray();
        var matchedKeys = matchedItems.Select(title => title.TitleKey).ToHashSet();
        var matchedIds = matchedItems.Where(title => title.Id > 0).Select(title => (title.IsSeries, title.Id)).ToHashSet();
        var serverOnly = serverTitles.Where(title => !matchedKeys.Contains(title.TitleKey) && !matchedIds.Contains((title.IsSeries, title.Id)));
        return [.. paired, .. serverOnly];
    }
}
