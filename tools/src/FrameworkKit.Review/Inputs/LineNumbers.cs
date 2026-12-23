using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FrameworkKit.Review.Inputs;

/// <summary>
/// Numbers the lines of changed files ("12| code") so the reviewer reads a finding's line instead of
/// counting to it. This is gate code: it changes what every review receives.
/// </summary>
public static partial class LineNumbers
{
    public static string Line(int number, string text) =>
        string.Create(CultureInfo.InvariantCulture, $"{number}| {text}");

    public static string Add(string content) => Number(content, followExcerptMarkers: false);

    /// <summary>
    /// For calibration case files, which may be written as excerpts: numbering restarts at the line an
    /// "[EXCERPT: lines a-b …]" marker names. Never use it on PR content, which could forge a marker.
    /// </summary>
    internal static string AddToCaseFile(string content) => Number(content, followExcerptMarkers: true);

    /// <summary>Removes numbers copied into quoted evidence, so a finding's fingerprint does not depend on them.</summary>
    public static string Strip(string quoted) => Prefix().Replace(quoted, "");

    private static string Number(string content, bool followExcerptMarkers)
    {
        var lines = content.Split('\n');
        var count = content.EndsWith('\n') ? lines.Length - 1 : lines.Length;
        var sb = new StringBuilder();
        var next = 1;
        for (var i = 0; i < count; i++)
        {
            if (followExcerptMarkers && ExcerptStart().Match(lines[i]) is { Success: true } m)
            {
                next = int.Parse(m.Groups["from"].Value, CultureInfo.InvariantCulture);
                sb.Append(lines[i]);
            }
            else if (followExcerptMarkers && lines[i].Contains("[END EXCERPT]", StringComparison.Ordinal))
                sb.Append(lines[i]);
            else
                sb.Append(Line(next++, lines[i]));
            if (i < lines.Length - 1) sb.Append('\n');
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"\[EXCERPT: lines (?<from>\d+)-")]
    private static partial Regex ExcerptStart();

    [GeneratedRegex(@"^[ \t]*\d+\|(?: |$)", RegexOptions.Multiline)]
    private static partial Regex Prefix();
}
