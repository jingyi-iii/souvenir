using System.Text.RegularExpressions;

namespace Souvenir.Services;

public sealed class LyricLine
{
    public TimeSpan Time { get; init; }

    public string Text { get; init; } = "";
}

public static class LrcParser
{
    private static readonly Regex TimeTag = new(
        @"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]",
        RegexOptions.Compiled);

    private static readonly Regex MetaTag = new(
        @"^\[(ar|ti|al|by|offset|re|ve|length|kana):(.*)\]$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex WordTag = new(
        @"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>",
        RegexOptions.Compiled);

    public static List<LyricLine> Parse(string? text, out bool timed)
    {
        timed = false;
        var result = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int offsetMs = 0;

        foreach (var raw in rawLines)
        {
            var match = MetaTag.Match(raw.Trim());
            if (match.Success && match.Groups[1].Value.Equals("offset", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(match.Groups[2].Value.Trim(), out offsetMs);
            }
        }

        var offset = TimeSpan.FromMilliseconds(offsetMs);

        foreach (var raw in rawLines)
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (MetaTag.IsMatch(line)) continue;

            var tags = TimeTag.Matches(line);
            if (tags.Count == 0)
            {
                result.Add(new LyricLine { Time = TimeSpan.MinValue, Text = WordTag.Replace(line, "") });
                continue;
            }

            string content = WordTag.Replace(line, "").Trim();
            content = TimeTag.Replace(content, "").Trim();

            foreach (Match tag in tags)
            {
                int minutes = int.Parse(tag.Groups[1].Value);
                int seconds = int.Parse(tag.Groups[2].Value);
                int fraction = 0;
                var fractionGroup = tag.Groups[3];

                if (fractionGroup.Success)
                {
                    fraction = int.Parse(fractionGroup.Value);
                    if (fractionGroup.Value.Length == 2) fraction *= 10;
                    else if (fractionGroup.Value.Length == 1) fraction *= 100;
                }

                var time = TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds) + TimeSpan.FromMilliseconds(fraction) + offset;
                if (time < TimeSpan.Zero) time = TimeSpan.Zero;

                result.Add(new LyricLine { Time = time, Text = content });
            }
        }

        bool anyTimed = result.Any(l => l.Time != TimeSpan.MinValue);
        timed = anyTimed;

        if (anyTimed)
        {
            result = result.Where(l => l.Time != TimeSpan.MinValue).OrderBy(l => l.Time).ToList();
        }
        else
        {
            result = result.Select(l => new LyricLine { Time = TimeSpan.Zero, Text = l.Text }).ToList();
        }

        return result.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToList();
    }
}
