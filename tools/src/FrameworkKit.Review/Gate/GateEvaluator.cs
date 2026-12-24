using FrameworkKit.Review.Output;
using FrameworkKit.Review.Policy;

namespace FrameworkKit.Review.Gate;

public enum GateState
{
    /// <summary>Every blocking finding is fixed or overridden, and every review reached a verdict.</summary>
    Passed,
    /// <summary>Unresolved blocking findings or not-reviewable inputs.</summary>
    Blocked,
    /// <summary>A review could not reach a verdict and no valid deferral applies: wait, then defer.</summary>
    Waiting,
    /// <summary>Review unavailable past the threshold, deferral label and /defer justification present.</summary>
    Deferred,
}

public sealed record AppliedOverride(RecordedFinding Finding, string Prompt, OverrideCommand Command);

public sealed record GateDecision(
    GateState State,
    string Title,
    IReadOnlyList<(string Prompt, RecordedFinding Finding)> Unresolved,
    IReadOnlyList<AppliedOverride> Applied,
    IReadOnlyList<string> NotReviewable,
    IReadOnlyList<string> Notes)
{
    public bool Passes => State is GateState.Passed or GateState.Deferred;
}

/// <summary>Pure gate logic: record + commands + labels + clock → decision. Every branch is pinned by tests.</summary>
public static class GateEvaluator
{
    public static GateDecision Evaluate(
        ReviewRecord record,
        CommandScan commands,
        IReadOnlyList<string> labels,
        GateSettings gate,
        DateTimeOffset now,
        bool allowDeferral = true)
    {
        var notes = new List<string>(commands.Rejected);
        var overrides = commands.Overrides
            .GroupBy(o => o.Fingerprint)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal); // latest justification wins

        var unresolved = new List<(string, RecordedFinding)>();
        var applied = new List<AppliedOverride>();
        var usedFingerprints = new HashSet<string>(StringComparer.Ordinal);

        // An errored review holds only findings carried over from an earlier run on this head; they still count.
        foreach (var review in record.Reviews)
        {
            foreach (var f in review.Findings.Where(f => f.Severity == Severity.Blocking))
            {
                if (!overrides.TryGetValue(f.Fingerprint, out var o))
                {
                    unresolved.Add((review.Prompt, f));
                }
                else if (gate.NonOverridableRules.Contains(f.Rule))
                {
                    unresolved.Add((review.Prompt, f));
                    usedFingerprints.Add(f.Fingerprint);
                    notes.Add($"/override {f.Fingerprint} ignored: rule {f.Rule} cannot be overridden; remove the content instead");
                }
                else
                {
                    applied.Add(new AppliedOverride(f, review.Prompt, o));
                    usedFingerprints.Add(f.Fingerprint);
                }
            }
        }

        foreach (var stale in overrides.Keys.Where(k => !usedFingerprints.Contains(k)).Order(StringComparer.Ordinal))
            notes.Add($"/override {stale} matches no blocking finding in this review (already fixed, or the finding changed)");

        var notReviewable = record.Reviews
            .Where(r => r.Status == ReviewStatus.Ok)
            .SelectMany(r => r.NotReviewable.Select(n => $"{r.Prompt}: {n}"))
            .ToList();

        if (record.AnyErrored)
        {
            var deferral = allowDeferral
                ? DeferralCheck(record, commands, labels, gate, now)
                : "This review cannot be deferred; it waits until the review service is available.";
            if (deferral is null)
            {
                notes.Add("Review deferred because the review service was unavailable. It re-runs on the merge commit as soon as the service returns; a blocking finding there is a commit-deterministic failure (broken-trunk protocol).");
                // Findings from prompts that did run still count.
                if (unresolved.Count > 0 || notReviewable.Count > 0)
                    return new GateDecision(GateState.Blocked, Title(unresolved.Count, notReviewable.Count, "some reviews deferred"), unresolved, applied, notReviewable, notes);
                return new GateDecision(GateState.Deferred, "AI review deferred (service unavailable)", unresolved, applied, notReviewable, notes);
            }
            notes.Add(deferral);
            return new GateDecision(GateState.Waiting, "AI review unavailable — waiting", unresolved, applied, notReviewable, notes);
        }

        if (unresolved.Count > 0 || notReviewable.Count > 0)
            return new GateDecision(GateState.Blocked, Title(unresolved.Count, notReviewable.Count, null), unresolved, applied, notReviewable, notes);

        return new GateDecision(GateState.Passed,
            applied.Count == 0 ? "AI review passed" : $"AI review passed ({applied.Count} override{(applied.Count == 1 ? "" : "s")})",
            unresolved, applied, notReviewable, notes);
    }

    /// <summary>Null when a deferral is valid; otherwise the reason it is not (yet).</summary>
    internal static string? DeferralCheck(ReviewRecord record, CommandScan commands, IReadOnlyList<string> labels, GateSettings gate, DateTimeOffset now)
    {
        if (record.Reviews.Any(r => r.Status == ReviewStatus.Errored && r.Unusable))
            return "The model's answer could not be read. This is not an outage and cannot be deferred: push a commit, or edit the description, to run the review again.";
        var since = record.FirstErroredAt ?? record.RanAt;
        var waited = now - since;
        if (waited < gate.DeferralThreshold)
            return $"The review service has been unavailable for {Hours(waited)} h. The policy is to wait; deferral becomes possible after {Hours(gate.DeferralThreshold)} h.";
        if (!labels.Contains(gate.DeferralLabel, StringComparer.Ordinal))
            return $"Unavailable for {Hours(waited)} h (threshold {Hours(gate.DeferralThreshold)} h). To defer, add the label \"{gate.DeferralLabel}\" and comment \"/defer <justification>\".";
        if (!commands.Defers.Any(d => d.At >= since))
            return $"The label \"{gate.DeferralLabel}\" is present, but no \"/defer <justification>\" comment from @{gate.DeveloperLogin} was posted after the outage began.";
        return null;
    }

    private static string Hours(TimeSpan t) => t.TotalHours.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private static string Title(int unresolved, int notReviewable, string? suffix)
    {
        var parts = new List<string>();
        if (unresolved > 0) parts.Add($"{unresolved} blocking finding{(unresolved == 1 ? "" : "s")}");
        if (notReviewable > 0) parts.Add("not reviewable");
        if (suffix is not null) parts.Add(suffix);
        return "AI review: " + string.Join(", ", parts);
    }
}
