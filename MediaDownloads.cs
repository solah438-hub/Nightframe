using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nightframe;

internal static class MediaDownloads
{
    internal sealed record Source(string? Title, string? Description, double? Duration, Format[]? Formats);
    internal sealed record Format(
        [property: JsonPropertyName("format_id")] string Id,
        string? Ext, string? Vcodec, string? Acodec, int? Width, int? Height, double? Fps,
        double? Filesize, [property: JsonPropertyName("filesize_approx")] double? EstimatedSize,
        [property: JsonPropertyName("has_drm")] bool? Protected);
    internal sealed record Quality(string Selector, string Container, string Label);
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
        var result = await MediaTools.RunAsync(tool,
            ["--ignore-config", "--encoding", "utf-8", "--no-playlist", "--no-warnings", "--socket-timeout", "15",
             "--skip-download", "--dump-single-json", "--", url.AbsoluteUri], ct);
        var source = JsonSerializer.Deserialize<Source>(result.Output, ExtractorJson);
        return source is { Formats.Length: > 0 } ? source :
            throw new InvalidDataException("That link did not return a single downloadable video.");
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
        string? artwork, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(folder, $".nightframe-{id}.partial");
        var destination = Path.Combine(folder, $"Nightframe-{id}");
        var manifest = Path.Combine(index, id + ".json");
        Directory.CreateDirectory(stage);
        var committed = false;
        var moved = false;
        try
        {
            var arguments = new List<string> { "--ignore-config", "--encoding", "utf-8", "--no-playlist", "--no-warnings",
                "--socket-timeout", "20", "--no-progress", "--format", quality.Selector,
                "--paths", stage, "--output", "video.%(ext)s", "--print", "after_move:filepath" };
            if (ffmpeg is not null)
                arguments.AddRange(["--ffmpeg-location", ffmpeg, "--merge-output-format", quality.Container]);
            arguments.AddRange(["--", link.AbsoluteUri]);
            var result = await MediaTools.RunAsync(tool, arguments, ct);
            var path = result.Output.Trim();
            if (!Path.IsPathFullyQualified(path))
                throw new InvalidDataException("The downloader did not report a finished file.");
            var file = new FileInfo(Path.GetFullPath(path));
            if (!string.Equals(file.DirectoryName, stage, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(file.Name, $"video.{quality.Container}", StringComparison.OrdinalIgnoreCase) ||
                !file.Exists || file.Length == 0)
                throw new InvalidDataException("The downloader did not produce the selected video file.");

            string? artworkName = null;
            if (artwork is not null)
            {
                artworkName = "artwork" + Path.GetExtension(artwork);
                File.Copy(artwork, Path.Combine(stage, artworkName));
            }
            ct.ThrowIfCancellationRequested();
            var movie = new Movie(0, title, description, null, null, year, runtime, Personal: new PersonalMedia(
                Path.Combine(destination, file.Name), null, Guid.Empty, Length: file.Length,
                Modified: file.LastWriteTimeUtc.Ticks, Artwork: artworkName is null ? null : Path.Combine(destination, artworkName)));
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
                var partial = moved ? destination : stage;
                try { if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                try { File.Delete(manifest + ".tmp"); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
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
