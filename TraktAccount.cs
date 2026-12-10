using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nightframe;

internal sealed class TraktAccount(string clientId, string clientSecret)
{
    private static readonly Uri Auth = new("https://auth.trakt.tv/");
    private static readonly Uri Api = new("https://api.trakt.tv/");
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal string ClientId { get; } = clientId;
    internal string ClientSecret { get; } = clientSecret;

    internal sealed record DeviceCode([property: JsonPropertyName("device_code")] string Code,
        [property: JsonPropertyName("user_code")] string UserCode,
        [property: JsonPropertyName("verification_url")] string VerificationUrl,
        [property: JsonPropertyName("expires_in")] int ExpiresIn, int Interval);
    internal sealed record Token([property: JsonPropertyName("access_token")] string Access,
        [property: JsonPropertyName("refresh_token")] string Refresh,
        [property: JsonPropertyName("expires_in")] long ExpiresIn,
        [property: JsonPropertyName("created_at")] long CreatedAt);
    internal sealed record Ids(int? Tmdb, string? Imdb);
    internal sealed record Title([property: JsonPropertyName("title")] string? Name, int? Year, Ids? Ids);
    internal sealed record Episode(int Season, int Number, [property: JsonPropertyName("title")] string? Name);
    internal sealed record Entry(string Type, Title? Movie, Title? Show, Episode? Episode,
        [property: JsonPropertyName("watched_at")] DateTimeOffset? WatchedAt);

    internal async Task<DeviceCode> BeginAsync(CancellationToken ct)
    {
        using var response = await OAuthAsync("oauth/device/code", new { client_id = ClientId }, ct);
        response.EnsureSuccessStatusCode();
        var code = await ReadAsync<DeviceCode>(response, ct);
        if (string.IsNullOrWhiteSpace(code.Code) || string.IsNullOrWhiteSpace(code.UserCode) || code.ExpiresIn <= 0)
            throw new InvalidDataException("Trakt returned incomplete sign-in details.");
        return code;
    }

    internal async Task<Token> WaitAsync(DeviceCode code, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Min(code.ExpiresIn, 1800));
        var interval = Math.Max(5, code.Interval);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), ct);
            using var response = await OAuthAsync("oauth/device/token",
                new { code = code.Code, client_id = ClientId, client_secret = ClientSecret }, ct);
            if (response.IsSuccessStatusCode) return await ReadAsync<Token>(response, ct);
            if (response.StatusCode == HttpStatusCode.BadRequest) continue;
            if (response.StatusCode == HttpStatusCode.TooManyRequests) { interval += 5; continue; }
            throw new InvalidOperationException("Trakt rejected, cancelled, or expired the sign-in request.");
        }
        throw new InvalidOperationException("The Trakt code expired. Open a new sign-in code.");
    }

    internal async Task<Token> RefreshAsync(Token token, CancellationToken ct)
    {
        var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - token.CreatedAt;
        if (age >= 0 && age < token.ExpiresIn - 300) return token;
        using var response = await OAuthAsync("oauth/token",
            new { refresh_token = token.Refresh, client_id = ClientId, client_secret = ClientSecret,
                grant_type = "refresh_token", redirect_uri = "urn:ietf:wg:oauth:2.0:oob" }, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            throw new InvalidOperationException("The Trakt sign-in expired. Reconnect your account.");
        response.EnsureSuccessStatusCode();
        return await ReadAsync<Token>(response, ct);
    }

    internal async Task<Entry[]> ReadEntriesAsync(string route, Token token, CancellationToken ct)
    {
        const int size = 100;
        var results = new List<Entry>();
        for (var page = 1; page <= 1000; page++)
        {
            using var response = await SendAsync($"{route}?page={page}&limit={size}", token, null, ct);
            response.EnsureSuccessStatusCode();
            var rows = await ReadAsync<Entry[]>(response, ct);
            results.AddRange(rows);
            var hasPages = response.Headers.TryGetValues("X-Pagination-Page-Count", out var values) &&
                int.TryParse(values.FirstOrDefault(), out var count) && page >= count;
            if (hasPages || rows.Length < size) return results.ToArray();
        }
        throw new InvalidOperationException("Trakt returned more pages than Nightframe can review in one sync.");
    }

    internal async Task WriteAsync(string route, Token token, object items, CancellationToken ct)
    {
        using var response = await SendAsync(route, token, items, ct);
        response.EnsureSuccessStatusCode();
        var payload = await ReadAsync<JsonElement>(response, ct);
        if (payload.TryGetProperty("not_found", out var missing) && missing.ValueKind == JsonValueKind.Object &&
            missing.EnumerateObject().Any(section => section.Value.ValueKind == JsonValueKind.Array && section.Value.GetArrayLength() > 0))
            throw new InvalidOperationException("Trakt couldn’t match some exported titles. Sync again to review what is still missing.");
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new InvalidDataException("Trakt returned an empty response.");

    private static Task<HttpResponseMessage> OAuthAsync(string route, object body, CancellationToken ct) =>
        Client.PostAsJsonAsync(new Uri(Auth, route), body, ct);

    private async Task<HttpResponseMessage> SendAsync(string route, Token token, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(Api, route));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Access);
        request.Headers.Add("trakt-api-key", ClientId);
        request.Headers.Add("trakt-api-version", "2");
        request.Headers.UserAgent.ParseAdd("Nightframe/1.2.0");
        if (body is not null) request.Content = JsonContent.Create(body);
        var response = await Client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return response;
        response.Dispose();
        throw new InvalidOperationException("Trakt is limiting requests. Wait and run the sync again.");
    }
}
