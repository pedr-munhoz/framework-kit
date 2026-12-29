using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FrameworkKit.Review.Git;
using FrameworkKit.Review.Inputs;
using FrameworkKit.Review.Policy;

namespace FrameworkKit.Review.Pr;

/// <summary>
/// Assembles one prompt's <see cref="ReviewInput"/> for a real PR, following the input table in the
/// AI-review design doc. All repository content is read from git objects, never from the working tree, so
/// local edits or untracked files cannot leak into a review. "Before" is the commit the PR branched from,
/// as in the diff: the base branch may have moved on since, and those changes are not the PR's.
/// </summary>
public sealed partial class PrInputBuilder(GitRepository git, ReviewPolicy policy, KitSource? kit = null)
{
    public ReviewInput Build(string promptKey, IReadOnlyList<ChangedFile> files, PrContext pr, string? calibrationReport = null)
    {
        var sections = new List<Section> { Section.OfText("pr_metadata", Metadata(pr)) };
        var entry = policy.Prompts[promptKey];
        var before = git.MergeBase(pr.BaseSha, pr.HeadSha);

        switch (promptKey)
        {
            case "spec":
                AddStory(sections, pr);
                AddExampleMap(sections, pr);
                AddExistingSpecs(sections, pr, files);
                AddGatePolicy(sections, entry.ContextPolicy, pr, before, files);
                break;

            case "framework":
                AddContextPolicy(sections, "related_policy", RelatedPolicyPaths(pr.HeadSha, files), pr.HeadSha, files);
                AddFeedbackRecords(sections, pr);
                if (calibrationReport is not null)
                    sections.Add(Section.OfText("calibration_results", calibrationReport));
                if (kit is not null && KitChanges.Describe(git, kit, files, before, pr.HeadSha, policy.MaxInputChars / 2) is { } changes)
                    sections.Add(Section.OfText("kit_changes", changes));
                break;

            default: // code, and any project-defined prompt
                AddStory(sections, pr);
                AddSpecs(sections, pr);
                sections.Add(Section.OfText("commits", Commits(pr)));
                AddGatePolicy(sections, entry.ContextPolicy, pr, before, files);
                break;
        }

        var diffPaths = files.SelectMany(f => new[] { f.Path, f.OldPath });
        sections.Add(Section.OfText("diff", git.Diff(pr.BaseSha, pr.HeadSha, diffPaths)));
        sections.Add(Section.OfDocuments("changed_files", ChangedFiles(files, pr, promptKey == "framework" ? before : null)));

        var byTag = sections.ToDictionary(s => s.Tag);
        return new ReviewInput(SectionTags.Order.Where(byTag.ContainsKey).Select(t => byTag[t]).ToList());
    }

    // --- sections ------------------------------------------------------------------

    internal static string Metadata(PrContext pr)
    {
        var sb = new StringBuilder();
        sb.Append("Title: ").Append(pr.Title).Append('\n');
        sb.Append("Declared type: ").Append(pr.DeclaredType ?? "none").Append('\n');
        sb.Append("Labels: ").Append(pr.Labels.Count == 0 ? "none" : string.Join(", ", pr.Labels)).Append('\n');
        sb.Append("Story: ").Append(pr.Story is null ? "none linked" : $"#{pr.Story.Number}").Append('\n');
        sb.Append("Author: ").Append(pr.AuthorLogin).Append('\n');
        sb.Append("\nDescription:\n").Append(string.IsNullOrWhiteSpace(pr.Body) ? "(empty)" : pr.Body.Trim()).Append('\n');
        return sb.ToString();
    }

    private static void AddStory(List<Section> sections, PrContext pr)
    {
        if (pr.Story is { } s)
            sections.Add(Section.OfText("story", $"# #{s.Number} — {s.Title}\n\n{s.Body.Trim()}\n"));
    }

