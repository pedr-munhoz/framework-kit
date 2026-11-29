using System.Text;
using System.Text.RegularExpressions;

namespace FrameworkKit.Review.Routing;

/// <summary>
/// Path globs as used in policy files. Paths are repository-relative with '/' separators.
/// <list type="bullet">
/// <item><c>*</c> matches any characters within one path segment;</item>
/// <item><c>?</c> matches one character within a segment;</item>
/// <item><c>**</c> as a whole segment matches zero or more segments (<c>a/**</c> matches everything below <c>a/</c>);</item>
/// <item>matching is case-sensitive, like git on Linux.</item>
/// </list>
/// </summary>
public sealed class Glob
{
    private readonly Regex _regex;
    public string Pattern { get; }

    public Glob(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) throw new ArgumentException("empty glob", nameof(pattern));
        Pattern = pattern.Trim().TrimStart('/');
        _regex = new Regex(ToRegex(Pattern), RegexOptions.CultureInvariant);
    }

    public bool IsMatch(string path) => _regex.IsMatch(path.Replace('\\', '/').TrimStart('/'));

    internal static string ToRegex(string pattern)
    {
        var segments = pattern.Split('/');
        var sb = new StringBuilder("^");
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            var last = i == segments.Length - 1;
            if (seg == "**")
            {
                sb.Append(last ? ".+" : "(?:[^/]+/)*");
                continue;
            }

            foreach (var ch in seg)
            {
                sb.Append(ch switch
                {
                    '*' => "[^/]*",
                    '?' => "[^/]",
                    _ => Regex.Escape(ch.ToString()),
                });
            }
            if (!last) sb.Append('/');
        }
        return sb.Append('$').ToString();
    }

    public override string ToString() => Pattern;
}
