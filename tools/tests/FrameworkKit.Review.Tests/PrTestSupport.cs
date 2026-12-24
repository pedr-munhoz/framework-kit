using System.Diagnostics;
using System.Text.Json.Nodes;
using FrameworkKit.Review.GitHub;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Pr;

namespace FrameworkKit.Review.Tests;

/// <summary>A real git repository in a temp folder, seeded with the kit's policy and prompts.</summary>
internal sealed class TempRepo : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "fk-repo-" + Guid.NewGuid().ToString("N")[..8]);

    public TempRepo()
    {
        Directory.CreateDirectory(Root);
        Git("init", "-q", "-b", "main");
        KitCopy.CopyDir(Path.Combine(Kit.Root, "policy"), Path.Combine(Root, "policy"));
        KitCopy.CopyDir(Path.Combine(Kit.Root, "prompts"), Path.Combine(Root, "prompts"));
        Edit("policy/review.yaml", "developer_login: OWNER", "developer_login: dev");
        Write("policy/protected-paths.yaml", "version: 1\nprotected:\n  - \"src/*/Program.cs\"\n");
        Write("policy/checks.yaml", "version: 3\ncommit_deterministic:\n  - id: sast\n");
        Write("maps/CAT-12.md", "# Example Map — CAT-12\n### R3 — The publication year cannot be in the future\n- E3.2 year 2027 → rejected\n");
        Write("specs/catalogue/add_book.feature", "# Traceability: #12\nFeature: Add a book\n  Scenario: A book is added\n");
        Write("specs/catalogue/list_books.feature", "# Traceability: #15\nFeature: List books\n");
        Write("src/Catalogue/Books/AddBook.cs", "namespace Catalogue.Books;\npublic sealed class AddBook { }\n");
        BaseSha = Commit("chore: initial", "dev");
        Git("checkout", "-q", "-b", "feature");
    }

    public string BaseSha { get; }

    public void Write(string path, string content)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public void Edit(string path, string oldText, string newText)
    {
        var full = Path.Combine(Root, path);
        var text = File.ReadAllText(full);
        if (!text.Contains(oldText, StringComparison.Ordinal)) throw new InvalidOperationException($"'{oldText}' not in {path}");
        File.WriteAllText(full, text.Replace(oldText, newText, StringComparison.Ordinal));
    }

    public string Commit(string message, string author)
    {
        Git("add", "-A");
        Git("-c", $"user.name={author}", "-c", $"user.email={author}@example.com", "commit", "-q", "-m", message);
        return Git("rev-parse", "HEAD").Trim();
    }

    public string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        // A developer's identity overrides would replace the authors the tests set.
        foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("GIT_AUTHOR_", StringComparison.Ordinal) || k.StartsWith("GIT_COMMITTER_", StringComparison.Ordinal)).ToList())
            psi.Environment.Remove(name);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr}");
        return stdout;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

internal sealed class FakeGitHub : IGitHubApi
{
    public const string Repo = "dev/catalogue";

    public Dictionary<int, PullRequestInfo> Prs { get; } = [];
    public Dictionary<int, IssueInfo> Issues { get; } = [];
    public List<(int Pr, IssueComment Comment)> Comments { get; } = [];
    public List<(string Sha, string Name, CheckConclusion Conclusion, string Title, string Summary, string Text)> Checks { get; } = [];
    public Dictionary<int, string> StickyComments { get; } = [];
    public Dictionary<string, List<int>> CommitPrs { get; } = [];

    public Dictionary<string, string> Branches { get; } = [];

    public void AddPr(int n, string baseSha, string headSha, string title = "feat: reject future years", string body = "Story: #12\n",
        string[]? labels = null, string headRepo = Repo, string baseRef = "main")
    {
        if (baseRef == "main") Branches["main"] = baseSha;
        Prs[n] = new PullRequestInfo(n, title, body, labels ?? [], "dev", baseSha, headSha, headRepo, true, baseRef, "main");
    }

