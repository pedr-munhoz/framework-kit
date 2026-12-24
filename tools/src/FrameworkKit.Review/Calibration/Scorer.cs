using FrameworkKit.Review.Output;

namespace FrameworkKit.Review.Calibration;

public enum RunStatus { Pass, Fail, Errored }

public enum CaseStatus { Pass, Fail, Unstable, Errored }

public sealed record RunScore(
    RunStatus Status,
    IReadOnlyList<Expectation> Matched,
    IReadOnlyList<Expectation> Missed,
    IReadOnlyList<Finding> Noise,
    string? Error);

public sealed record CaseScore(string CaseId, CaseStatus Status, IReadOnlyList<RunScore> Runs)
{
    public int NoiseCount => Runs.Sum(r => r.Noise.Count);
}

/// <summary>
/// Pure, deterministic scoring. Part of the gate: a bug here silently loosens the review, so every
/// behavior below is pinned by tests.
/// </summary>
public static class Scorer
{
    public static RunScore ScoreRun(CaseSpec spec, ReviewResult result)
    {
        if (result.Status == ReviewStatus.Errored)
            return new RunScore(RunStatus.Errored, [], [], [], result.Error);

        var blocking = result.Findings.Where(f => f.Severity == Severity.Blocking).ToList();
        // Blocking findings first, so that noise indexes below are those of the blocking list.
        var candidates = blocking.Concat(result.Findings.Where(f => f.Severity != Severity.Blocking)).ToList();
        var assignment = MaximumMatching(spec.MustFind, candidates);

        var matched = new List<Expectation>();
        var missed = new List<Expectation>();
        for (var i = 0; i < spec.MustFind.Count; i++)
            (assignment[i] >= 0 ? matched : missed).Add(spec.MustFind[i]);

        var used = assignment.Where(a => a >= 0).ToHashSet();
        var noise = blocking
            .Where((f, idx) => !used.Contains(idx) && (spec.MustNotBlock || !spec.ToleratedRules.Contains(f.Rule)))
            .ToList();

        var passed = missed.Count == 0 && (!spec.MustNotBlock || result.Verdict == Verdict.Pass);
        return new RunScore(passed ? RunStatus.Pass : RunStatus.Fail, matched, missed, noise, null);
    }

    public static CaseScore ScoreCase(CaseSpec spec, IReadOnlyList<ReviewResult> runs)
    {
        if (runs.Count == 0) throw new ArgumentException("a case needs at least one run", nameof(runs));
        var scores = runs.Select(r => ScoreRun(spec, r)).ToList();
        return new CaseScore(spec.Id, Aggregate(scores), scores);
    }

    /// <summary>Any errored run makes the case errored: an incomplete measurement is never a pass or a fail.</summary>
    public static CaseStatus Aggregate(IReadOnlyList<RunScore> runs)
    {
        if (runs.Any(r => r.Status == RunStatus.Errored)) return CaseStatus.Errored;
        var passes = runs.Count(r => r.Status == RunStatus.Pass);
        return passes == runs.Count ? CaseStatus.Pass : passes == 0 ? CaseStatus.Fail : CaseStatus.Unstable;
    }

    public static bool Satisfies(Finding f, Expectation e) =>
        (e.AnySeverity || f.Severity == Severity.Blocking)
        && f.Rule == e.Rule
        && PathMatching.Matches(f.File, e.File)
        && e.AcceptsLine(f.Line);

    /// <summary>
    /// Assigns each expectation a distinct finding (bipartite maximum matching by augmenting paths), so one
    /// finding can never satisfy two expectations and a greedy choice cannot strand a satisfiable one.
    /// Returns, per expectation, the index of its finding or -1.
    /// </summary>
    internal static int[] MaximumMatching(IReadOnlyList<Expectation> expectations, IReadOnlyList<Finding> findings)
    {
        var expToFinding = Enumerable.Repeat(-1, expectations.Count).ToArray();
        var findingToExp = Enumerable.Repeat(-1, findings.Count).ToArray();

        for (var e = 0; e < expectations.Count; e++)
            TryAugment(e, new bool[findings.Count]);

        return expToFinding;

        bool TryAugment(int e, bool[] visited)
        {
            for (var f = 0; f < findings.Count; f++)
            {
                if (visited[f] || !Satisfies(findings[f], expectations[e])) continue;
                visited[f] = true;
                if (findingToExp[f] < 0 || TryAugment(findingToExp[f], visited))
                {
                    expToFinding[e] = f;
                    findingToExp[f] = e;
                    return true;
                }
            }
            return false;
        }
    }
}
