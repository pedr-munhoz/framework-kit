using System.Text;
using System.Text.RegularExpressions;
using FrameworkKit.Review.Git;

namespace FrameworkKit.Review.Pr;

/// <summary>The kit a project pins: its repository ("owner/name") and a checkout with full history and tags.</summary>
public sealed record KitSource(string Repository, GitRepository? Checkout);

/// <summary>
/// When a PR moves the kit version its workflows pin, the project's diff shows only the version strings.
/// This compares the two kit versions, so the framework review can judge the code that will run. The text
/// comes from the kit repository, never from the PR.
/// </summary>
public static partial class KitChanges
{
    // What a project runs from the kit. Prompts and policy are not included: each project has its own
    // copies, which show in its own diff.
    private static readonly string[] Paths = [".github/workflows", "tools", ":(exclude)tools/tests", ":(exclude).github/workflows/ci.yml"];

    /// <summary>Null when the PR does not move a kit pin.</summary>
    public static string? Describe(GitRepository project, KitSource kit, IReadOnlyList<ChangedFile> files,
        string baseSha, string headSha, int maxChars)
    {
        var before = new SortedSet<string>(StringComparer.Ordinal);
        var after = new SortedSet<string>(StringComparer.Ordinal);
        var reposBefore = new SortedSet<string>(StringComparer.Ordinal);
        var reposAfter = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            if (f.OldPath.StartsWith(".github/", StringComparison.Ordinal) && project.Show(baseSha, f.OldPath) is { } old)
            {
                before.UnionWith(Pins(old, kit.Repository));
                reposBefore.UnionWith(Repositories(old));
            }
            if (f.Path.StartsWith(".github/", StringComparison.Ordinal) && project.Show(headSha, f.Path) is { } now)
            {
                after.UnionWith(Pins(now, kit.Repository));
                reposAfter.UnionWith(Repositories(now));
            }
        }

        var switched = reposBefore.Count == 0 ? [] : reposAfter.Except(reposBefore, StringComparer.OrdinalIgnoreCase).ToList();
        var moved = switched.Count == 0 ? "" : $"## The kit repository changes: {string.Join(", ", reposBefore)} -> {string.Join(", ", switched)}\n"
            + "[The code that will run comes from another repository. It is not compared here.]\n";

        var added = after.Except(before).ToList();
        if (added.Count == 0 || before.Count == 0) return moved.Length == 0 ? null : moved;
        var removed = before.Except(after).ToList();
        if (removed.Count == 0) removed = [.. before];

        var sb = new StringBuilder(moved);
        foreach (var from in removed)
        foreach (var to in added)
        {
            sb.Append("## ").Append(kit.Repository).Append(": ").Append(from).Append(" -> ").Append(to).Append('\n');
            var fromSha = Resolve(kit.Checkout, from);
            var toSha = Resolve(kit.Checkout, to);
            if (fromSha is null || toSha is null)
            {
                sb.Append("[These versions could not be compared: the kit checkout does not have them.]\n");
                continue;
            }

            sb.Append(from).Append(" is ").Append(fromSha).Append("; ").Append(to).Append(" is ").Append(toSha).Append(".\n");
            var diff = kit.Checkout!.DiffBetween(fromSha, toSha, Paths);
            if (diff.Length == 0) sb.Append("No changes to the CI workflows or the harness.\n");
            else if (diff.Length <= maxChars) sb.Append(diff);
            else
                sb.Append("[The diff is ").Append(diff.Length).Append(" characters, too large to include. Changed files:]\n")
                    .Append(kit.Checkout.DiffBetween(fromSha, toSha, Paths, stat: true));
        }
        return sb.ToString();
    }

    internal static IEnumerable<string> Pins(string workflow, string repository)
    {
        var uses = new Regex($@"^\s*(?:-\s*)?uses:\s*[""']?{Regex.Escape(repository)}/[^\s@]+@(?<ref>[^\s""'#]+)",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);
        return uses.Matches(workflow).Concat(KitRef().Matches(workflow))
            .Select(m => m.Groups["ref"].Value)
            .Where(r => SafeRef().IsMatch(r));
    }

    /// <summary>The repositories a workflow takes the kit from.</summary>
    private static IEnumerable<string> Repositories(string workflow) =>
        KitUses().Matches(workflow).Concat(KitRepository().Matches(workflow)).Select(m => m.Groups["repo"].Value);

    [GeneratedRegex(@"^\s*(?:-\s*)?uses:\s*[""']?(?<repo>[\w.-]+/[\w.-]+)/\.github/workflows/(?:review|calibration)\.yml@", RegexOptions.Multiline)]
    private static partial Regex KitUses();

    [GeneratedRegex(@"^\s*kit-repository:\s*[""']?(?<repo>[\w.-]+/[\w.-]+)", RegexOptions.Multiline)]
    private static partial Regex KitRepository();

    private static string? Resolve(GitRepository? checkout, string name) =>
        checkout?.TryResolveCommit(name) ?? checkout?.TryResolveCommit("refs/remotes/origin/" + name);

    [GeneratedRegex(@"^\s*kit-ref:\s*[""']?(?<ref>[^\s""'#]+)", RegexOptions.Multiline)]
    private static partial Regex KitRef();

    // The ref comes from the PR: nothing that git could read as an option or a revision expression.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/-]*$")]
    private static partial Regex SafeRef();
}