    private void AddExampleMap(List<Section> sections, PrContext pr)
    {
        if (pr.Story is null) return;
        var path = MapPathRegex(policy.Inputs.MapsDir).Match(pr.Story.Body) is { Success: true } m ? m.Value : null;
        if (path is null) return;
        var content = git.Show(pr.HeadSha, path);
        sections.Add(Section.OfText("example_map", content is null
            ? $"[The story links {path}, but that file does not exist at the PR head.]\n"
            : $"[{path}]\n{content}"));
    }

    private void AddExistingSpecs(List<Section> sections, PrContext pr, IReadOnlyList<ChangedFile> files)
    {
        var changed = files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var dirs = files.Where(f => f.Path.EndsWith(".feature", StringComparison.Ordinal))
            .Select(f => DirectoryOf(f.Path)).ToHashSet(StringComparer.Ordinal);
        var docs = FeatureFiles(pr.HeadSha)
            .Where(p => dirs.Contains(DirectoryOf(p)) && !changed.Contains(p))
            .Select(p => new InputDocument(p, git.Show(pr.HeadSha, p) ?? ""))
            .ToList();
        if (docs.Count > 0) sections.Add(Section.OfDocuments("existing_specs", docs));
    }

    /// <summary>Acceptance specs traced to the PR's story ("# Traceability: #12", "CAT-12" style also accepted).</summary>
    private void AddSpecs(List<Section> sections, PrContext pr)
    {
        if (pr.Story is null) return;
        var docs = new List<InputDocument>();
        foreach (var path in FeatureFiles(pr.HeadSha))
        {
            var content = git.Show(pr.HeadSha, path);
            if (content is not null && TracesTo(content, pr.Story.Number))
                docs.Add(new InputDocument(path, content));
        }
        if (docs.Count > 0) sections.Add(Section.OfDocuments("specs", docs));
    }

    internal static bool TracesTo(string featureContent, int issueNumber) =>
        TraceabilityRegex().Matches(featureContent)
            .Any(m => int.TryParse(m.Groups["n"].Value, CultureInfo.InvariantCulture, out var n) && n == issueNumber);

    private string Commits(PrContext pr)
    {
        var sb = new StringBuilder();
        foreach (var c in git.Commits(pr.BaseSha, pr.HeadSha))
        {
            sb.Append("- sha: ").Append(c.Sha[..Math.Min(12, c.Sha.Length)]).Append('\n');
            sb.Append("  author: ").Append(c.AuthorName).Append(" <").Append(c.AuthorEmail).Append(">\n");
            sb.Append("  message: ").Append(Yaml(c.Subject)).Append('\n');
            sb.Append("  files:\n");
            foreach (var f in c.Files) sb.Append("    - ").Append(f).Append('\n');
        }
        return sb.Length == 0 ? "(no commits)\n" : sb.ToString();
    }

    private void AddContextPolicy(List<Section> sections, string tag, IEnumerable<string> paths, string rev, IReadOnlyList<ChangedFile> changed)
    {
        var changedPaths = changed.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var docs = paths
            .Where(p => !changedPaths.Contains(p))
            .Select(p => (p, content: git.Show(rev, p)))
            .Where(x => x.content is not null)
            .Select(x => new InputDocument(x.p, x.content!))
            .ToList();
        if (docs.Count > 0) sections.Add(Section.OfDocuments(tag, docs));
    }

    /// <summary>
    /// The policy a change is judged against. The protected paths come from the tip of the base branch, so a
    /// change cannot take a path off the list it is checked against, and a path added since it branched counts;
    /// a registry the change edits is shown as it was and as it is.
    /// </summary>
    private void AddGatePolicy(List<Section> sections, IEnumerable<string> paths, PrContext pr, string beforeRev, IReadOnlyList<ChangedFile> changed)
    {
        var changedPaths = changed.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var docs = new List<InputDocument>();
        foreach (var path in paths.Where(p => !changedPaths.Contains(p)))
        {
            var before = git.Show(path == ProtectedPaths ? pr.BaseSha : beforeRev, path);
            var after = path == ProtectedPaths ? before : git.Show(pr.HeadSha, path);
            if (before == after)
            {
                if (after is not null) docs.Add(new InputDocument(path, after));
                continue;
            }
            docs.Add(new InputDocument(path, before ?? "[DOES NOT EXIST BEFORE THIS PR]", "before"));
            docs.Add(new InputDocument(path, after ?? "[DELETED BY THIS PR]", "after"));
        }
        if (docs.Count > 0) sections.Add(Section.OfDocuments("policy", docs));
    }

