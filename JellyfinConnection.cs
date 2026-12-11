using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nightframe;

internal sealed record PersonalMedia(string? File, string? Server, Guid Item, string? Source = null,
    long Length = 0, long Modified = 0, string? Artwork = null, string? BackgroundArtwork = null)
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
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Device = "MediaBrowser Client=\"Nightframe\", Device=\"Windows\", DeviceId=\"NightframeDesktop\", Version=\"1.2.0\"";

    public string Url { get; } = url;
    public Guid UserId { get; } = userId;
    public string Token { get; } = token;

    internal record ItemsResponse(Item[] Items, int TotalRecordCount);
    internal record Item(Guid Id, string Name, string Type, string? SeriesName, int? ParentIndexNumber,
        int? IndexNumber, long? RunTimeTicks, UserData? UserData,
        Dictionary<string, Dictionary<string, Trickplay>>? Trickplay, string? Etag, MediaSource[]? MediaSources);
    internal record MediaSource(string Id, long? RunTimeTicks);
    internal record UserData(long PlaybackPositionTicks, bool Played);
    internal record Trickplay(int Width, int Height, int TileWidth, int TileHeight, int ThumbnailCount, int Interval);
    private record SignIn(string AccessToken, User User);
    private record User(Guid Id);
    private record Segment(string Type, long StartTicks, long EndTicks);
    private record Segments(Segment[] Items);

    internal static string Normalize(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new FormatException("Enter the Jellyfin base URL, such as https://media.example.com.");
        return uri.AbsoluteUri.TrimEnd('/') + "/";
    }

    internal static async Task<JellyfinConnection> SignInAsync(string address, string user, string password, CancellationToken ct)
    {
        var url = Normalize(address);
        var guest = new JellyfinConnection(url, Guid.Empty, "");
        var reply = await guest.GetAsync<SignIn>("Users/AuthenticateByName", ct, new { Username = user, Pw = password });
        if (reply.User.Id == Guid.Empty || string.IsNullOrWhiteSpace(reply.AccessToken))
            throw new InvalidDataException("Jellyfin returned an incomplete sign-in response.");
        return new JellyfinConnection(url, reply.User.Id, reply.AccessToken);
    }

    internal Task<ItemsResponse> ListAsync(int offset, string query, CancellationToken ct) =>
        GetAsync<ItemsResponse>($"Items?userId={UserId:N}&recursive=true&includeItemTypes=Movie,Episode&fields=Trickplay&sortBy=SortName&limit=48&startIndex={offset}&searchTerm={Uri.EscapeDataString(query)}", ct);

    internal Task<Item> ItemAsync(Guid item, CancellationToken ct) =>
        GetAsync<Item>($"Items/{item:N}?userId={UserId:N}", ct);

    internal Uri Stream(Guid item, string source) => new(new Uri(Url),
        $"Videos/{item:N}/stream?static=true&mediaSourceId={Uri.EscapeDataString(source)}&api_key={Uri.EscapeDataString(Token)}");

    internal Uri Poster(Guid item) => new(new Uri(Url), $"Items/{item:N}/Images/Primary?maxWidth=342");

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

    internal async Task ReportAsync(string route, Guid item, string source, string session, long ticks, bool paused, CancellationToken ct)
    {
        using var request = Request(route, new { ItemId = item, PlaySessionId = session,
            MediaSourceId = source, PositionTicks = ticks, IsPaused = paused, CanSeek = true, PlayMethod = "DirectPlay" });
        using var response = await Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    private HttpRequestMessage Request(string path, object? body = null)
    {
        var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(new Uri(Url), path));
        request.Headers.TryAddWithoutValidation("Authorization", Device);
        if (Token.Length > 0) request.Headers.TryAddWithoutValidation("X-Emby-Token", Token);
        if (body is not null) request.Content = JsonContent.Create(body);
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