    public void Comment(int pr, string body, string by = "dev", DateTimeOffset? at = null) =>
        Comments.Add((pr, new IssueComment(Comments.Count + 1, by, body, at ?? DateTimeOffset.UtcNow, $"https://example/c/{Comments.Count + 1}")));

    public Task<PullRequestInfo> GetPullRequestAsync(int number, CancellationToken ct) => Task.FromResult(Prs[number]);
    public Task<IReadOnlyList<int>> ListOpenPullRequestsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<int>>(Prs.Keys.Order().ToList());
    public Task<string> GetBranchHeadAsync(string branch, CancellationToken ct) => Task.FromResult(Branches[branch]);
    public Task<IssueInfo?> GetIssueAsync(int number, CancellationToken ct) => Task.FromResult(Issues.GetValueOrDefault(number));
    public Task<IReadOnlyList<IssueComment>> ListIssueCommentsAsync(int number, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<IssueComment>>(Comments.Where(c => c.Pr == number).Select(c => c.Comment).ToList());

    public Task<CheckRunInfo?> GetLatestCheckRunAsync(string headSha, string name, CancellationToken ct)
    {
        var i = Checks.FindLastIndex(c => c.Sha == headSha && c.Name == name);
        return Task.FromResult(i < 0 ? null : new CheckRunInfo(i, Checks[i].Sha, Checks[i].Conclusion == CheckConclusion.InProgress ? null : Checks[i].Conclusion.ToString(), Checks[i].Text, DateTimeOffset.UtcNow, Checks[i].Summary));
    }

    public Task CreateCheckRunAsync(string headSha, string name, CheckConclusion conclusion, string title, string summary, string text, CancellationToken ct)
    {
        Checks.Add((headSha, name, conclusion, title, summary, text));
        return Task.CompletedTask;
    }

    public Task UpsertCommentAsync(int number, string marker, string body, CancellationToken ct)
    {
        StickyComments[number] = body;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PullRequestInfo>> ListPullRequestsForCommitAsync(string sha, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PullRequestInfo>>(CommitPrs.GetValueOrDefault(sha, []).Select(n => Prs[n] with { MergeCommitSha = Prs[n].MergeCommitSha ?? sha }).ToList());
}

/// <summary>A model that answers per prompt and records every request.</summary>
internal sealed class ScriptedModel(Func<ModelRequest, string> respond) : IModelClient
{
    public List<ModelRequest> Requests { get; } = [];
    public bool Unavailable { get; set; }

    public Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        if (Unavailable) throw new ModelUnavailableException("HTTP 529: overloaded");
        var text = respond(request);
        return Task.FromResult(new ModelResponse(text, "end_turn", 100, 20));
    }

    /// <summary>Which prompt a request is for, from the prompt header in the system prompt.</summary>
    public static string PromptOf(ModelRequest r) =>
        r.SystemPrompt.Contains("prompt: spec-review", StringComparison.Ordinal) ? "spec"
        : r.SystemPrompt.Contains("prompt: framework-change-review", StringComparison.Ordinal) ? "framework"
        : "code";

    public static string Response(string identity, params (string Rule, string Severity, string File, int? Line, string Evidence)[] findings)
    {
        var arr = new JsonArray(findings.Select(f => (JsonNode)new JsonObject
        {
            ["rule"] = f.Rule,
            ["severity"] = f.Severity,
            ["file"] = f.File,
            ["line"] = f.Line,
            ["evidence"] = f.Evidence,
            ["failure_scenario"] = $"scenario for {f.Rule}",
        }).ToArray());
        return new JsonObject
        {
            ["prompt"] = identity,
            ["verdict"] = findings.Any(f => f.Severity == "blocking") ? "block" : "pass",
            ["findings"] = arr,
            ["not_reviewable"] = new JsonArray(),
        }.ToJsonString();
    }

    public static string Clean(ModelRequest r) => Response(PromptOf(r) switch
    {
        "spec" => "spec-review@2",
        "framework" => "framework-change-review@4",
        _ => "code-review@2",
    });
}
