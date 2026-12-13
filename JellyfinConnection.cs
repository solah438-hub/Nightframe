using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nightframe;

internal sealed record PersonalMedia(string? File, string? Server, Guid Item, string? Source = null,
    long Length = 0, long Modified = 0, string? Artwork = null, string? BackgroundArtwork = null, string? ItemType = null)
{
    internal string Key => File is not null ? "file:" + File.ToUpperInvariant() : $"jellyfin:{Server}:{Item:N}";
    internal string Identity => $"{Key}:{Length}:{Modified}:{Source}";
}

internal sealed class JellyfinConnection(string url, Guid userId, string token)
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JellyfinGuidConverter() }
    };
    private const string Device = "MediaBrowser Client=\"Nightframe\", Device=\"Windows\", DeviceId=\"NightframeDesktop\", Version=\"1.2.0\"";

    public string Url { get; } = url;
    public Guid UserId { get; } = userId;
    public string Token { get; } = token;

    internal record ItemsResponse(Item[] Items, int TotalRecordCount);
    internal record Item(Guid Id, string Name, string Type, string? SeriesName, int? ParentIndexNumber,
        int? IndexNumber, long? RunTimeTicks, UserData? UserData,
        Dictionary<string, Dictionary<string, Trickplay>>? Trickplay, string? Etag, MediaSource[]? MediaSources,
        string? Overview, int? ProductionYear, string[]? BackdropImageTags,
        string[]? Genres, string[]? Taglines, Person[]? People, double? CommunityRating, ProviderIds? ProviderIds,
        Guid? SeriesId = null);
    internal record ProviderIds(string? Tmdb, string? Imdb);
    internal record Person(string Name, string? Role, string Type);
    internal enum LibraryCategory { Movie, Series }
    internal record MediaSource(string Id, long? RunTimeTicks);
    internal record UserData(long PlaybackPositionTicks, bool Played);
    internal record Trickplay(int Width, int Height, int TileWidth, int TileHeight, int ThumbnailCount, int Interval);
    private record SignIn(string? AccessToken, User? User);
    private record User(Guid Id);
    private const string SignInPath = "Users/AuthenticateByName";
    private record Segment(string Type, long StartTicks, long EndTicks);
    private record Segments(Segment[] Items);

    private sealed class JellyfinGuidConverter : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out var id)
                ? id : throw new JsonException("Jellyfin returned an invalid identifier.");

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("N"));
    }

    internal static string Normalize(string address)
    {
        const string invalid = "Enter the Jellyfin URL from your browser, including http:// or https://.";
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0)
            throw new FormatException(invalid);

        var path = uri.AbsolutePath.TrimEnd('/');
        // Jellyfin's browser client uses /web/ and puts the login route in the fragment.
        if (path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)) path = path[..^"/web/index.html".Length];
        else if (path.EndsWith("/web", StringComparison.OrdinalIgnoreCase)) path = path[..^"/web".Length];
        else if (uri.Query.Length != 0 || uri.Fragment.Length != 0) throw new FormatException(invalid);
        return uri.GetLeftPart(UriPartial.Authority) + path + "/";
    }

    internal static async Task<JellyfinConnection> SignInAsync(string address, string user, string password, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(user)) throw new FormatException("Enter your Jellyfin username.");
        var url = Normalize(address);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var guest = new JellyfinConnection(url, Guid.Empty, "");
            using var request = guest.Request(SignInPath, new { Username = user, Pw = password });
            using var response = await Client.SendAsync(request, ct);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var from = request.RequestUri!;
                if (response.Headers.Location is not { } location || !Uri.TryCreate(from, location, out var to) ||
                    !string.Equals(to.IdnHost, from.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                    !(from.Scheme == to.Scheme && from.Port == to.Port || from.Scheme == "http" && to.Scheme == "https") ||
                    to.UserInfo.Length != 0 || to.Query.Length != 0 || to.Fragment.Length != 0 ||
                    !to.AbsolutePath.EndsWith("/" + SignInPath, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("Jellyfin redirected sign-in. Paste the final Jellyfin URL shown in the browser and try again.");
                url = to.GetLeftPart(UriPartial.Path)[..^SignInPath.Length];
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType == "text/html")
                throw new InvalidDataException("The address returned a web page instead of the Jellyfin API. Check the server URL in your browser.");
            var reply = await response.Content.ReadFromJsonAsync<SignIn>(Json, ct);
            if (reply?.User is not { } account || account.Id == Guid.Empty || string.IsNullOrWhiteSpace(reply.AccessToken))
                throw new InvalidDataException("Jellyfin returned an incomplete sign-in response.");
            return new JellyfinConnection(url, account.Id, reply.AccessToken);
        }
        throw new FormatException("Jellyfin kept redirecting sign-in. Paste the final Jellyfin URL shown in the browser.");
    }

    internal static string SignInError(HttpRequestException error) => error.StatusCode switch
    {
        HttpStatusCode.Unauthorized => "Jellyfin rejected this sign-in (401). Check the Jellyfin username and password.",
        HttpStatusCode.Forbidden => "The server or reverse proxy denied sign-in (403). Check that your account can sign in from this connection.",
        HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed => "The Jellyfin sign-in endpoint was not found. Paste the URL that opens Jellyfin in your browser.",
        HttpStatusCode.TooManyRequests => "Jellyfin is limiting sign-in attempts (429). Wait a moment before trying again.",
        { } status => $"The server returned HTTP {(int)status} during Jellyfin sign-in.",
        null => error.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "Windows couldn’t resolve the Jellyfin hostname. Copy the working address from your browser.",
            HttpRequestError.SecureConnectionError => "Windows couldn’t establish a trusted HTTPS connection to Jellyfin. Check the server’s certificate.",
            _ => "Nightframe couldn’t reach Jellyfin. Check the address and whether this PC can reach it."
        }
    };

    internal Task<ItemsResponse> ListAsync(LibraryCategory category, int offset, string query, CancellationToken ct,
        bool refresh = false, int view = 0) => BrowseAsync(
        $"Items?userId={UserId:N}&recursive=true&includeItemTypes={category}&fields=Overview,Genres,ProviderIds&sortBy={(view == 1 ? "DateCreated&sortOrder=Descending" : "SortName")}{(view == 2 ? "&filters=IsUnplayed" : view == 3 ? "&filters=IsResumable" : "")}&limit=48&startIndex={offset}&searchTerm={Uri.EscapeDataString(query)}",
        ct, refresh, search: query.Length > 0);

    internal Task<ItemsResponse> SimilarAsync(Guid item, CancellationToken ct) =>
        BrowseAsync($"Items/{item:N}/Similar?userId={UserId:N}&limit=24&fields=Overview,Genres,ProviderIds", ct);

    internal async Task<Item[]> AvailabilityAsync(CancellationToken ct, bool refresh)
    {
        var titles = new List<Item>();
        for (var offset = 0; ;)
        {
            var page = await BrowseAsync(
                $"Items?userId={UserId:N}&recursive=true&includeItemTypes=Movie,Series&fields=ProviderIds&enableImages=false&enableUserData=false&sortBy=SortName&enableTotalRecordCount=true&limit=250&startIndex={offset}",
                ct, refresh).ConfigureAwait(false);
            titles.AddRange(page.Items);
            offset += page.Items.Length;
            if (page.Items.Length == 0 || offset >= page.TotalRecordCount) return titles.ToArray();
        }
    }

    internal Task<ItemsResponse> SeasonsAsync(Guid series, CancellationToken ct) =>
        BrowseAsync($"Shows/{series:N}/Seasons?userId={UserId:N}&isMissing=false", ct);

    internal Task<ItemsResponse> EpisodesAsync(Guid series, Guid season, CancellationToken ct) =>
        BrowseAsync($"Shows/{series:N}/Episodes?userId={UserId:N}&seasonId={season:N}&isMissing=false&fields=Overview", ct);

    internal async Task<Item?> DetailsAsync(Guid item, CancellationToken ct)
    {
        var page = await BrowseAsync($"Items?userId={UserId:N}&ids={item:N}&fields=Overview,Genres,Taglines,People,ProviderIds", ct)
            .ConfigureAwait(false);
        return page.Items.FirstOrDefault(result => result.Id == item);
    }

    private async Task<ItemsResponse> BrowseAsync(string path, CancellationToken ct, bool refresh = false, bool search = false)
    {
        var key = (search ? "search/" : "") + $"jellyfin/{Url}/{UserId:N}/{path}";
        var bytes = await NightframeCache.MetadataAsync(key, async () =>
        {
            // Share the fetch across views while each caller can cancel its own wait.
            var page = await GetAsync<ItemsResponse>(path, CancellationToken.None).ConfigureAwait(false);
            return JsonSerializer.SerializeToUtf8Bytes(page, Json);
        }, ct, refresh).ConfigureAwait(false);
        return JsonSerializer.Deserialize<ItemsResponse>(bytes, Json)
            ?? throw new InvalidDataException("Jellyfin returned an empty library response.");
    }

    internal Task<Item> ItemAsync(Guid item, CancellationToken ct) =>
        GetAsync<Item>($"Items/{item:N}?userId={UserId:N}", ct);

    internal Uri Stream(Guid item, string source, string? transcodeSession = null) => new(new Uri(Url),
        $"Videos/{item:N}/stream{(transcodeSession is null ? "?static=true" :
            $".mp4?static=false&videoCodec=h264&audioCodec=aac&enableAutoStreamCopy=false&maxWidth=1920&videoBitRate=8000000&playSessionId={transcodeSession}")}&mediaSourceId={Uri.EscapeDataString(source)}&ApiKey={Uri.EscapeDataString(Token)}");

    internal Uri Poster(Guid item) => new(new Uri(Url), $"Items/{item:N}/Images/Primary?maxWidth=342");
    internal Uri Backdrop(Guid item) => new(new Uri(Url), $"Items/{item:N}/Images/Backdrop?maxWidth=1280");

    internal async Task<SkipMarker[]> SegmentsAsync(Guid item, long duration, CancellationToken ct)
    {
        var result = await GetAsync<Segments>($"MediaSegments/{item:N}", ct);
        return result.Items.Where(segment => segment.Type is "Intro" or "Outro" &&
                segment.StartTicks >= 0 && segment.EndTicks > segment.StartTicks &&
                segment.EndTicks / (double)TimeSpan.TicksPerMillisecond <= duration + 1000)
            .Select(segment => new SkipMarker(segment.Type == "Intro" ? MarkerKind.Intro : MarkerKind.Credits,
                TimeSpan.FromTicks(segment.StartTicks).TotalSeconds,
                Math.Min(duration / 1000d, TimeSpan.FromTicks(segment.EndTicks).TotalSeconds), MarkerSource.Jellyfin)).ToArray();
    }

    internal async Task<byte[]> TileAsync(Guid item, string source, int width, int index, CancellationToken ct)
    {
        using var request = Request($"Videos/{item:N}/Trickplay/{width}/{index}.jpg?mediaSourceId={Uri.EscapeDataString(source)}");
        using var response = await Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    internal async Task ReportAsync(string route, Guid item, string source, string session, long ticks, bool paused, CancellationToken ct,
        bool transcoding = false)
    {
        using var request = Request(route, new { ItemId = item, PlaySessionId = session,
            MediaSourceId = source, PositionTicks = ticks, IsPaused = paused, CanSeek = true,
            PlayMethod = transcoding ? "Transcode" : "DirectPlay" });
        using var response = await Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    private HttpRequestMessage Request(string path, object? body = null)
    {
        var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(new Uri(Url), path));
        request.Headers.TryAddWithoutValidation("Authorization", Token.Length == 0 ? Device :
            Device + $", Token=\"{Uri.EscapeDataString(Token)}\"");
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        return request;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct, object? body = null)
    {
        using var request = Request(path, body);
        using var response = await Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new InvalidDataException("Jellyfin returned an empty response.");
    }
}
