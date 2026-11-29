using FrameworkKit.Review.Git;
using FrameworkKit.Review.Policy;

namespace FrameworkKit.Review.Routing;

/// <summary>
/// Decides which reviews a change gets. A file goes to every prompt whose <c>applies_to</c> matches it
/// (old or new path, so a rename out of a protected area is still seen); a file matching no prompt goes
/// to the code review. No file is ever left without a review.
/// </summary>
public static class PromptRouter
{
    public const string FallbackPrompt = "code";

    public static IReadOnlyDictionary<string, IReadOnlyList<ChangedFile>> Route(
        IReadOnlyList<ChangedFile> files, ReviewPolicy policy)
    {
        if (!policy.Prompts.ContainsKey(FallbackPrompt))
            throw new PolicyException($"review.yaml must define the '{FallbackPrompt}' prompt: it reviews files no other prompt claims");

        var globs = policy.Prompts.Values
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => (p.Key, Globs: p.AppliesTo.Select(g => new Glob(g)).ToList()))
            .ToList();

        var routed = new SortedDictionary<string, List<ChangedFile>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var matched = globs
                .Where(p => p.Globs.Any(g => g.IsMatch(file.Path) || g.IsMatch(file.OldPath)))
                .Select(p => p.Key)
                .ToList();
            if (matched.Count == 0) matched.Add(FallbackPrompt);

            foreach (var key in matched)
            {
                if (!routed.TryGetValue(key, out var list)) routed[key] = list = [];
                list.Add(file);
            }
        }

        return routed.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ChangedFile>)kv.Value, StringComparer.Ordinal);
    }
}
