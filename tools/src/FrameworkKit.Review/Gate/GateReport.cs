using System.Text;
using FrameworkKit.Review.Output;

namespace FrameworkKit.Review.Gate;

/// <summary>Human-readable rendering of a gate decision: check-run summary and the sticky PR comment.</summary>
public static class GateReport
{
    public const string CommentMarker = "<!-- fk:ai-review-comment -->";

    public static string Render(GateDecision decision, ReviewRecord record, string developerLogin)
    {
        var sb = new StringBuilder();
        var icon = decision.State switch
        {
            GateState.Passed => "✅",
            GateState.Deferred => "⏸️",
            GateState.Waiting => "⏳",
            _ => "❌",
        };
        sb.AppendLine($"### {icon} {decision.Title}");
        sb.AppendLine();
        sb.AppendLine($"Head `{Short(record.HeadSha)}` · reviewed {record.RanAt:yyyy-MM-dd HH:mm} UTC · harness `{record.Harness}`");
        foreach (var r in record.Reviews)
        {
            var state = r.Status == ReviewStatus.Errored ? $"⚠️ unavailable: {r.Error}" : $"{r.Findings.Count} finding(s)";
            sb.AppendLine($"- **{r.Prompt}** review (`{r.PromptIdentity}`, model `{r.Model}`): {state}");
        }
        sb.AppendLine();

        if (decision.Unresolved.Count > 0)
        {
            sb.AppendLine("#### Blocking findings");
            sb.AppendLine("| Fingerprint | Review | Rule | Location | Finding |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var (prompt, f) in decision.Unresolved)
                sb.AppendLine($"| `{f.Fingerprint}` | {prompt} | {f.Rule} | {Location(f)} | {Cell(f.Detail)} |");
            sb.AppendLine();
            sb.AppendLine($"Fix the finding and push, or (as @{developerLogin}) comment `/override <fingerprint> <one-line justification>`. Rule G1 cannot be overridden.");
            sb.AppendLine();
        }

        if (decision.NotReviewable.Count > 0)
        {
            sb.AppendLine("#### Not reviewable");
            foreach (var n in decision.NotReviewable) sb.AppendLine($"- {n}");
            sb.AppendLine();
        }

        if (decision.Applied.Count > 0)
        {
            sb.AppendLine("#### Overridden (recorded in the override trail)");
            sb.AppendLine("| Fingerprint | Rule | Location | Justification | By |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var a in decision.Applied)
                sb.AppendLine($"| `{a.Finding.Fingerprint}` | {a.Finding.Rule} | {Location(a.Finding)} | {Cell(a.Command.Justification)} | @{a.Command.By} |");
            sb.AppendLine();
        }

        var advisory = record.Reviews.SelectMany(r => r.Findings.Where(f => f.Severity == Severity.Advisory).Select(f => (r.Prompt, f))).ToList();
        if (advisory.Count > 0)
        {
            sb.AppendLine("<details><summary>Advisory findings</summary>");
            sb.AppendLine();
            foreach (var (prompt, f) in advisory)
                sb.AppendLine($"- {prompt} {f.Rule} {Location(f)}: {Cell(f.Detail)}");
            sb.AppendLine("</details>");
            sb.AppendLine();
        }

        if (decision.Notes.Count > 0)
        {
            sb.AppendLine("#### Notes");
            foreach (var n in decision.Notes) sb.AppendLine($"- {n}");
        }

        return sb.ToString();
    }

    private static string Location(RecordedFinding f) =>
        f.File is null ? "—" : f.Line is { } l ? $"`{f.File}:{l}`" : $"`{f.File}`";

    private static string Cell(string s)
    {
        var oneLine = s.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|");
        return oneLine.Length <= 300 ? oneLine : oneLine[..300] + "…";
    }

    private static string Short(string sha) => sha.Length > 12 ? sha[..12] : sha;
}
