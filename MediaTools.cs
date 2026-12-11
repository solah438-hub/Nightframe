using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nightframe;

internal static class MediaTools
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private const int SamplesPerSecond = 4;

    internal static string? Find(string configured, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        return paths.Where(Path.IsPathFullyQualified).Select(path => Path.Combine(path, fileName)).FirstOrDefault(File.Exists);
    }

    internal static async Task<(string Output, string Log)> RunAsync(string executable, IEnumerable<string> arguments,
        CancellationToken ct, IReadOnlyDictionary<string, string>? environment = null, Action<string>? onLine = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        if (environment is not null)
            foreach (var (name, value) in environment) info.Environment[name] = value;
        using var process = Process.Start(info) ?? throw new IOException("The media tool could not be started.");
        using var stopOnCancellation = ct.Register(StopProcess);
        var output = ReadAsync(process.StandardOutput);
        var log = ReadAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(ct);
            var result = (await output, await log);
            if (process.ExitCode != 0) throw new IOException("The media tool could not process the selected video.");
            return result;
        }

        finally
        {
            if (!process.HasExited)
            {
                StopProcess();
                try { await process.WaitForExitAsync(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }

        void StopProcess()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        async Task<string> ReadAsync(StreamReader reader)
        {
            if (onLine is null) return await reader.ReadToEndAsync(ct);
            var result = new StringBuilder();
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                onLine(line);
                result.AppendLine(line);
            }
            return result.ToString();
        }
    }

    internal static async Task AlignAsync(string synchronizer, string ffmpeg, string video, string input, string output, CancellationToken ct)
    {
        await RunAsync(synchronizer,
            [video, "-i", input, "-o", output, "--ffmpeg-path", Path.GetDirectoryName(ffmpeg)!], ct);
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
            throw new InvalidDataException("The synchronizer found no usable subtitle timing.");
    }

    internal static async Task<SkipMarker[]> AnalyzeAsync(string ffmpeg, string file, string? comparison,
        double runtime, CancellationToken ct)
    {
        var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
        var matches = new List<SkipMarker>();
        if (File.Exists(probe))
        {
            var raw = await RunAsync(probe, ["-v", "error", "-show_chapters", "-of", "json", file], ct);
            matches.AddRange(ReadChapters(raw.Output, runtime));
        }
        if (comparison is not null && !matches.Any(marker => marker.Kind == MarkerKind.Intro))
        {
            var signatures = await Task.WhenAll(AudioSignatureAsync(ffmpeg, file, ct),
                AudioSignatureAsync(ffmpeg, comparison, ct));
            if (FindRecurringIntro(signatures[0], signatures[1]) is { } intro && intro.End < runtime)
                matches.Add(intro);
        }
        if (runtime >= 300 && !matches.Any(marker => marker.Kind == MarkerKind.Credits))
        {
            var offset = Math.Max(0, runtime - 390);
            var video = await RunAsync(ffmpeg,
                ["-nostdin", "-hide_banner", "-ss", offset.ToString("0.###", Invariant), "-i", file,
                    "-vf", "scale=320:-2,blackdetect=d=0.35:pix_th=0.12:pic_th=0.985",
                    "-af", "silencedetect=n=-37dB:d=0.35", "-f", "null", "-"], ct);
            if (ReadCreditsTransition(video.Log, offset, runtime) is { } credits) matches.Add(credits);
        }
        return matches.DistinctBy(marker => marker.Kind).ToArray();
    }

    internal static SkipMarker[] ReadChapters(string source, double runtime)
    {
        using var json = JsonDocument.Parse(source);
        if (!json.RootElement.TryGetProperty("chapters", out var chapters)) return [];
        var result = new List<SkipMarker>();
        foreach (var chapter in chapters.EnumerateArray())
        {
            if (!chapter.TryGetProperty("tags", out var tags) || !tags.TryGetProperty("title", out var title) ||
                !chapter.TryGetProperty("start_time", out var begin) || !chapter.TryGetProperty("end_time", out var finish) ||
                !double.TryParse(begin.ToString(), NumberStyles.Float, Invariant, out var start) ||
                !double.TryParse(finish.ToString(), NumberStyles.Float, Invariant, out var end) ||
                !double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start + 2 || end > runtime + 1) continue;
            var label = title.GetString() ?? "";
            if (start < Math.Min(600, runtime * .4) && Regex.IsMatch(label, @"\b(intro(?:duction)?|opening|main titles?)\b", RegexOptions.IgnoreCase))
                result.Add(new SkipMarker(MarkerKind.Intro, start, Math.Min(runtime, end), MarkerSource.Local));
            else if (start > runtime * .55 && Regex.IsMatch(label, @"\b(credits?|outro)\b", RegexOptions.IgnoreCase) &&
                     !Regex.IsMatch(label, @"\b(post|after|mid)[ -]?credits?\b", RegexOptions.IgnoreCase))
                result.Add(new SkipMarker(MarkerKind.Credits, start, Math.Min(runtime, end), MarkerSource.Local));
        }
        return result.DistinctBy(marker => marker.Kind).ToArray();
    }

    internal static SkipMarker? ReadCreditsTransition(string log, double offset, double runtime)
    {
        var silence = Times(log, @"silence_start:\s*([\d.]+)");
        var transitions = Times(log, @"black_end:\s*([\d.]+)")
            .Where(time => runtime - offset - time is >= 24 and <= 230 &&
                silence.Any(quiet => quiet >= time - 3.5 && quiet <= time + .5));
        return transitions.OrderBy(time => time).Select(time =>
            new SkipMarker(MarkerKind.Credits, offset + time, runtime, MarkerSource.Local)).FirstOrDefault();
    }

    private static double[] Times(string text, string pattern) => Regex.Matches(text, pattern)
        .Select(match => double.Parse(match.Groups[1].Value, Invariant)).ToArray();

    private static async Task<double[]> AudioSignatureAsync(string ffmpeg, string file, CancellationToken ct)
    {
        var result = await RunAsync(ffmpeg, ["-nostdin", "-v", "error", "-t", "420", "-i", file, "-vn", "-ac", "1",
            "-af", "aresample=8000,asetnsamples=n=2000:p=1,astats=metadata=1:reset=1,ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-",
            "-f", "null", "-"], ct);
        return Regex.Matches(result.Output, @"RMS_level=([^\r\n]+)")
            .Select(match => double.TryParse(match.Groups[1].Value, NumberStyles.Float, Invariant, out var db) &&
                double.IsFinite(db) ? Math.Clamp(db, -75, 0) : -75).ToArray();
    }

    internal static SkipMarker? FindRecurringIntro(double[] first, double[] second)
    {
        // Compare loudness changes so differently normalized episodes can still match.
        var a = first.Zip(first.Skip(1), (left, right) => right - left).ToArray();
        var b = second.Zip(second.Skip(1), (left, right) => right - left).ToArray();
        const int window = 12 * SamplesPerSecond;
        var bestLength = 0;
        var bestStart = 0;
        for (var shift = -180 * SamplesPerSecond; shift <= 180 * SamplesPerSecond; shift++)
        {
            var low = Math.Max(0, -shift);
            var high = Math.Min(a.Length, b.Length - shift);
            var runStart = -1;
            for (var start = low; start + window <= high; start += SamplesPerSecond)
            {
                double xy = 0, xx = 0, yy = 0;
                for (var i = start; i < start + window; i++)
                {
                    var x = a[i];
                    var y = b[i + shift];
                    xy += x * y;
                    xx += x * x;
                    yy += y * y;
                }
                if (xx < 220 || yy < 220 || xy / Math.Sqrt(xx * yy) < .95)
                { runStart = -1; continue; }
                if (runStart < 0) runStart = start;
                var length = start + window - runStart;
                if (length > bestLength && length <= 160 * SamplesPerSecond)
                { bestLength = length; bestStart = runStart; }
            }
        }
        return bestLength < 18 * SamplesPerSecond ? null :
            new SkipMarker(MarkerKind.Intro, bestStart / (double)SamplesPerSecond,
                (bestStart + bestLength) / (double)SamplesPerSecond, MarkerSource.Local);
    }
}
