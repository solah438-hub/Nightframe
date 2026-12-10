using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nightframe;

internal enum MarkerSource { Auto, SkipDb, TheIntroDb, Off, Jellyfin, Local }
internal enum MarkerKind { Intro, Credits }
internal sealed record SkipMarker(MarkerKind Kind, double Start, double End, MarkerSource Source)
{
    public bool Covers(double time) => time >= Start && time < End - .75;
}

internal static class SkipMarkers
{
    internal const int DurationToleranceMs = 1000;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(8) };

    public static async Task<SkipMarker[]> LoadAsync(Movie movie, MarkerSource source, long duration,
        CancellationToken cancellation)
    {
        if (source == MarkerSource.Off) return [];
        var skipDb = source is MarkerSource.Auto or MarkerSource.SkipDb
            ? FetchAsync(MarkerSource.SkipDb, movie, duration, cancellation) : Task.FromResult<SkipMarker[]>([]);
        var introDb = source is MarkerSource.Auto or MarkerSource.TheIntroDb
            ? FetchAsync(MarkerSource.TheIntroDb, movie, duration, cancellation) : Task.FromResult<SkipMarker[]>([]);
        await Task.WhenAll(skipDb, introDb);
        return skipDb.Result.Concat(introDb.Result.Where(marker =>
            !skipDb.Result.Any(preferred => preferred.Kind == marker.Kind))).ToArray();
    }

    private static async Task<SkipMarker[]> FetchAsync(MarkerSource source, Movie movie, long duration,
        CancellationToken cancellation)
    {
        var imdb = movie.ImdbId;
        if (source == MarkerSource.SkipDb && (imdb is null || !Regex.IsMatch(imdb, @"\Att[0-9]{7,12}\z"))) return [];
        if (movie.IsSeries && (movie.SeasonNumber is null || movie.EpisodeNumber is null)) return [];
        var episode = movie.IsSeries ? $"&season={movie.SeasonNumber}&episode={movie.EpisodeNumber}" : "";
        var url = source == MarkerSource.SkipDb
            ? FormattableString.Invariant($"https://api.skipdb.tv/api/segments?imdb_id={imdb}{episode}&duration={duration / 1000d:0.000}&adjust=none")
            : FormattableString.Invariant($"https://api.theintrodb.org/v4/media?tmdb_id={movie.Id}{episode}&duration_ms={duration}&details=true&merge_unknown=false");
        try
        {
            using var response = await Client.GetAsync(url, cancellation);
            if (response.StatusCode == HttpStatusCode.NotFound) return [];
            response.EnsureSuccessStatusCode();
            await using var content = await response.Content.ReadAsStreamAsync(cancellation);
            using var json = await JsonDocument.ParseAsync(content, cancellationToken: cancellation);
            return Parse(source, json.RootElement, duration, movie.IsSeries);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            return [];
        }
    }

    internal static SkipMarker[] Parse(MarkerSource source, JsonElement json, long duration, bool isSeries = false)
    {
        if (json.ValueKind != JsonValueKind.Object) return [];
        var fields = source == MarkerSource.SkipDb ? Property(json, "segments") : json;
        if (source == MarkerSource.TheIntroDb &&
            (Property(json, "type").ToString() != (isSeries ? "tv" : "movie") ||
             !Matches(Number(json, "group_duration_ms"), duration))) return [];
        var markers = new List<SkipMarker>();
        foreach (var kind in new[] { MarkerKind.Intro, MarkerKind.Credits })
        {
            var field = Property(fields, kind == MarkerKind.Intro ? "intro" :
                source == MarkerSource.SkipDb ? "outro" : "credits");
            if (source == MarkerSource.SkipDb)
            {
                if (Property(field, "match").ToString() == "exact" &&
                    Property(field, "adjusted").ValueKind != JsonValueKind.True &&
                    (Number(field, "offset_ms") ?? 0) == 0 &&
                    (Number(field, "duration_ms") is not { } stored || Matches(stored, duration)))
                    AddMarker(field, kind, source, duration, markers);
            }
            else if (field.ValueKind == JsonValueKind.Array)
                foreach (var entry in field.EnumerateArray())
                    AddMarker(entry, kind, source, duration, markers);
        }
        return markers.ToArray();
    }

    private static bool Matches(double? candidate, long duration) =>
        candidate is { } value && Math.Abs(value - duration) <= DurationToleranceMs;

    private static void AddMarker(JsonElement value, MarkerKind kind, MarkerSource source, long duration,
        List<SkipMarker> markers)
    {
        var startField = Property(value, "start_ms");
        var endField = Property(value, "end_ms");
        var start = Number(value, "start_ms") ?? (kind == MarkerKind.Intro && startField.ValueKind == JsonValueKind.Null ? 0 : -1);
        var end = Number(value, "end_ms") ?? (kind == MarkerKind.Credits && endField.ValueKind == JsonValueKind.Null ? duration : -1);
        if (start < 0 || end - start < 5000 || end > duration + DurationToleranceMs) return;
        if (kind == MarkerKind.Intro && (start >= duration / 2d || end - start > 300_000)) return;
        if (kind == MarkerKind.Credits && start < duration / 2d) return;
        markers.Add(new SkipMarker(kind, start / 1000, Math.Min(end, duration) / 1000, source));
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static double? Number(JsonElement element, string name)
    {
        var value = Property(element, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number : null;
    }
}
