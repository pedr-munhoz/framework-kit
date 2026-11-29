using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Prompts;

namespace FrameworkKit.Review.Calibration;

/// <summary>
/// Everything that determines how a review behaves, read from one checkout: the policy, the prompts,
/// and the calibration cases. "current" is the PR's base checkout; "candidate" is the PR head.
/// </summary>
public sealed record ReviewConfiguration(
    string Label,
    string Root,
    ReviewPolicy Policy,
    IReadOnlyDictionary<string, PromptFile> Prompts,
    IReadOnlyList<CaseSpec> Cases)
{
    public static ReviewConfiguration Load(string label, string root)
    {
        var policy = ReviewPolicy.Load(root);
        var prompts = policy.Prompts.Values.ToDictionary(p => p.Key, p => PromptFile.Load(root, p), StringComparer.Ordinal);
        var cases = CaseSpec.LoadAll(root);

        foreach (var c in cases)
            if (!prompts.ContainsKey(c.Prompt))
                throw new PolicyException($"case {c.Id} targets prompt '{c.Prompt}', which review.yaml does not define");

        return new ReviewConfiguration(label, Path.GetFullPath(root), policy, prompts, cases);
    }

    /// <summary>Identity of the review behavior for one prompt: model settings plus the prompt's exact text.</summary>
    public string BehaviorFingerprint(string promptKey) =>
        Hashing.Sha256($"{Policy.ModelFingerprint()}|{Prompts[promptKey].ContentHash}");
}
