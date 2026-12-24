using System.Globalization;
using System.Text;
using System.Text.Json;
using FrameworkKit.Review.Model;

namespace FrameworkKit.Review.Calibration;

public enum Comparison { Regression, Improvement, Unchanged, Incomplete, NewCasePasses, KnownGap, Baseline }

public enum Outcome { Ok, Regressed, Errored }

public sealed record ConfigSummary(string Label, string Model, IReadOnlyDictionary<string, string> Prompts);

public sealed record CaseReport(
    string Id,
    string Prompt,
    string Reason,
    Comparison Comparison,
    string? ReferenceStatus,
    string? ReferenceSource,
    string CandidateStatus,
    IReadOnlyList<RunReport> CandidateRuns,
    IReadOnlyList<RunReport> ReferenceRuns,
    string? BaselineStatus = null);

public sealed record RunReport(string Status, IReadOnlyList<string> Matched, IReadOnlyList<string> Missed,
    IReadOnlyList<string> Noise, string? Error);

public sealed record CalibrationReport(
    int SchemaVersion,
    string Harness,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<ConfigSummary> Configurations,
    IReadOnlyList<CaseReport> Cases,
    IReadOnlyList<string> RemovedCases,
    IReadOnlyList<string> Warnings,
    int ReferenceNoise,
    int CandidateNoise,
    long InputTokens,
    long OutputTokens,
    Outcome Outcome)
{
    public int ExitCode => Outcome switch { Outcome.Ok => 0, Outcome.Regressed => 1, _ => 2 };

    public static CalibrationReport Build(
        IReadOnlyList<CaseRun> runs,
        CalibrationPlan plan,
        ReviewConfiguration candidate,
        ReviewConfiguration? current,
        CalibrationReport? previous,
        DateTimeOffset now)
    {
        // What the next run is measured against: a case that has passed stays expected to pass, whatever
        // the weeks in between reported.
        var previousStatuses = previous?.Cases.ToDictionary(c => c.Id, c => c.BaselineStatus ?? c.CandidateStatus, StringComparer.Ordinal);
        var cases = new List<CaseReport>();
        var warnings = new List<string>();

        foreach (var run in runs.OrderBy(r => r.Planned.Case.Id, StringComparer.Ordinal))
        {
            var spec = run.Planned.Case;
            var candidateStatus = run.Candidate.Status;
            string? refStatus = null;
            string? refSource = null;

            if (run.Current is not null)
            {
                refStatus = Name(run.Current.Status);
                refSource = "current configuration";
            }
            else if (previousStatuses is not null && previousStatuses.TryGetValue(spec.Id, out var prev) && prev != Name(CaseStatus.Errored))
            {
                refStatus = prev;
                refSource = "previous report";
            }

            var comparison = Compare(refStatus, candidateStatus, run.Planned, previous is null && current is null);
            cases.Add(new CaseReport(
                spec.Id, spec.Prompt, run.Planned.Reason, comparison, refStatus, refSource, Name(candidateStatus),
                run.Candidate.Runs.Select(ToRunReport).ToList(),
                run.Current?.Runs.Select(ToRunReport).ToList() ?? [],
                Baseline(refStatus, candidateStatus)));
        }

        var refNoise = runs.Where(r => r.Current is not null).Sum(r => r.Current!.NoiseCount);
        var candNoiseCompared = runs.Where(r => r.Current is not null).Sum(r => r.Candidate.NoiseCount);
        if (candNoiseCompared > refNoise)
            warnings.Add($"candidate produced more noise than current on compared cases ({candNoiseCompared} vs {refNoise}); justify in the PR");

        warnings.AddRange(plan.Warnings);
        foreach (var removed in plan.RemovedCaseIds)
            warnings.Add($"case {removed} exists in current but not in candidate: removing a case loosens the gate (needs an Outcome B citation)");

        foreach (var w in runs.SelectMany(r => r.CandidateResults.Concat(r.CurrentResults)).SelectMany(r => r.Warnings).Distinct())
            warnings.Add("review output: " + w);

        var all = runs.SelectMany(r => r.CandidateResults.Concat(r.CurrentResults)).ToList();

        var outcome = cases.Any(c => c.Comparison == Comparison.Regression) ? Outcome.Regressed
            : cases.Any(c => c.Comparison == Comparison.Incomplete || c.CandidateStatus == Name(CaseStatus.Errored)) ? Outcome.Errored
            : Outcome.Ok;

        var configs = new List<ConfigSummary> { Summarize(candidate) };
        if (current is not null) configs.Insert(0, Summarize(current));

        return new CalibrationReport(
            1, CalibrationRunner.HarnessVersion, now, configs, cases, plan.RemovedCaseIds, warnings,
            refNoise, runs.Sum(r => r.Candidate.NoiseCount),
            all.Sum(r => (long)r.InputTokens), all.Sum(r => (long)r.OutputTokens),
            outcome);
    }

    private static string? Baseline(string? reference, CaseStatus candidate) =>
        candidate == CaseStatus.Pass || reference == Name(CaseStatus.Pass) ? Name(CaseStatus.Pass)
        : candidate == CaseStatus.Errored ? (reference == Name(CaseStatus.Errored) ? null : reference)
        : Name(candidate);

    internal static Comparison Compare(string? reference, CaseStatus candidate, PlannedCase planned, bool baseline)
    {
        var cand = Name(candidate);
        if (candidate == CaseStatus.Errored || reference == Name(CaseStatus.Errored)) return Comparison.Incomplete;
        if (reference is null)
        {
            if (baseline) return Comparison.Baseline;
            return candidate == CaseStatus.Pass ? Comparison.NewCasePasses : Comparison.KnownGap;
        }
        var refPass = reference == Name(CaseStatus.Pass);
        var candPass = cand == Name(CaseStatus.Pass);
        return refPass && !candPass ? Comparison.Regression
            : !refPass && candPass ? Comparison.Improvement
            : Comparison.Unchanged;
    }

    private static RunReport ToRunReport(RunScore r) => new(
        Name(r.Status),
        r.Matched.Select(e => e.ToString()).ToList(),
        r.Missed.Select(e => e.ToString()).ToList(),
        r.Noise.Select(f => $"{f.Rule} {f.File}:{f.Line?.ToString(CultureInfo.InvariantCulture) ?? "-"}").ToList(),
        r.Error);

    private static ConfigSummary Summarize(ReviewConfiguration c) => new(
        c.Label, c.Policy.Model,
        c.Prompts.ToDictionary(p => p.Key, p => $"{p.Value.Identity} ({p.Value.ContentHash[..12]})", StringComparer.Ordinal));

    internal static string Name<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    // --- persistence -------------------------------------------------------------------

    public string ToJson() => JsonSerializer.Serialize(this, JsonDefaults.Options);

    public static CalibrationReport FromJson(string json) =>
        JsonSerializer.Deserialize<CalibrationReport>(json, JsonDefaults.Options)
        ?? throw new InvalidDataException("empty calibration report");

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        var icon = Outcome switch { Outcome.Ok => "✅", Outcome.Regressed => "❌", _ => "⚠️" };
        sb.AppendLine($"## {icon} Review calibration: {Name(Outcome)}");
        sb.AppendLine();
        foreach (var c in Configurations)
        {
            sb.AppendLine($"- **{c.Label}**: model `{c.Model}`; prompts: " +
                          string.Join(", ", c.Prompts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"`{p.Value}`")));
        }
        sb.AppendLine($"- harness `{Harness}`; tokens in/out: {InputTokens:N0} / {OutputTokens:N0}; noise reference/candidate: {ReferenceNoise} / {CandidateNoise}");
        sb.AppendLine();

        if (Cases.Count == 0)
        {
            sb.AppendLine("No cases were in scope for this change.");
        }
        else
        {
            sb.AppendLine("| Case | Prompt | Reference | Candidate | Result | Why it ran |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var c in Cases)
                sb.AppendLine($"| {c.Id} | {c.Prompt} | {c.ReferenceStatus ?? "—"} | {c.CandidateStatus} | {Name(c.Comparison)} | {c.Reason} |");
        }

        var details = Cases.Where(c => c.CandidateStatus != "pass" || c.Comparison is Comparison.Regression).ToList();
        if (details.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Details");
            foreach (var c in details)
            {
                sb.AppendLine($"**{c.Id}** ({c.CandidateStatus})");
                for (var i = 0; i < c.CandidateRuns.Count; i++)
                {
                    var r = c.CandidateRuns[i];
                    var parts = new List<string> { r.Status };
                    if (r.Missed.Count > 0) parts.Add("missed: " + string.Join("; ", r.Missed));
                    if (r.Noise.Count > 0) parts.Add("noise: " + string.Join("; ", r.Noise));
                    if (r.Error is not null) parts.Add("error: " + r.Error);
                    sb.AppendLine($"- run {i + 1}: {string.Join(" — ", parts)}");
                }
            }
        }

        if (RemovedCases.Count > 0 || Warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Warnings");
            foreach (var w in Warnings) sb.AppendLine($"- {w}");
        }

        return sb.ToString();
    }
}
