using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nightframe;

internal sealed record Movie(
    int Id, string Title, string? Overview,
    [property: JsonPropertyName("poster_path")] string? Poster,
    [property: JsonPropertyName("backdrop_path")] string? Backdrop,
    [property: JsonPropertyName("release_date")] string? Release,
    int Runtime = 0, Genre[]? Genres = null, Credits? Credits = null,
    [property: JsonPropertyName("imdb_id")] string? ImdbId = null,
    [property: JsonPropertyName("media_type")] string? MediaType = null,
    string? Name = null, [property: JsonPropertyName("first_air_date")] string? FirstAir = null,
    [property: JsonPropertyName("vote_average")] double Rating = 0,
    [property: JsonPropertyName("external_ids")] ExternalIds? ExternalIds = null,
    Season[]? Seasons = null, int? SeasonNumber = null, int? EpisodeNumber = null,
    string? EpisodeTitle = null, string? Tagline = null,
    [property: JsonPropertyName("genre_ids")] int[]? GenreIds = null,
    [property: JsonPropertyName("belongs_to_collection")] CollectionReference? Collection = null,
    VideoList? Videos = null, PersonalMedia? Personal = null)
{
    [JsonIgnore]
    internal (JellyfinConnection Server, Movie Title)? JellyfinMatch { get; init; }

    public string Year => (IsSeries ? FirstAir : Release) is { Length: >= 4 } date ? date[..4] : "";
    public bool IsSeries => MediaType == "tv";
    public string TitleKey => Personal?.Key ?? $"{(IsSeries ? "tv" : "movie")}:{Id}";
    public string PlaybackKey => $"{TitleKey}:{SeasonNumber}:{EpisodeNumber}";
    public string PlaybackTitle => EpisodeNumber is { } episode
        ? $"{Title}  ·  S{SeasonNumber} E{episode}  ·  {EpisodeTitle}" : Title;
    public Movie ForEpisode(int season, Episode episode) => this with
    {
        SeasonNumber = season, EpisodeNumber = episode.Number, EpisodeTitle = episode.Name
    };
    public string? PosterUri => Personal?.Artwork ?? ImageUrl(Poster, "w342");
    public string? BackdropUri => Personal?.BackgroundArtwork ?? ImageUrl(Backdrop, "w1280");
    internal static string? ImageUrl(string? path, string size) =>
        path is { Length: > 1 } && path.StartsWith('/') ? $"https://image.tmdb.org/t/p/{size}{path}" : null;

    public static readonly Movie Bunny = new(10378, "Big Buck Bunny",
        "A good-natured giant rabbit gets even with three bullying woodland rodents.",
        null, null, "2008-04-10", 10, ImdbId: "tt1254207");
    public static readonly Movie Night = new(10331, "Night of the Living Dead",
        "Strangers take refuge in a farmhouse as the dead rise around them.",
        null, null, "1968-10-04", 96, ImdbId: "tt0063350");
}

internal sealed record Genre(string Name);
internal sealed record CastMember(string Name, string? Character,
    [property: JsonPropertyName("profile_path")] string? Profile);
internal sealed record Credits(CastMember[] Cast);
internal sealed record CollectionReference(int Id, string Name);
internal sealed record CollectionDetails(Movie[] Parts, string? Name,
    [property: JsonPropertyName("poster_path")] string? Poster,
    [property: JsonPropertyName("backdrop_path")] string? Backdrop)
{
    public string? TileArtwork => Movie.ImageUrl(Backdrop, "w780") ?? Movie.ImageUrl(Poster, "w342");
}
internal sealed record VideoList(Trailer[] Results);
internal sealed record Trailer(string Site, string Type, string Key, bool Official, string Name);
internal sealed record ExternalIds([property: JsonPropertyName("imdb_id")] string? ImdbId);
internal sealed record Season([property: JsonPropertyName("season_number")] int Number, string Name);
internal sealed record Episode(
    [property: JsonPropertyName("episode_number")] int Number, string Name, string? Overview,
    [property: JsonPropertyName("still_path")] string? Still, int? Runtime);
internal sealed record SeasonDetails(Episode[] Episodes);

internal sealed class Catalog
{
    private static readonly HttpClient Client = new()
    {
        BaseAddress = TmdbConnection.Api,
        Timeout = TimeSpan.FromSeconds(15)
    };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Page(Movie[] Results, [property: JsonPropertyName("total_pages")] int TotalPages);

    public string Credential { get; set; } = "";
    public bool IsConnected => Credential.Length > 0;

    public Task<Movie[]> SearchAsync(string query, CancellationToken cancellation) =>
        TitlesAsync($"search/multi?include_adult=false&query={Uri.EscapeDataString(query)}", null, cancellation);

    public async Task<Movie[]> SearchResultsAsync(string query, CancellationToken cancellation, bool refresh = false)
    {
        var route = $"search/multi?include_adult=false&query={Uri.EscapeDataString(query)}";
        var first = await GetAsync<Page>(route, cancellation, refresh);
        var remaining = await Task.WhenAll(Enumerable.Range(2, Math.Clamp(first.TotalPages - 1, 0, 3))
            .Select(page => GetAsync<Page>($"{route}&page={page}", cancellation, refresh)));
        return first.Results.Concat(remaining.SelectMany(page => page.Results))
            .Where(item => item.MediaType is "movie" or "tv")
            .Select(item => Normalize(item, item.MediaType!))
            .DistinctBy(item => item.TitleKey).ToArray();
    }

