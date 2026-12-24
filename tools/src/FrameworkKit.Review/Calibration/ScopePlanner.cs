namespace FrameworkKit.Review.Calibration;

public enum ScopeMode { Auto, All }

/// <param name="CompareWithCurrent">Run the current configuration too, and compare.</param>
public sealed record PlannedCase(CaseSpec Case, bool CompareWithCurrent, string Reason);

public sealed record CalibrationPlan(IReadOnlyList<PlannedCase> Cases, IReadOnlyList<string> RemovedCaseIds, IReadOnlyList<string> Warnings);

/// <summary>
/// Decides which cases run, by diffing the two checkouts rather than trusting a list of changed files:
/// <list type="bullet">
/// <item>model settings changed → every case, compared;</item>
/// <item>a prompt changed → that prompt's cases, compared;</item>
/// <item>a case is new or changed while its review behavior is unchanged → that case, candidate only
///       (it must pass, or it is reported as a known gap for the framework-change review to judge);</item>
/// <item>a case present in current but missing in candidate → reported as removed (a loosening).</item>
/// </list>
/// </summary>
public static class ScopePlanner
{
    public static CalibrationPlan Plan(
        ReviewConfiguration candidate,
        ReviewConfiguration? current,
        ScopeMode mode,
        IReadOnlySet<string>? promptFilter = null,
        IReadOnlySet<string>? caseFilter = null,
        bool comparingToPreviousReport = false)
    {
        var warnings = new List<string>();
        if (current is not null)
        {
            foreach (var (key, prompt) in candidate.Prompts)
            {
                if (current.Prompts.TryGetValue(key, out var before)
                    && before.ContentHash != prompt.ContentHash
                    && before.Version == prompt.Version)
                    warnings.Add($"prompt '{key}' changed without a version bump (still {prompt.Identity}); rule F5");
            }
        }

        var planned = new List<PlannedCase>();
        var currentCases = current?.Cases.ToDictionary(c => c.Id, StringComparer.Ordinal)
                           ?? new Dictionary<string, CaseSpec>(StringComparer.Ordinal);

        foreach (var c in candidate.Cases)
        {
            if (promptFilter is { Count: > 0 } && !promptFilter.Contains(c.Prompt)) continue;
            if (caseFilter is { Count: > 0 } && !caseFilter.Contains(c.Id)) continue;

            if (current is null)
            {
                planned.Add(new PlannedCase(c, false, comparingToPreviousReport ? "compared with previous report" : "baseline (no current configuration)"));
                continue;
            }

            var behaviorChanged = !current.Prompts.ContainsKey(c.Prompt)
                                  || current.BehaviorFingerprint(c.Prompt) != candidate.BehaviorFingerprint(c.Prompt);
            currentCases.TryGetValue(c.Id, out var before);
            var caseChanged = before is null || before.ContentHash != c.ContentHash;
            if (before is not null && caseChanged)
                warnings.Add($"case {c.Id} is changed by this PR; check that its inputs and expectations are not weaker");

            if (behaviorChanged && before is not null)
                planned.Add(new PlannedCase(c, true, DescribeBehaviorChange(candidate, current, c.Prompt)));
            else if (caseChanged)
                planned.Add(new PlannedCase(c, false, before is null ? "new case" : "case changed"));
            else if (mode == ScopeMode.All)
                planned.Add(new PlannedCase(c, true, "full run requested"));
        }

        var removed = current is null
            ? []
            : currentCases.Keys.Where(id => candidate.Cases.All(c => c.Id != id)).Order(StringComparer.Ordinal).ToList();

        return new CalibrationPlan(planned, removed, warnings);
    }

    private static string DescribeBehaviorChange(ReviewConfiguration candidate, ReviewConfiguration current, string prompt)
    {
        if (current.Policy.ModelFingerprint() != candidate.Policy.ModelFingerprint())
            return $"model settings changed ({current.Policy.Model} → {candidate.Policy.Model})";
        return $"prompt '{prompt}' changed ({current.Prompts[prompt].Identity} → {candidate.Prompts[prompt].Identity})";
    }
}
