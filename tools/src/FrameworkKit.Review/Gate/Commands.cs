using System.Text.RegularExpressions;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Gate;

public sealed record OverrideCommand(string Fingerprint, string Justification, string By, DateTimeOffset At, string Url);

public sealed record DeferCommand(string Justification, string By, DateTimeOffset At, string Url);

public sealed record CommandScan(
    IReadOnlyList<OverrideCommand> Overrides,
    IReadOnlyList<DeferCommand> Defers,
    IReadOnlyList<string> Rejected);

/// <summary>
/// Reads /override and /defer commands from PR comments. Only the configured developer's comments count;
/// commands from anyone else are listed as rejected so the attempt is visible.
/// </summary>
public static partial class Commands
{
    private const int MaxNotesPerComment = 5;

    public static CommandScan Scan(IEnumerable<IssueComment> comments, GateSettings gate)
    {
        var overrides = new List<OverrideCommand>();
        var defers = new List<DeferCommand>();
        var rejected = new List<string>();

        foreach (var c in comments.OrderBy(c => c.CreatedAt))
        {
            var before = rejected.Count;
            foreach (var rawLine in c.Body.Split('\n'))
            {
                var line = rawLine.Trim();
                var isDeveloper = !string.IsNullOrEmpty(gate.DeveloperLogin)
                                  && string.Equals(c.AuthorLogin, gate.DeveloperLogin, StringComparison.OrdinalIgnoreCase);

                if (c.Edited && (line.StartsWith("/override", StringComparison.Ordinal) || line.StartsWith("/defer", StringComparison.Ordinal)))
                {
                    rejected.Add($"command in an edited comment ignored: \"{Clip(line)}\" ({c.Url}); post a new comment");
                }
                else if (OverrideRegex().Match(line) is { Success: true } o)
                {
                    var why = o.Groups["why"].Value.Trim();
                    if (!isDeveloper)
                        rejected.Add($"/override by @{c.AuthorLogin} ignored: only @{gate.DeveloperLogin} can override ({c.Url})");
                    else if (why.Length < gate.MinJustificationChars)
                        rejected.Add($"/override {o.Groups["fp"].Value} ignored: justification shorter than {gate.MinJustificationChars} characters ({c.Url})");
                    else
                        overrides.Add(new OverrideCommand(o.Groups["fp"].Value.ToLowerInvariant(), why, c.AuthorLogin, c.CreatedAt, c.Url));
                }
                else if (DeferRegex().Match(line) is { Success: true } d)
                {
                    var why = d.Groups["why"].Value.Trim();
                    if (!isDeveloper)
                        rejected.Add($"/defer by @{c.AuthorLogin} ignored: only @{gate.DeveloperLogin} can defer ({c.Url})");
                    else if (why.Length < gate.MinJustificationChars)
                        rejected.Add($"/defer ignored: justification shorter than {gate.MinJustificationChars} characters ({c.Url})");
                    else
                        defers.Add(new DeferCommand(why, c.AuthorLogin, c.CreatedAt, c.Url));
                }
                else if (line.StartsWith("/override", StringComparison.Ordinal) || line.StartsWith("/defer", StringComparison.Ordinal))
                {
                    rejected.Add($"malformed command ignored: \"{Clip(line)}\" ({c.Url}); expected \"/override <12-hex fingerprint> <justification>\" or \"/defer <justification>\"");
                }
            }

            // One comment with many rejected lines must not crowd out the rest of the report.
            if (rejected.Count - before > MaxNotesPerComment)
            {
                var dropped = rejected.Count - before - MaxNotesPerComment;
                rejected.RemoveRange(before + MaxNotesPerComment, dropped);
                rejected.Add($"{dropped} more ignored lines in {c.Url}");
            }
        }

        return new CommandScan(overrides, defers, rejected);
    }

    private static string Clip(string s) => s.Length <= 80 ? s : s[..80] + "…";

    [GeneratedRegex(@"^/override\s+(?<fp>[0-9a-fA-F]{12})\s+(?<why>.+)$")]
    private static partial Regex OverrideRegex();

    [GeneratedRegex(@"^/defer\s+(?<why>.+)$")]
    private static partial Regex DeferRegex();
}