    public async Task<Movie[]> TitlesAsync(string path, string? mediaType, CancellationToken cancellation, bool refresh = false) =>
        (await GetAsync<Page>(path, cancellation, refresh).ConfigureAwait(false)).Results
            .Where(item => mediaType is not null || item.MediaType is "movie" or "tv")
            .Select(item => Normalize(item, mediaType ?? item.MediaType!)).ToArray();

    public async Task<Movie[]> RecommendationsAsync(Movie title, CancellationToken cancellation)
    {
        var type = title.IsSeries ? "tv" : "movie";
        var list = await GetAsync<Page>($"{type}/{title.Id}/recommendations", cancellation);
        return list.Results.Where(item => item.Id != title.Id && (item.MediaType is null || item.MediaType == type))
            .Select(item => Normalize(item, type)).ToArray();
    }

    public async Task<Movie> DetailsAsync(Movie title, CancellationToken cancellation)
    {
        var type = title.IsSeries ? "tv" : "movie";
        var result = await GetAsync<Movie>($"{type}/{title.Id}?append_to_response=credits,external_ids,videos", cancellation);
        return Normalize(result, type);
    }

    public Task<SeasonDetails> SeasonAsync(int seriesId, int season, CancellationToken cancellation) =>
        GetAsync<SeasonDetails>($"tv/{seriesId}/season/{season}", cancellation);

    public async Task<Movie> MovieTileAsync(int id, CancellationToken cancellation, bool refresh = false) =>
        Normalize(await GetAsync<Movie>($"movie/{id}", cancellation, refresh), "movie");

    public async Task<Movie[]> CollectionAsync(int id, CancellationToken cancellation, bool refresh = false) =>
        (await GetAsync<CollectionDetails>($"collection/{id}", cancellation, refresh)).Parts
            .OrderBy(part => string.IsNullOrWhiteSpace(part.Release))
            .ThenBy(part => part.Release, StringComparer.Ordinal).ThenBy(part => part.Id)
            .Select(part => Normalize(part, "movie")).ToArray();

    public Task<CollectionDetails> CollectionPreviewAsync(int id, CancellationToken cancellation) =>
        GetAsync<CollectionDetails>($"collection/{id}", cancellation);

    private sealed record Company([property: JsonPropertyName("logo_path")] string? Logo);
    private sealed record MovieImages(ImageVariant[]? Logos);
    private sealed record ImageVariant(
        [property: JsonPropertyName("file_path")] string? Path,
        [property: JsonPropertyName("iso_639_1")] string? Language,
        [property: JsonPropertyName("vote_count")] int Votes);

    public async Task<string?> CompanyLogoAsync(int company, CancellationToken cancellation) =>
        Movie.ImageUrl((await GetAsync<Company>($"company/{company}", cancellation)).Logo, "w500");

    public async Task<string?> FilmLogoAsync(int movie, CancellationToken cancellation)
    {
        var images = await GetAsync<MovieImages>($"movie/{movie}/images?include_image_language=en,null", cancellation);
        var best = images.Logos?.Where(item => item.Path?.EndsWith(".png", StringComparison.OrdinalIgnoreCase) == true)
            .OrderByDescending(item => item.Language == "en").ThenByDescending(item => item.Votes).FirstOrDefault();
        return Movie.ImageUrl(best?.Path, "w500");
    }

    private sealed record Keyword(int Id, string Name);
    private sealed record Keywords(Keyword[] Results);

    public async Task<string> PeriodKeywordsAsync(CancellationToken cancellation, bool refresh = false)
    {
        var terms = new[] { "period drama", "costume drama", "historical drama" };
        var result = await Task.WhenAll(terms.Select(async name =>
            (await GetAsync<Keywords>($"search/keyword?query={Uri.EscapeDataString(name)}", cancellation, refresh)).Results
                .Where(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(item => item.Id)));
        return string.Join("%7C", result.SelectMany(ids => ids).Distinct());
    }

    private static Movie Normalize(Movie title, string type) => title with
    {
        Title = type == "tv" ? title.Name ?? title.Title ?? "Untitled" : title.Title ?? "Untitled",
        MediaType = type, ImdbId = title.ImdbId ?? title.ExternalIds?.ImdbId
    };

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellation, bool refresh = false)
    {
        var credential = Credential;
        var bytes = await NightframeCache.MetadataAsync(path, async () =>
        {
            using var request = TmdbConnection.CreateRequest(path, credential);
            using var response = await Client.SendAsync(request).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("TMDB rejected the saved credential. Check the API key or read access token in Settings.");
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            using var document = JsonDocument.Parse(payload);
            return payload;
        }, cancellation, refresh).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, Json)
            ?? throw new InvalidOperationException("TMDB returned an empty response.");
    }

}
