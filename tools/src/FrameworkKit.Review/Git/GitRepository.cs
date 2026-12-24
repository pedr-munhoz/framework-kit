using System.Diagnostics;
using System.Text;

namespace FrameworkKit.Review.Git;

public enum ChangeKind { Added, Modified, Deleted, Renamed }

/// <param name="OldPath">The path before the change (equal to Path unless renamed).</param>
public sealed record ChangedFile(string Path, string OldPath, ChangeKind Kind);

public sealed record CommitInfo(string Sha, string AuthorName, string AuthorEmail, string Subject, IReadOnlyList<string> Files);

/// <summary>Read-only git access through the git CLI. Never executes repository code.</summary>
public sealed class GitRepository(string workTree)
{
    private const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

    public string WorkTree { get; } = Path.GetFullPath(workTree);

    public string MergeBase(string a, string b) => Run("merge-base", a, b).Trim();

    public string ResolveCommit(string rev) => Run("rev-parse", "--verify", rev + "^{commit}").Trim();

    /// <summary>The commit a revision names, or null when it does not exist (e.g. the parent of a root commit).</summary>
    public string? TryResolveCommit(string rev)
    {
        var (code, stdout, _) = Exec(["rev-parse", "--verify", "--quiet", rev + "^{commit}"]);
        return code == 0 ? stdout.Trim() : null;
    }

    /// <summary>Files changed between the merge base of <paramref name="baseRev"/> and <paramref name="headRev"/> (PR semantics).</summary>
    public IReadOnlyList<ChangedFile> ChangedFiles(string baseRev, string headRev)
    {
        var output = Run("diff", "--name-status", "-z", "-M", "--no-color", $"{baseRev}...{headRev}");
        var parts = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<ChangedFile>();
        for (var i = 0; i < parts.Length; i++)
        {
            var status = parts[i];
            switch (status[0])
            {
                case 'A': files.Add(new ChangedFile(parts[++i], parts[i], ChangeKind.Added)); break;
                case 'D': files.Add(new ChangedFile(parts[++i], parts[i], ChangeKind.Deleted)); break;
                case 'R':
                {
                    var oldPath = parts[++i];
                    var newPath = parts[++i];
                    files.Add(new ChangedFile(newPath, oldPath, ChangeKind.Renamed));
                    break;
                }
                case 'C': i++; files.Add(new ChangedFile(parts[++i], parts[i], ChangeKind.Added)); break;
                default: files.Add(new ChangedFile(parts[++i], parts[i], ChangeKind.Modified)); break; // M, T
            }
        }
        return files.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>Unified diff (merge base → head) restricted to the given paths. Empty path list → empty diff.</summary>
    public string Diff(string baseRev, string headRev, IEnumerable<string> paths)
    {
        var list = paths.Distinct(StringComparer.Ordinal).ToList();
        if (list.Count == 0) return "";
        // The paths are file names, never patterns.
        return Run(["--literal-pathspecs", "diff", "--no-color", "--no-ext-diff", "--no-textconv", "-M", $"{baseRev}...{headRev}", "--", .. list]);
    }

    /// <summary>Diff between two commits as they are (no merge base), restricted to the given pathspecs.</summary>
    public string DiffBetween(string fromRev, string toRev, IReadOnlyList<string> pathspecs, bool stat = false) =>
        Run(["diff", "--no-color", "--no-ext-diff", "--no-textconv", stat ? "--stat" : "-p", fromRev, toRev, "--", .. pathspecs]);

    /// <summary>The latest <paramref name="count"/> first-parent commits of a revision, newest first.</summary>
    public IReadOnlyList<string> RecentCommits(string rev, int count) =>
        Run("rev-list", "--first-parent", $"--max-count={count}", rev)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Commits reachable from head but not from base, oldest first.</summary>
    public IReadOnlyList<CommitInfo> Commits(string baseRev, string headRev)
    {
        var shas = Run("rev-list", "--reverse", "--no-merges", $"{baseRev}..{headRev}")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return shas.Select(sha =>
        {
            var meta = Run("show", "-s", "--format=%an%x1f%ae%x1f%s", sha).TrimEnd('\n').Split('\u001f');
            var files = Run("diff-tree", "--no-commit-id", "--name-only", "-r", "-M", "--root", sha)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return new CommitInfo(sha, meta[0], meta.ElementAtOrDefault(1) ?? "", meta.ElementAtOrDefault(2) ?? "", files);
        }).ToList();
    }

    /// <summary>Files tracked at a revision under a path prefix (e.g. "policy/"), from git objects.</summary>
    public IReadOnlyList<string> ListTree(string rev, string prefix)
    {
        var (code, stdout, _) = Exec(["ls-tree", "-r", "-z", "--name-only", rev, "--", prefix.TrimEnd('/')]);
        if (code != 0) return [];
        return stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>File content at a revision, or null when the path does not exist there.</summary>
    public string? Show(string rev, string path)
    {
        var (code, stdout, _) = Exec(["show", $"{rev}:{path}"]);
        return code == 0 ? Hashing.NormalizeNewlines(stdout) : null;
    }

    private string Run(params string[] args)
    {
        var (code, stdout, stderr) = Exec(args);
        if (code != 0)
            throw new GitException($"git {string.Join(' ', args)} failed ({code}): {stderr.Trim()}");
        return stdout;
    }

    private (int Code, string Stdout, string Stderr) Exec(string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = WorkTree,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        // No pager, no user config surprises, no hooks or external diff drivers.
        psi.Environment["GIT_PAGER"] = "cat";
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_EXTERNAL_DIFF"] = "";
        // Attributes come from the empty tree, not from the files under review.
        psi.Environment["GIT_ATTR_SOURCE"] = EmptyTree;
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=off");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("diff.external=");
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new GitException("could not start git");
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdoutTask.Result, stderr);
    }
}

public sealed class GitException(string message) : Exception(message);