    private const string ProtectedPaths = "policy/protected-paths.yaml";

    private string? TextAt(string rev, string path)
    {
        var content = git.Show(rev, path);
        return content is not null && content.Contains('\0') ? "[binary file, content not shown]" : content;
    }

    private IEnumerable<string> RelatedPolicyPaths(string rev, IReadOnlyList<ChangedFile> changed) =>
        ListFiles(rev, "policy/");

    private void AddFeedbackRecords(List<Section> sections, PrContext pr)
    {
        var cited = PrContext.FeedbackRecords(pr.Body);
        if (cited.Count == 0) return;
        var docs = cited.Select(p =>
        {
            var underDir = p.StartsWith(policy.Inputs.FeedbackDir + "/", StringComparison.Ordinal);
            var content = underDir ? git.Show(pr.HeadSha, p) : null;
            return new InputDocument(p, content ?? (underDir
                ? "[Cited record does not exist at the PR head.]"
                : $"[Cited path is outside {policy.Inputs.FeedbackDir}/ and was not loaded.]"));
        }).ToList();
        sections.Add(Section.OfDocuments("feedback_records", docs));
    }

    private List<InputDocument> ChangedFiles(IReadOnlyList<ChangedFile> files, PrContext pr, string? beforeRev)
    {
        var docs = new List<InputDocument>();
        foreach (var f in files)
        {
            if (beforeRev is not null)
            {
                var before = f.Kind == ChangeKind.Added ? null : TextAt(beforeRev, f.OldPath);
                var after = f.Kind == ChangeKind.Deleted ? null : TextAt(pr.HeadSha, f.Path);
                docs.Add(new InputDocument(f.OldPath, before is null ? "[DOES NOT EXIST BEFORE THIS PR]" : Shorten(before, f, pr, newSide: false), "before"));
                docs.Add(new InputDocument(f.Path, after is null ? "[DELETED BY THIS PR]" : Shorten(after, f, pr, newSide: true), "after"));
            }
            else
            {
                var after = f.Kind == ChangeKind.Deleted ? null : TextAt(pr.HeadSha, f.Path);
                docs.Add(new InputDocument(f.Path, after is null ? "[DELETED BY THIS PR]" : Shorten(after, f, pr, newSide: true)));
            }
        }
        return docs;
    }

    private string Shorten(string content, ChangedFile f, PrContext pr, bool newSide)
    {
        if (content.Length <= policy.Inputs.MaxFileChars) return LineNumbers.Add(content);
        var ranges = Excerpter.HunkRanges(git.Diff(pr.BaseSha, pr.HeadSha, [f.Path, f.OldPath]), newSide);
        return Excerpter.Apply(content, ranges, policy.Inputs.MaxFileChars, policy.Inputs.ExcerptContextLines);
    }

    // --- helpers -----------------------------------------------------------------------

    private IEnumerable<string> FeatureFiles(string rev) =>
        ListFiles(rev, policy.Inputs.SpecsDir + "/").Where(p => p.EndsWith(".feature", StringComparison.Ordinal));

    private IEnumerable<string> ListFiles(string rev, string prefix) =>
        git.ListTree(rev, prefix).OrderBy(p => p, StringComparer.Ordinal);

    private static string DirectoryOf(string path)
    {
        var i = path.LastIndexOf('/');
        return i < 0 ? "" : path[..i];
    }

    private static string Yaml(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static Regex MapPathRegex(string mapsDir) =>
        new($@"(?<![\w/]){Regex.Escape(mapsDir)}/[\w./-]+\.md", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"^#\s*Traceability:\s*(?:#|[A-Za-z][A-Za-z0-9]*-)(?<n>\d+)\b", RegexOptions.Multiline)]
    private static partial Regex TraceabilityRegex();
}
