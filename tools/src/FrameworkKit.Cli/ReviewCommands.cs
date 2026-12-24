using FrameworkKit.Review.Pr;
using System.Text.Json.Nodes;
using FrameworkKit.Review.Gate;
using FrameworkKit.Review.Git;
using FrameworkKit.Review.GitHub;
using FrameworkKit.Review.Model;

namespace FrameworkKit.Cli;

/// <summary>
/// <c>fk review-event</c>: one entry point for every GitHub event the review workflow listens to.
/// Deciding what to do per event lives here (tested C#), not in workflow YAML.
/// </summary>
internal static class ReviewCommands
{
    /// <summary>How many recent default-branch commits the scheduled retry checks for errored post-merge reviews.</summary>
    internal const int RecentMergeDepth = 30;

    public const string Usage = """
        fk review-event --event-name <name> --event-path <file> --repo <checkout> --repository <owner/name> [options]

          pull_request opened/synchronize/reopened/edited/ready_for_review → publish the approval check, run the reviews
          pull_request labeled/unlabeled                                  → re-evaluate the gate (no model call)
          issue_comment with /override or /defer on a PR                  → re-evaluate the gate (no model call)
          issue_comment with /approve <sha> or /unapprove                  → re-evaluate the developer-approval check
          push to the default branch                                      → post-merge re-review if the PR was deferred
          schedule / workflow_dispatch                                    → retry reviews that could not reach a verdict

          --calibration-report <file>   report.md from the calibration job, given to the framework-change review
          --kit <dir> --kit-repository <owner/name>
                                        kit checkout with tags, to show the review what a new kit version changes
          --out <dir>                   writes review-record.json, gate.md, override-trail.json
          --replay <dir>                recorded model responses (offline testing only)
          --no-publish                  do not write checks or comments (dry run)

        Exit codes: 0 gate passes (or nothing to do), 1 blocked, 2 waiting on an unavailable service, 64 usage/configuration.
        """;

    internal sealed record Options(
        string EventName, string EventPath, string Repo, string Repository,
        string? CalibrationReport, string? Out, string? Replay, bool Publish,
        string? Kit = null, string? KitRepository = null)
    {
        public static Options Parse(string[] args)
        {
            string? name = null, path = null, repo = null, repository = null, cal = null, outDir = null, replay = null, kit = null, kitRepository = null;
            var publish = true;
            for (var i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new UsageException($"{args[i]} needs a value");
                switch (args[i])
                {
                    case "--event-name": name = Next(); break;
                    case "--event-path": path = Next(); break;
                    case "--repo": repo = Next(); break;
                    case "--repository": repository = Next(); break;
                    case "--calibration-report": cal = Next(); break;
                    case "--out": outDir = Next(); break;
                    case "--replay": replay = Next(); break;
                    case "--kit": kit = Next(); break;
                    case "--kit-repository": kitRepository = Next(); break;
                    case "--no-publish": publish = false; break;
                    default: throw new UsageException($"unknown option '{args[i]}'");
                }
            }
            return new Options(
                name ?? throw new UsageException("--event-name is required"),
                path ?? throw new UsageException("--event-path is required"),
                repo ?? throw new UsageException("--repo is required"),
                repository ?? throw new UsageException("--repository is required"),
                cal, outDir, replay, publish, kit, kitRepository);
        }
    }

