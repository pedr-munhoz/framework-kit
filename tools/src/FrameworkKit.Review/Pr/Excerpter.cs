using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FrameworkKit.Review.Inputs;

namespace FrameworkKit.Review.Pr;

/// <summary>
/// Shortens a large file to windows around its changed lines. Every excerpt is marked so the reviewer
/// knows content is missing and can report "need to see more" instead of guessing.
/// </summary>
public static partial class Excerpter
{
    public static string Apply(string content, IReadOnlyList<(int Start, int Count)> changedRanges, int maxChars, int contextLines)
    {
        if (content.Length <= maxChars) return content;

        var lines = content.Split('\n');
        var total = lines.Length;

        // Windows around each changed range, merged when they touch.
        var windows = changedRanges
            .Select(r => (From: Math.Max(1, r.Start - contextLines), To: Math.Min(total, r.Start + Math.Max(r.Count, 1) - 1 + contextLines)))
            .OrderBy(w => w.From)
            .Aggregate(new List<(int From, int To)>(), (acc, w) =>
            {
                if (acc.Count > 0 && w.From <= acc[^1].To + 1)
                    acc[^1] = (acc[^1].From, Math.Max(acc[^1].To, w.To));
                else
                    acc.Add(w);
                return acc;
            });

        if (windows.Count == 0)
            windows.Add((1, Math.Min(total, contextLines * 2)));

        var sb = new StringBuilder();
        foreach (var (from, to) in windows)
        {
            sb.Append(CultureInfo.InvariantCulture, $"[EXCERPT: lines {from}-{to} of {total}]\n");
            for (var i = from; i <= to; i++) sb.Append(LineNumbers.Line(i, lines[i - 1])).Append('\n');
            sb.Append("[END EXCERPT]\n");
        }

        var text = sb.ToString();
        if (text.Length > maxChars)
            text = text[..maxChars] + $"\n[TRUNCATED: excerpt still exceeded {maxChars} characters]\n";
        return text;
    }

    /// <summary>Changed line ranges on the new (or old) side, from a unified diff of a single file.</summary>
    public static IReadOnlyList<(int Start, int Count)> HunkRanges(string fileDiff, bool newSide)
    {
        return HunkRegex().Matches(fileDiff).Select(m =>
        {
            var start = int.Parse(m.Groups[newSide ? "ns" : "os"].Value, CultureInfo.InvariantCulture);
            var countGroup = m.Groups[newSide ? "nc" : "oc"];
            var count = countGroup.Success ? int.Parse(countGroup.Value, CultureInfo.InvariantCulture) : 1;
            return (start, count);
        }).ToList();
    }

    [GeneratedRegex(@"^@@ -(?<os>\d+)(?:,(?<oc>\d+))? \+(?<ns>\d+)(?:,(?<nc>\d+))? @@", RegexOptions.Multiline)]
    private static partial Regex HunkRegex();
}
