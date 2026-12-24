using System.Text;
using System.Text.RegularExpressions;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Gate;

public sealed record ApprovalDecision(
    bool Approved,
    string HeadSha,
    string Title,
    IReadOnlyList<string> Notes,
    IssueComment? ApprovingComment)
{
    public string Summary
    {
        get
        {
            var sb = new StringBuilder();
            sb.AppendLine($"### {(Approved ? "✅" : "⏳")} {Title}");
            sb.AppendLine();
            if (Approved)
            {
                sb.AppendLine($"Approved by @{ApprovingComment!.AuthorLogin} for `{HeadSha}` ({ApprovingComment.Url}).");
            }
            else
            {
                sb.AppendLine($"To approve exactly this commit, comment:");
                sb.AppendLine();
                sb.AppendLine($"    /approve {HeadSha}");
                sb.AppendLine();
                sb.AppendLine("An approval names the commit it approves, so a push you have not seen can never inherit it.");
            }
            if (Notes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("#### Notes");
                foreach (var n in Notes) sb.AppendLine($"- {n}");
            }
            return sb.ToString();
        }
    }
}

/// <summary>
/// The developer sign-off (principle 8, "two sign-offs on every PR"). GitHub does not let an author approve
/// their own PR, so approval is a check run set from a comment. Rules:
/// <list type="bullet">
/// <item>only <c>gate.developer_login</c> can approve; the AI agent's identity never can;</item>
/// <item>an approval must name the head commit: <c>/approve &lt;full 40-character sha&gt;</c>; a bare <c>/approve</c>
///       or one naming an older commit does not count;</item>
/// <item>an approval in an edited comment does not count, since others with write access can edit it
///       (an edited <c>/unapprove</c> still withdraws);</item>
/// <item><c>/unapprove</c> withdraws it; the latest valid command wins;</item>
/// <item>a new push produces a new head with no approval.</item>
/// </list>
/// </summary>
public static partial class Approval
{
    public static ApprovalDecision Evaluate(IEnumerable<IssueComment> comments, string headSha, GateSettings gate)
    {
        var head = headSha.ToLowerInvariant();
        var notes = new List<string>();
        IssueComment? approving = null;

        foreach (var c in comments.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id))
        {
            foreach (var raw in c.Body.Split('\n'))
            {
                var line = raw.Trim();
                var isApprove = line.StartsWith("/approve", StringComparison.Ordinal);
                var isUnapprove = line.StartsWith("/unapprove", StringComparison.Ordinal);
                if (!isApprove && !isUnapprove) continue;

                var isDeveloper = !string.IsNullOrEmpty(gate.DeveloperLogin)
                                  && string.Equals(c.AuthorLogin, gate.DeveloperLogin, StringComparison.OrdinalIgnoreCase);
                if (!isDeveloper)
                {
                    notes.Add($"{(isApprove ? "/approve" : "/unapprove")} by @{c.AuthorLogin} ignored: only @{gate.DeveloperLogin} can approve ({c.Url})");
                    continue;
                }

                if (isUnapprove)
                {
                    if (UnapproveRegex().IsMatch(line))
                    {
                        if (approving is not null) notes.Add($"Approval withdrawn ({c.Url})");
                        approving = null;
                    }
                    else
                    {
                        notes.Add($"malformed command ignored: \"{Clip(line)}\" ({c.Url}); expected \"/unapprove\"");
                    }
                    continue;
                }

                if (c.Edited)
                {
                    notes.Add($"/approve in an edited comment ignored ({c.Url}); post a new comment");
                    continue;
                }

                var m = ApproveRegex().Match(line);
                if (!m.Success)
                {
                    notes.Add($"malformed command ignored: \"{Clip(line)}\" ({c.Url}); expected \"/approve <full 40-character commit sha>\"");
                }
                else if (!m.Groups["sha"].Success)
                {
                    notes.Add($"/approve without a commit ignored ({c.Url}): name the commit you reviewed, e.g. \"/approve {head}\"");
                }
                else if (string.Equals(head, m.Groups["sha"].Value, StringComparison.OrdinalIgnoreCase))
                {
                    approving = c;
                }
                else
                {
                    notes.Add($"/approve {m.Groups["sha"].Value} names a different commit than the current head {head}; it does not carry over ({c.Url})");
                }
            }
        }

        var title = approving is null ? "Awaiting developer approval" : "Approved by the developer";
        return new ApprovalDecision(approving is not null, headSha, title, notes, approving);
    }

    public static bool HasCommand(string body) =>
        body.Split('\n').Any(l => l.TrimStart().StartsWith("/approve", StringComparison.Ordinal)
                                  || l.TrimStart().StartsWith("/unapprove", StringComparison.Ordinal));

    private static string Clip(string s) => s.Length <= 80 ? s : s[..80] + "…";

    [GeneratedRegex(@"^/approve(?:\s+(?<sha>[0-9a-fA-F]{40}))?$")]
    private static partial Regex ApproveRegex();

    [GeneratedRegex(@"^/unapprove$")]
    private static partial Regex UnapproveRegex();
}