    public static async Task<int> RunAsync(Options o, IGitHubApi? github, IModelClient? model,
        Func<DateTimeOffset>? clock, CancellationToken ct)
    {
        var payload = JsonNode.Parse(File.ReadAllText(o.EventPath)) ?? new JsonObject();
        var action = payload["action"]?.GetValue<string>();

        github ??= GitHubRestClient.FromEnvironment(o.Repository);
        model ??= o.Replay is not null ? new ReplayModelClient(o.Replay) : TransportModelClient.FromEnvironment();
        var calibration = o.CalibrationReport is not null && File.Exists(o.CalibrationReport) ? File.ReadAllText(o.CalibrationReport) : null;
        var service = new PrReviewService(github, model, new GitRepository(o.Repo), o.Repository, clock, o.Out, o.Publish,
            o.KitRepository is null ? null : new KitSource(o.KitRepository, o.Kit is null ? null : new GitRepository(o.Kit)));

        if (o.EventName is "pull_request" or "issue_comment"
            && (payload["pull_request"]?["number"] ?? (payload["issue"]?["pull_request"] is null ? null : payload["issue"]?["number"])) is { } number
            && !await service.TargetsDefaultBranchAsync(number.GetValue<int>(), ct))
            return Nothing("the pull request does not target the default branch");

        switch (o.EventName)
        {
            case "pull_request" when action is "opened" or "synchronize" or "reopened" or "edited" or "ready_for_review":
            {
                var n = payload["pull_request"]!["number"]!.GetValue<int>();
                // The approval check first: it is cheap, and a new head must show "awaiting approval" at once.
                ReportApproval(await service.EvaluateApprovalAsync(n, ct));
                return Report(await service.ReviewPullRequestAsync(n, calibration, ct));
            }

            case "pull_request" when action is "labeled" or "unlabeled":
            {
                var n = payload["pull_request"]!["number"]!.GetValue<int>();
                return Report(await service.ReevaluateAsync(n, ct));
            }

            case "issue_comment" when action is "created" or "edited" or "deleted":
            {
                if (payload["issue"]?["pull_request"] is null) return Nothing("comment is not on a pull request");
                var author = payload["comment"]?["user"]?["login"]?.GetValue<string>() ?? "";
                if (author.EndsWith("[bot]", StringComparison.Ordinal)) return Nothing("comment by a bot");
                // An edit can remove a command, so the earlier text counts for deciding whether to look again.
                var body = (payload["comment"]?["body"]?.GetValue<string>() ?? "") + "\n" + (payload["changes"]?["body"]?["from"]?.GetValue<string>() ?? "");
                var gateCommand = HasCommand(body);
                var approvalCommand = Approval.HasCommand(body);
                if (!gateCommand && !approvalCommand) return Nothing("comment has no /override, /defer, /approve or /unapprove command");
                var n = payload["issue"]!["number"]!.GetValue<int>();
                if (approvalCommand) ReportApproval(await service.EvaluateApprovalAsync(n, ct));
                return gateCommand ? Report(await service.ReevaluateAsync(n, ct)) : 0;
            }

            case "push":
            {
                var sha = payload["after"]?.GetValue<string>() ?? throw new UsageException("push event without 'after'");
                return Report(await service.ReviewDeferredMergeAsync(sha, ct), "commit did not come from a deferred PR");
            }

            case "schedule" or "workflow_dispatch":
            {
                var retried = await service.RetryErroredAsync(ct);
                foreach (var (n, outcome) in retried)
                    Console.WriteLine($"PR #{n}: {outcome.Decision.Title}");
                // Post-merge reviews of deferred PRs that merged while the service was still down.
                var merges = await service.RetryErroredMergesAsync("HEAD", RecentMergeDepth, ct);
                foreach (var (sha, outcome) in merges)
                    Console.WriteLine($"merge {sha[..7]}: {outcome.Decision.Title}");
                var codes = retried.Select(r => r.Outcome.ExitCode).Concat(merges.Select(m => m.Outcome.ExitCode)).ToList();
                return codes.Count == 0 ? Nothing("no reviews waiting on the service") : codes.Max();
            }

            default:
                return Nothing($"event {o.EventName}/{action} needs no action");
        }
    }

    internal static bool HasCommand(string body) =>
        body.Split('\n').Any(l => l.TrimStart().StartsWith("/override", StringComparison.Ordinal)
                                  || l.TrimStart().StartsWith("/defer", StringComparison.Ordinal));

    private static int Report(GateOutcome? outcome, string? noneReason = null)
    {
        if (outcome is null) return Nothing(noneReason ?? "no review record for the current head yet; the review job will publish one");
        Console.WriteLine(outcome.Markdown);
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
            File.AppendAllText(summary, outcome.Markdown);
        return outcome.ExitCode;
    }

    private static void ReportApproval(ApprovalDecision decision)
    {
        Console.WriteLine(decision.Summary);
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
            File.AppendAllText(summary, decision.Summary);
    }

    private static int Nothing(string reason)
    {
        Console.WriteLine($"nothing to do: {reason}");
        return 0;
    }
}
