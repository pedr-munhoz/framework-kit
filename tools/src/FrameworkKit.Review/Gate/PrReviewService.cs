using System.Text.Json;
using System.Text.Json.Nodes;
using FrameworkKit.Review.Calibration;
using FrameworkKit.Review.Git;
using FrameworkKit.Review.GitHub;
using FrameworkKit.Review.Model;
using FrameworkKit.Review.Output;
using FrameworkKit.Review.Policy;
using FrameworkKit.Review.Pr;
using FrameworkKit.Review.Prompts;
using FrameworkKit.Review.Routing;

namespace FrameworkKit.Review.Gate;

public sealed record GateOutcome(GateDecision Decision, ReviewRecord Record, string Markdown)
{
    /// <summary>0 passes (incl. deferred), 1 blocked, 2 waiting on an unavailable service.</summary>
    public int ExitCode => Decision.State switch
    {
        GateState.Passed or GateState.Deferred => 0,
        GateState.Blocked => 1,
        _ => 2,
    };
}

/// <summary>
/// The PR review job. Required checks are written only for pull requests into the default branch, with
/// policy and prompts read from that branch's tip, never from the PR's head: a PR cannot weaken the review
/// it is being reviewed by. (A PR that changes them gets the framework-change review and calibration
/// instead.)
/// </summary>
public sealed class PrReviewService(
    IGitHubApi github,
    IModelClient model,
    GitRepository git,
    string repository,
    Func<DateTimeOffset>? clock = null,
    string? outDir = null,
    bool publish = true,
    KitSource? kit = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);

    /// <summary>Whether this PR is one the gates apply to: open, with the default branch as its base.</summary>
    public async Task<bool> IsGatedAsync(int number, CancellationToken ct)
    {
        var pr = await github.GetPullRequestAsync(number, ct);
        return pr.Open && TargetsDefaultBranch(pr);
    }

    /// <summary>Runs the reviews for the PR's current head and publishes the gate.</summary>
    public async Task<GateOutcome> ReviewPullRequestAsync(int number, string? calibrationReport, CancellationToken ct)
    {
        var pr = await github.GetPullRequestAsync(number, ct);
        EnsureSameRepository(pr);

        var (policy, prompts) = await LoadGateConfigurationAsync(pr, ct);
        var story = PrContext.StoryNumber(pr.Body) is { } s ? await github.GetIssueAsync(s, ct) : null;
        var context = new PrContext(pr.Number, pr.Title, pr.Body, pr.Labels, pr.AuthorLogin, pr.BaseSha, pr.HeadSha, story);

        var previous = ReviewRecord.FromCheckText((await github.GetLatestCheckRunAsync(pr.HeadSha, policy.Gate.CheckName, ct))?.Text);
        // An earlier success must not stand while a new review runs. The record stays on the check meanwhile.
        if (publish)
            await github.CreateCheckRunAsync(pr.HeadSha, policy.Gate.CheckName, CheckConclusion.InProgress, "AI review in progress",
                "The review is running.", previous?.ToCheckText() ?? "", ct);
        var record = await RunReviewsAsync(context, policy, prompts, previous, calibrationReport, $"pr{number}", ct);

        return await DecideAndPublishAsync(pr, record, policy, ct);
    }

    /// <summary>Re-evaluates the gate from the stored record after a comment or label change. No model call.</summary>
    public async Task<GateOutcome?> ReevaluateAsync(int number, CancellationToken ct)
    {
        var pr = await github.GetPullRequestAsync(number, ct);
        EnsureSameRepository(pr);
        if (!pr.Open) return null; // the record of a merged PR stays as it was when it merged
        var (policy, _) = await LoadGateConfigurationAsync(pr, ct);

        var check = await github.GetLatestCheckRunAsync(pr.HeadSha, policy.Gate.CheckName, ct);
        var record = ReviewRecord.FromCheckText(check?.Text);
        if (record is null || record.HeadSha != pr.HeadSha || check!.Conclusion is null) return null; // the review for this head has not finished

        return await DecideAndPublishAsync(pr, record, policy, ct);
    }

    /// <summary>
    /// Publishes the developer-approval check for the PR's current head. Reads only comments; never calls the
    /// model. Runs on every push (a new head starts unapproved) and on /approve or /unapprove comments.
    /// </summary>
    public async Task<ApprovalDecision> EvaluateApprovalAsync(int number, CancellationToken ct)
    {
        var pr = await github.GetPullRequestAsync(number, ct);
        EnsureSameRepository(pr);
        var (policy, _) = await LoadGateConfigurationAsync(pr, ct);

        var decision = Approval.Evaluate(await github.ListIssueCommentsAsync(number, ct), pr.HeadSha, policy.Gate);
        if (publish)
        {
            await github.CreateCheckRunAsync(pr.HeadSha, policy.Gate.ApprovalCheckName,
                decision.Approved ? CheckConclusion.Success : CheckConclusion.Failure,
                decision.Title, decision.Summary, "", ct);
        }
        return decision;
    }

    /// <summary>Re-runs the review for every open PR whose latest review could not reach a verdict.</summary>
    public async Task<IReadOnlyList<(int Number, GateOutcome Outcome)>> RetryErroredAsync(CancellationToken ct)
    {
        var results = new List<(int, GateOutcome)>();
        foreach (var n in await github.ListOpenPullRequestsAsync(ct))
        {
            var pr = await github.GetPullRequestAsync(n, ct);
            if (pr.HeadRepository != repository || !TargetsDefaultBranch(pr)) continue;
            var (policy, _) = await LoadGateConfigurationAsync(pr, ct);
            var record = ReviewRecord.FromCheckText((await github.GetLatestCheckRunAsync(pr.HeadSha, policy.Gate.CheckName, ct))?.Text);
            if (record is { AnyErrored: true } && record.HeadSha == pr.HeadSha)
                results.Add((n, await ReviewPullRequestAsync(n, null, ct)));
        }
        return results;
    }

    /// <summary>
    /// Runs the post-merge reviews that are still owed: a deferred merge with no post-merge verdict, because
    /// the service was still unavailable or the run was cancelled or crashed. Looks at the most recent
    /// first-parent commits of <paramref name="branchRev"/>.
    /// </summary>
    public async Task<IReadOnlyList<(string Sha, GateOutcome Outcome)>> RetryErroredMergesAsync(string branchRev, int depth, CancellationToken ct)
    {
        var results = new List<(string, GateOutcome)>();
        foreach (var sha in git.RecentCommits(branchRev, depth))
        {
            if (await ReviewDeferredMergeAsync(sha, ct, onlyUnfinished: true) is { } outcome)
                results.Add((sha, outcome));
        }
        return results;
    }

    /// <summary>
    /// Post-merge re-review for a commit whose PR merged with a deferred review. Publishes a separate check
    /// on the merge commit; Layer 4 treats its failure as commit-deterministic (broken-trunk protocol).
    /// Returns null when the commit did not come from a deferred PR, or (with
    /// <paramref name="onlyUnfinished"/>) when its review already reached a verdict.
    /// </summary>
    public async Task<GateOutcome?> ReviewDeferredMergeAsync(string mergeSha, CancellationToken ct, bool onlyUnfinished = false)
    {
        var sha = git.ResolveCommit(mergeSha);
        if (git.TryResolveCommit(sha + "^1") is not { } parent) return null;   // root commit (a repository's seed): never a merge

        // A rebase merge puts several commits on the branch; the PR's merge commit is the last of them.
        foreach (var pr in (await github.ListPullRequestsForCommitAsync(sha, ct)).Where(p => p.MergeCommitSha == sha))
        {
            var (prPolicy, _) = LoadBaseConfiguration(pr.BaseSha);
            var granted = ReviewRecord.FromCheckText((await github.GetLatestCheckRunAsync(pr.HeadSha, prPolicy.Gate.CheckName, ct))?.Text);
            // The saved grant outlives the label, which anyone can remove after the merge.
            if (granted?.DeferredBaseSha is null && !pr.Labels.Contains(prPolicy.Gate.DeferralLabel, StringComparer.Ordinal))
                continue;

            // A merge commit's first parent is the branch before the merge. Otherwise the parent may be one
            // of the PR's own commits, so review from the base recorded before the merge.
            var from = git.TryResolveCommit(sha + "^2") is not null ? parent : granted?.DeferredBaseSha ?? pr.BaseSha;
            return await ReviewMergeAsync(pr, from, sha, onlyUnfinished, ct);
        }
        return null;
    }

    private async Task<GateOutcome?> ReviewMergeAsync(PullRequestInfo pr, string from, string sha, bool onlyUnfinished, CancellationToken ct)
    {
        var (policy, prompts) = LoadBaseConfiguration(from);
        var checkName = policy.Gate.CheckName + "-post-merge";
        var check = await github.GetLatestCheckRunAsync(sha, checkName, ct);
        var previous = ReviewRecord.FromCheckText(check?.Text);
        if (onlyUnfinished && check?.Conclusion is not null && previous is { AnyErrored: false }) return null;

        var story = PrContext.StoryNumber(pr.Body) is { } s ? await github.GetIssueAsync(s, ct) : null;
        var context = new PrContext(pr.Number, pr.Title, pr.Body, pr.Labels, pr.AuthorLogin, from, sha, story);
        if (publish)
            await github.CreateCheckRunAsync(sha, checkName, CheckConclusion.InProgress, "Post-merge review in progress",
                "The review is running.", previous?.ToCheckText() ?? "", ct);
        var record = await RunReviewsAsync(context, policy, prompts, previous, null, $"merge-{sha[..7]}", ct);

        // No overrides or deferral apply after merge: a blocking finding here must go back through Layers 2-4.
        var noCommands = new CommandScan([], [], []);
        var decision = GateEvaluator.Evaluate(record, noCommands, [], policy.Gate, _now(), allowDeferral: false);
        var markdown = GateReport.Render(decision, record, policy.Gate.DeveloperLogin);
        await WriteOutputs(record, decision, markdown);

        if (publish)
            await github.CreateCheckRunAsync(sha, checkName, Conclusion(decision), decision.Title, markdown, record.ToCheckText(), ct);
        return new GateOutcome(decision, record, markdown);
    }

    // --- internals -----------------------------------------------------------------------

    internal async Task<ReviewRecord> RunReviewsAsync(
        PrContext context, ReviewPolicy policy, IReadOnlyDictionary<string, PromptFile> prompts,
        ReviewRecord? previous, string? calibrationReport, string tracePrefix, CancellationToken ct)
    {
        var files = git.ChangedFiles(context.BaseSha, context.HeadSha);
        var routed = PromptRouter.Route(files, policy);
        var builder = new PrInputBuilder(git, policy, kit);
        var reviewer = new Reviewer(model, policy);

        var reviews = new List<PromptReview>();
        foreach (var (key, promptFiles) in routed)
        {
            var prompt = prompts[key];
            var input = builder.Build(key, promptFiles, context, key == "framework" ? calibrationReport : null);
            var result = await reviewer.ReviewAsync(prompt, input, $"{tracePrefix}/{key}/run1", ct);
            reviews.Add(CarryForward(ToPromptReview(key, prompt, policy.Model, result), previous, context.HeadSha));
        }

        var now = _now();
        DateTimeOffset? firstErrored = null;
        if (reviews.Any(r => r.Status == ReviewStatus.Errored))
        {
            firstErrored = previous is { AnyErrored: true } && previous.HeadSha == context.HeadSha
                ? previous.FirstErroredAt ?? previous.RanAt
                : now;
        }

        return new ReviewRecord(1, context.BaseSha, context.HeadSha, now, firstErrored, CalibrationRunner.HarnessVersion, reviews);
    }

    /// <summary>
    /// A blocking finding clears only when it is absent on a new head, or by override. Another run on the
    /// same head keeps the earlier blocking findings, whatever the model answers this time.
    /// </summary>
    private static PromptReview CarryForward(PromptReview current, ReviewRecord? previous, string headSha)
    {
        if (previous is null || previous.HeadSha != headSha) return current;
        var seen = current.Findings.Where(f => f.Severity == Severity.Blocking).Select(f => f.Fingerprint).ToHashSet(StringComparer.Ordinal);
        var carried = previous.Reviews
            .Where(r => r.Prompt == current.Prompt)
            .SelectMany(r => r.Findings)
            .Where(f => f.Severity == Severity.Blocking && !seen.Contains(f.Fingerprint))
            .ToList();
        return carried.Count == 0 ? current : current with { Findings = [.. current.Findings, .. carried] };
    }

    private async Task<GateOutcome> DecideAndPublishAsync(PullRequestInfo pr, ReviewRecord record, ReviewPolicy policy, CancellationToken ct)
    {
        var comments = await github.ListIssueCommentsAsync(pr.Number, ct);
        var commands = Commands.Scan(comments, policy.Gate);
        var decision = GateEvaluator.Evaluate(record, commands, pr.Labels, policy.Gate, _now());
        var markdown = GateReport.Render(decision, record, policy.Gate.DeveloperLogin);
        record = record with { DeferredBaseSha = decision.State == GateState.Deferred ? record.BaseSha : null };

        await WriteOutputs(record, decision, markdown);
        if (publish)
        {
            await github.CreateCheckRunAsync(pr.HeadSha, policy.Gate.CheckName, Conclusion(decision), decision.Title, markdown, record.ToCheckText(), ct);
            await github.UpsertCommentAsync(pr.Number, GateReport.CommentMarker, GateReport.CommentMarker + "\n" + markdown, ct);
        }
        return new GateOutcome(decision, record, markdown);
    }

    internal static CheckConclusion Conclusion(GateDecision d) => d.State switch
    {
        GateState.Passed or GateState.Deferred => CheckConclusion.Success,
        _ => CheckConclusion.Failure,
    };

    private (ReviewPolicy Policy, IReadOnlyDictionary<string, PromptFile> Prompts) LoadBaseConfiguration(string baseSha)
    {
        // Materialize policy and prompts from the base commit into a temp folder, then load normally.
        var dir = Path.Combine(Path.GetTempPath(), "fk-base-" + baseSha[..Math.Min(12, baseSha.Length)] + "-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            foreach (var path in git.ListTree(baseSha, "policy/").Concat(git.ListTree(baseSha, "prompts/")))
            {
                var target = Path.Combine(dir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, git.Show(baseSha, path) ?? "");
            }
            var policy = ReviewPolicy.Load(dir);
            if (string.IsNullOrWhiteSpace(policy.Gate.DeveloperLogin) || policy.Gate.DeveloperLogin == "OWNER")
                throw new PolicyException("review.yaml: gate.developer_login must name the developer's GitHub account");
            var prompts = policy.Prompts.Values.ToDictionary(p => p.Key, p => PromptFile.Load(dir, p), StringComparer.Ordinal);
            return (policy, prompts);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private static bool TargetsDefaultBranch(PullRequestInfo pr) =>
        string.Equals(pr.BaseRef, pr.DefaultBranch, StringComparison.Ordinal);

    private async Task<(ReviewPolicy Policy, IReadOnlyDictionary<string, PromptFile> Prompts)> LoadGateConfigurationAsync(
        PullRequestInfo pr, CancellationToken ct)
    {
        if (!TargetsDefaultBranch(pr))
            throw new PolicyException($"PR #{pr.Number} targets {pr.BaseRef}; the gates apply only to pull requests into {pr.DefaultBranch}");
        return LoadBaseConfiguration(await github.GetBranchHeadAsync(pr.DefaultBranch, ct));
    }

    private void EnsureSameRepository(PullRequestInfo pr)
    {
        if (!string.Equals(pr.HeadRepository, repository, StringComparison.OrdinalIgnoreCase))
            throw new PolicyException($"PR #{pr.Number} comes from {pr.HeadRepository}; reviews run only for branches of {repository}");
    }

    internal static PromptReview ToPromptReview(string key, PromptFile prompt, string model, ReviewResult r) => new(
        key,
        prompt.Identity,
        model,
        r.Status,
        r.Error,
        r.Findings.Select(f => new RecordedFinding(Fingerprint.Of(f), f.Rule, f.Severity, f.File, f.Line, f.Evidence, Detail(f))).ToList(),
        r.NotReviewable,
        r.Warnings,
        r.InputTokens,
        r.OutputTokens);

    private static string Detail(Finding f)
    {
        try
        {
            var o = JsonNode.Parse(f.RawJson) as JsonObject;
            foreach (var key in new[] { "failure_scenario", "explanation", "evidence" })
                if (o?[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                    return s;
        }
        catch (JsonException) { }
        return f.Evidence ?? "";
    }

    private async Task WriteOutputs(ReviewRecord record, GateDecision decision, string markdown)
    {
        if (outDir is null) return;
        Directory.CreateDirectory(outDir);
        await File.WriteAllTextAsync(Path.Combine(outDir, "review-record.json"), JsonSerializer.Serialize(record, JsonDefaults.Options));
        await File.WriteAllTextAsync(Path.Combine(outDir, "gate.md"), markdown);
        // The override trail for Layer 6: every applied override with its justification.
        var trail = decision.Applied.Select(a => new
        {
            fingerprint = a.Finding.Fingerprint,
            prompt = a.Prompt,
            rule = a.Finding.Rule,
            file = a.Finding.File,
            justification = a.Command.Justification,
            by = a.Command.By,
            at = a.Command.At,
            comment = a.Command.Url,
            head_sha = record.HeadSha,
        });
        await File.WriteAllTextAsync(Path.Combine(outDir, "override-trail.json"), JsonSerializer.Serialize(trail, JsonDefaults.Options));
    }
}
