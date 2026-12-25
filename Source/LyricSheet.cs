using System.Text.RegularExpressions;

namespace Nightwave;

internal sealed record LyricRun(string Text,int Style);
internal sealed record LyricLine(bool Section,LyricRun[] Runs);

// Share the same limited styling vocabulary on WPF and the web. Only recognised,
// attribute-free tags are formatting. The rest remains plain, selectable text.
internal static class LyricSheet
{
    internal const int Bold=1, Italic=2, Underline=4, Strike=8, Mark=16, Small=32;
    static readonly Regex Tags = new(@"<(/?)(b|strong|i|em|u|ins|s|strike|del|mark|small)>|<br\s*/?>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static string Plain(string text) => Tags.Replace(text,m=>m.Groups[2].Success ? "" : "\n");

    internal static LyricLine[] Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var lines = new List<LyricLine>();
        var runs = new List<LyricRun>();
        var open = new Dictionary<int,int>();
        int style=0;
        void EndLine()
        {
            if (runs.Count==0) return;
            lines.Add(new(false,runs.ToArray()));
            runs.Clear();
        }
        foreach (var line in text.Split('\n',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                lines.Add(new(true,[new(line[1..^1],0)]));
                open.Clear();
                style=0;
                continue;
            }
            int start=0;
            foreach (Match m in Tags.Matches(line))
            {
                if (m.Index>start) runs.Add(new(line[start..m.Index],style));
                start=m.Index+m.Length;
                if (!m.Groups[2].Success) { EndLine(); continue; }
                int bit=m.Groups[2].Value.ToLowerInvariant() switch
                {
                    "b" or "strong" => Bold,
                    "i" or "em" => Italic,
                    "u" or "ins" => Underline,
                    "mark" => Mark,
                    "small" => Small,
                    _ => Strike
                };
                open[bit]=Math.Max(0,open.GetValueOrDefault(bit)+(m.Groups[1].Length>0 ? -1 : 1));
                style=open[bit]>0 ? style|bit : style&~bit;
            }
            if (start<line.Length) runs.Add(new(line[start..],style));
            EndLine();
        }
        return lines.ToArray();
    }
}
