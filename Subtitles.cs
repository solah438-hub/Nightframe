using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Nightframe;

internal sealed record SubtitleCue(double Start, double End, string Text);

internal static partial class Subtitles
{
    [GeneratedRegex(@"^\s*(?<start>(?:\d+:)?[0-5]\d:[0-5]\d[.,]\d{3})\s*-->\s*(?<end>(?:\d+:)?[0-5]\d:[0-5]\d[.,]\d{3})(?:\s|$)")]
    private static partial Regex CueTiming();

    public static SubtitleCue[] Parse(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimStart('\uFEFF');
        var cues = new List<SubtitleCue>();
        foreach (var block in Regex.Split(normalized, @"\n[ \t]*\n"))
        {
            var lines = block.Split('\n');
            if (lines.Length < 2 || lines[0].Trim() is "STYLE" or "REGION" or "NOTE" ||
                lines[0].StartsWith("NOTE ", StringComparison.Ordinal) ||
                lines[0].StartsWith("WEBVTT", StringComparison.Ordinal)) continue;
            var timing = CueTiming().Match(lines[0]);
            var timingLine = 0;
            if (!timing.Success) { timing = CueTiming().Match(lines[1]); timingLine = 1; }
            if (!timing.Success || !TryTime(timing.Groups["start"].Value, out var start) ||
                !TryTime(timing.Groups["end"].Value, out var end) || end <= start) continue;
            var payload = WebUtility.HtmlDecode(Regex.Replace(string.Join("\n", lines.Skip(timingLine + 1)), "<[^>]*>", "")).Trim();
            if (payload.Length is > 0 and <= 3000) cues.Add(new SubtitleCue(start, end, payload));
        }
        return cues.OrderBy(cue => cue.Start).ToArray();
    }

    public static string CaptionAt(IEnumerable<SubtitleCue> cues, double position, double delay) =>
        string.Join("\n", cues.TakeWhile(cue => cue.Start <= position - delay)
            .Where(cue => position - delay < cue.End).Take(4).Select(cue => cue.Text));

    private static bool TryTime(string value, out double seconds)
    {
        var clock = value.Replace(',', '.').Split(':');
        seconds = 0;
        if (clock.Length is < 2 or > 3) return false;
        foreach (var field in clock)
        {
            if (!double.TryParse(field, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var part)) return false;
            seconds = seconds * 60 + part;
        }
        return double.IsFinite(seconds);
    }
}
