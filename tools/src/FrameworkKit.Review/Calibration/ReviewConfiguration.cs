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
        foreach (var folder in new[] { "policy", "prompts", "calibration" })
            EnsureNoLinks(new DirectoryInfo(Path.Combine(root, folder)));

        var policy = ReviewPolicy.Load(root);
        var prompts = policy.Prompts.Values.ToDictionary(p => p.Key, p => PromptFile.Load(root, p), StringComparer.Ordinal);
        var cases = CaseSpec.LoadAll(root);

        foreach (var c in cases)
            if (!prompts.ContainsKey(c.Prompt))
                throw new PolicyException($"case {c.Id} targets prompt '{c.Prompt}', which review.yaml does not define");

        return new ReviewConfiguration(label, Path.GetFullPath(root), policy, prompts, cases);
    }

    /// <summary>
    /// These folders come from the checkout under review and their content goes into model requests, so
    /// nothing in them may point elsewhere.
    /// </summary>
    private static void EnsureNoLinks(DirectoryInfo directory)
    {
        if (directory.LinkTarget is not null)
            throw new InvalidDataException($"symbolic links are not allowed here: {directory.FullName}");
        if (!directory.Exists) return;
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null)
                throw new InvalidDataException($"symbolic links are not allowed here: {entry.FullName}");
            if (entry is DirectoryInfo child) EnsureNoLinks(child);
        }
    }

    /// <summary>Identity of the review behavior for one prompt: model settings plus the prompt's exact text.</summary>
    public string BehaviorFingerprint(string promptKey) =>
        Hashing.Sha256($"{Policy.ModelFingerprint()}|{Prompts[promptKey].ContentHash}");
}
