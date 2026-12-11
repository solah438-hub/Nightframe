using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;

namespace Nightframe;

internal static class MediaDownloads
{
    internal sealed record Source(string? Title, string? Description, double? Duration, Format[]? Formats,
        string? Thumbnail = null, [property: JsonPropertyName("webpage_url")] string? WebpageUrl = null,
        string? Url = null, Source?[]? Entries = null);
    internal sealed record Format(
        [property: JsonPropertyName("format_id")] string Id,
        string? Ext, string? Vcodec, string? Acodec, int? Width, int? Height, double? Fps,
        double? Filesize, [property: JsonPropertyName("filesize_approx")] double? EstimatedSize,
        [property: JsonPropertyName("has_drm")] bool? Protected);
    internal sealed record Quality(string Selector, string Container, string Label);
    internal sealed record Transfer(double? Percent, string Status);
    internal sealed record Artwork(byte[]? Poster, byte[]? Backdrop);
    internal sealed record PlaylistEntry(Uri Link, string Title, int Position);
    internal sealed record Entry(Movie Movie, string SourceUrl);
    private static readonly JsonSerializerOptions ExtractorJson = new(JsonSerializerDefaults.Web);

    internal static Uri ParseLink(string input)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0)
            throw new ArgumentException("Enter an HTTP or HTTPS video link.");
        return uri;
    }

    internal static async Task<Source> InspectAsync(string tool, Uri url, CancellationToken ct)
    {
        var source = await InspectLinkAsync(tool, url, playlist: false, ct);
        return source.Formats is { Length: > 0 } ? source :
            throw new InvalidDataException("That link did not return a single downloadable video.");
    }

    internal static async Task<Source> InspectLinkAsync(string tool, Uri url, bool playlist, CancellationToken ct)
    {
        var result = await MediaTools.RunAsync(tool,
            ["--ignore-config", "--encoding", "utf-8", "--flat-playlist",
             playlist ? "--yes-playlist" : "--no-playlist", "--no-warnings", "--socket-timeout", "15",
             "--skip-download", "--dump-single-json", "--", url.AbsoluteUri], ct);
        return JsonSerializer.Deserialize<Source>(result.Output, ExtractorJson)
            ?? throw new InvalidDataException("The source did not return media information.");
    }

    internal static PlaylistEntry[] PlaylistItems(Source source) => (source.Entries ?? [])
        .OfType<Source>()
        .Select((item, index) => (Link: WebLink(item.WebpageUrl) ?? WebLink(item.Url), item.Title, Position: index))
        .Where(item => item.Link is not null)
        .Select(item => new PlaylistEntry(item.Link!, string.IsNullOrWhiteSpace(item.Title) ? "Untitled video" : item.Title, item.Position))
        .ToArray();

    internal static Uri? WebLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme is "https" or "http" &&
        parsed.UserInfo.Length == 0 ? parsed : null;

    internal static int Minutes(Source source) => source.Duration is double seconds && double.IsFinite(seconds)
        ? (int)Math.Clamp(Math.Round(seconds / 60), 0, int.MaxValue) : 0;

    internal static Quality? ChooseQuality(Source source, bool canMerge, int? maxHeight)
    {
        if (maxHeight is not int limit) return Qualities(source, canMerge).FirstOrDefault();
        var available = source.Formats?.Where(format => format.Height is null || format.Height <= limit).ToArray();
        return Qualities(source with { Formats = available }, canMerge).FirstOrDefault();
    }

    internal static Quality[] Qualities(Source source, bool canMerge)
    {
        var formats = (source.Formats ?? []).Where(format => format.Protected != true &&
            !string.IsNullOrEmpty(format.Id) && format.Id.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')).ToArray();
        var audio = formats.Where(format => format.Vcodec == "none" && format.Acodec != "none").ToArray();
        return formats.Reverse().Where(format => format.Vcodec != "none" &&
                format.Ext is "mp4" or "webm" or "mkv" or "mov")
            .OrderByDescending(format => format.Height)
            .ThenByDescending(format => format.Width)
            .ThenByDescending(format => format.Fps)
            .Select(format =>
            {
                var track = canMerge && format.Acodec == "none"
                    ? audio.LastOrDefault(candidate => candidate.Ext == format.Ext ||
                        (format.Ext == "mp4" && candidate.Ext == "m4a"))
                    : null;
                if (format.Acodec == "none" && track is null) return null;
                var resolution = format.Height is int height ? $"{height}p" : "Source quality";
                var fps = format.Fps is > 0 ? $" · {format.Fps:0.##} fps" : "";
                var videoSize = format.Filesize ?? format.EstimatedSize;
                var audioSize = track is null ? 0 : track.Filesize ?? track.EstimatedSize;
                var size = videoSize + audioSize;
                var sizeLabel = size is > 0 ? $" · ~{size.Value / 1048576d:0.0} MB" : "";
                var codec = format.Vcodec?.Split('.')[0];
                var codecLabel = codec is null ? "" : $" · {codec}";
                var container = format.Ext!;
                var selector = track is null ? format.Id : $"{format.Id}+{track.Id}";
                return new Quality(selector, container, $"{resolution}{fps} · {container.ToUpperInvariant()}{codecLabel}{sizeLabel}");
            }).OfType<Quality>().DistinctBy(quality => quality.Label).ToArray();
    }

    internal static async Task<Entry> SaveAsync(string tool, string? ffmpeg, string folder, string index,
        Uri link, Quality quality, string title, string? description, string? year, int runtime,
        string? artwork, CancellationToken ct, bool sourceArtwork = false, IProgress<Transfer>? progress = null,
        Artwork? matchedArtwork = null, Guid? jobId = null)
    {
        ct.ThrowIfCancellationRequested();
        var id = (jobId ?? Guid.NewGuid()).ToString("N");
        var stage = Path.Combine(folder, $".nightframe-{id}.partial");
        var destination = Path.Combine(folder, $"Nightframe-{id}");
        var manifest = Path.Combine(index, id + ".json");
        if (File.Exists(manifest))
            return JsonSerializer.Deserialize<Entry>(File.ReadAllText(manifest))
                ?? throw new InvalidDataException("The saved download entry could not be read.");
        // Recover a shutdown between moving the finished folder and publishing its library entry.
        if (Directory.Exists(destination)) Directory.Move(destination, stage);
        Directory.CreateDirectory(stage);
        var committed = false;
        var moved = false;
        try
        {
            var arguments = new List<string> { "--ignore-config", "--encoding", "utf-8", "--no-playlist", "--no-warnings",
                "--socket-timeout", "20", "--continue", "--part", "--progress", "--newline", "--progress-delta", "0.5",
                "--progress-template", "download:NF_PROGRESS:%(progress._percent_str)s",
                "--progress-template", "postprocess:NF_PROCESS:%(progress.status)s", "--format", quality.Selector,
                "--paths", stage, "--output", "video.%(ext)s", "--print", "after_move:NF_FILE:%(filepath)s" };
            if (sourceArtwork && artwork is null && matchedArtwork?.Poster is null) arguments.Add("--write-thumbnail");
            if (ffmpeg is not null)
                arguments.AddRange(["--ffmpeg-location", ffmpeg, "--merge-output-format", quality.Container]);
            arguments.AddRange(["--", link.AbsoluteUri]);
            var result = await MediaTools.RunAsync(tool, arguments, ct, onLine: line =>
            {
                if (line.StartsWith("NF_PROGRESS:", StringComparison.Ordinal))
                {
                    var raw = line["NF_PROGRESS:".Length..].Trim().TrimEnd('%');
                    var percent = double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
                        ? (double?)Math.Clamp(value, 0, 100) : null;
                    progress?.Report(new Transfer(percent, "Downloading"));
                }
                else if (line.StartsWith("NF_PROCESS:", StringComparison.Ordinal))
                    progress?.Report(new Transfer(null, "Finishing file"));
            });
            var path = result.Output.Split('\n').LastOrDefault(line => line.StartsWith("NF_FILE:", StringComparison.Ordinal))
                ?["NF_FILE:".Length..].Trim() ?? Path.Combine(stage, $"video.{quality.Container}");
            if (!Path.IsPathFullyQualified(path))
                throw new InvalidDataException("The downloader did not report a finished file.");
            var file = new FileInfo(Path.GetFullPath(path));
            if (!string.Equals(file.DirectoryName, stage, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(file.Name, $"video.{quality.Container}", StringComparison.OrdinalIgnoreCase) ||
                !file.Exists || file.Length == 0)
                throw new InvalidDataException("The downloader did not produce the selected video file.");

            string? artworkName = null;
            string? backdropName = null;
            if (artwork is not null)
            {
                artworkName = "artwork" + Path.GetExtension(artwork);
                File.Copy(artwork, Path.Combine(stage, artworkName), overwrite: true);
            }
            else if (matchedArtwork?.Poster is { Length: > 0 } poster)
            {
                artworkName = "tmdb-poster.jpg";
                await File.WriteAllBytesAsync(Path.Combine(stage, artworkName), poster, ct);
            }
            else if (sourceArtwork)
            {
                var thumbnail = Directory.EnumerateFiles(stage, "video.*").FirstOrDefault(path =>
                    Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp");
                if (thumbnail is not null) artworkName = Path.GetFileName(thumbnail);
            }
            if (matchedArtwork?.Backdrop is { Length: > 0 } backdrop)
            {
                backdropName = "tmdb-backdrop.jpg";
                await File.WriteAllBytesAsync(Path.Combine(stage, backdropName), backdrop, ct);
            }
            ct.ThrowIfCancellationRequested();
            var movie = new Movie(0, title, description, null, null, year, runtime, Personal: new PersonalMedia(
                Path.Combine(destination, file.Name), null, Guid.Empty, Length: file.Length,
                Modified: file.LastWriteTimeUtc.Ticks, Artwork: artworkName is null ? null : Path.Combine(destination, artworkName),
                BackgroundArtwork: backdropName is null ? null : Path.Combine(destination, backdropName)));
            var entry = new Entry(movie, link.AbsoluteUri);
            Directory.CreateDirectory(index);
            await File.WriteAllTextAsync(manifest + ".tmp", JsonSerializer.Serialize(entry), ct);
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
            moved = true;
            File.Move(manifest + ".tmp", manifest);
            committed = true;
            return entry;
        }
        finally
        {
            if (!committed)
            {
                try
                {
                    if (jobId is null) DeleteFolder(moved ? destination : stage);
                    else if (moved) Directory.Move(destination, stage);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                try { File.Delete(manifest + ".tmp"); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static void DiscardPartial(string folder, Guid id) =>
        DeleteFolder(Path.Combine(folder, $".nightframe-{id:N}.partial"));

    private static void DeleteFolder(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    internal static IEnumerable<Entry> Library(string index)
    {
        if (!Directory.Exists(index)) yield break;
        foreach (var file in new DirectoryInfo(index).EnumerateFiles("*.json").OrderByDescending(file => file.LastWriteTimeUtc))
        {
            Entry? entry = null;
            try { entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(file.FullName)); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            if (entry?.Movie?.Personal?.File is string path && File.Exists(path)) yield return entry;
        }
    }
}
