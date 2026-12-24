namespace FrameworkKit.Review.Output;

public enum Severity { Blocking, Advisory }

public enum Verdict { Pass, Block }

/// <summary>Ok: the review reached a verdict. Errored: it did not (service unavailable, unusable output). Never conflated.</summary>
public enum ReviewStatus { Ok, Errored }

public sealed record Finding(
    string Rule,
    Severity Severity,
    string? File,
    int? Line,
    string? Evidence,
    string RawJson);

public sealed record ReviewResult(
    ReviewStatus Status,
    Verdict? Verdict,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<string> NotReviewable,
    IReadOnlyList<string> Warnings,
    string? Error,
    int InputTokens,
    int OutputTokens,
    int Attempts,
    string? RawResponse,
    bool Unusable = false)
{
    public static ReviewResult Errored(string error, int attempts, int inTok = 0, int outTok = 0, string? raw = null) =>
        new(ReviewStatus.Errored, null, [], [], [], error, inTok, outTok, attempts, raw);

    /// <summary>The gate's own verdict: computed from findings, never taken from the model's "verdict" field.</summary>
    public static Verdict ComputeVerdict(IReadOnlyList<Finding> findings, IReadOnlyList<string> notReviewable) =>
        notReviewable.Count > 0 || findings.Any(f => f.Severity == Severity.Blocking) ? Output.Verdict.Block : Output.Verdict.Pass;
}
