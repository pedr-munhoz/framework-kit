# Framework kit tools (`fk`)

Check logic for the Solo Development Framework, in C#. This is gate code: a bug here silently loosens a gate, so it is developed under the framework's own rules (specs, unit tests, mutation testing, required review).

## What is here

| Path | Purpose |
|---|---|
| `src/FrameworkKit.Review/Policy` | Reads `policy/review.yaml`; rejects moving model aliases |
| `src/FrameworkKit.Review/Prompts` | Loads prompt files; reads the version header and the closed rule catalog from the rule table |
| `src/FrameworkKit.Review/Inputs` | Review inputs as XML-tagged sections; `RequestBuilder` renders them (**shared by real PR reviews and calibration**); untrusted content cannot open or close a harness tag; oversized inputs are "not reviewable" without a model call |
| `src/FrameworkKit.Review/Model` | Messages API client over `HttpClient` (retries on 408/429/5xx/529; never retries 4xx); replay client for offline tests |
| `src/FrameworkKit.Review/Output` | Strict output parser; the gate computes the verdict from findings and never trusts the model's `verdict` |
| `src/FrameworkKit.Review/Reviewer.cs` | One review: render → call → parse, retrying once on invalid output, then **errored** |
| `src/FrameworkKit.Review/Calibration` | Case loading, scope planning, scoring (bipartite matching), runner with cache, report |
| `src/FrameworkKit.Review/Routing` | Path globs and the prompt router (every changed file gets at least the code review) |
| `src/FrameworkKit.Review/Git` | Read-only git access (changed files, diff, commits, file at revision); never runs repository code |
| `src/FrameworkKit.Review/Pr` | PR context and the per-prompt input builder, with marked excerpts for large files |
| `src/FrameworkKit.Review/Gate` | Fingerprints, `/override` and `/defer` commands, gate evaluation, the review record kept in the bot's check run, the PR review service |
| `src/FrameworkKit.Review/GitHub` | Minimal GitHub REST client (check runs, comments, PRs, issues) |
| `src/FrameworkKit.Cli` | `fk calibrate` and `fk review-event` (packed as a dotnet tool named `fk`) |
| `tests/FrameworkKit.Review.Tests` | xUnit tests, including end-to-end runs over the real seed cases with recorded responses |

## `fk calibrate`

```
fk calibrate --candidate <repo-root> --out <dir> [--current <repo-root> | --compare-to <report.json>]
             [--scope auto|all] [--prompt <key>]... [--case <id>]... [--cache <dir>] [--replay <dir>]
```

| Exit code | Meaning |
|---|---|
| 0 | ok |
| 1 | regression: a case the reference passes, the candidate fails or is unstable |
| 2 | errored: the measurement is incomplete (service unavailable, unusable output); never a pass or a fail |
| 64 | usage or configuration error |

Scope (`--scope auto`, the default with `--current`) is decided by diffing the two checkouts:
- model or parameters changed → every case, compared;
- a prompt changed → that prompt's cases, compared (and a warning if its version was not bumped);
- a case new or changed while behavior is unchanged → candidate only; must pass or is reported as a known gap;
- a case removed → reported as a loosening.

Both configurations review the **candidate's** version of each case, so a comparison varies only the review behavior.

Outputs: `report.json` (machine-readable; passed to the framework-change review as `<calibration_results>`), `report.md` (PR comment and job summary), `raw/<label>/<case>/run<n>.json` (every review result).

## `fk review-event`

One entry point for every event of the review workflow; what to do per event is decided in C#:

| Event | Action |
|---|---|
| `pull_request` opened / synchronize / reopened / edited / ready_for_review | Publish `developer-approval` for the head (a new head starts unapproved); run the routed reviews; publish the `ai-review` check and the sticky comment |
| `pull_request` labeled / unlabeled; `issue_comment` with `/override` or `/defer` | Re-evaluate the gate from the stored record — no model call |
| `push` to the default branch | If the merged PR had a deferred review, re-review the merge commit (`ai-review-post-merge` check) |
| `issue_comment` with `/approve <sha>` or `/unapprove` | Re-evaluate the `developer-approval` check — no model call |
| `schedule` | Retry reviews whose service was unavailable: open PRs, and post-merge reviews on the last 30 default-branch commits |

Exit codes: 0 gate passes (or nothing to do), 1 blocked, 2 waiting on the service, 64 usage/configuration.

Rules the job enforces:
- **Policy and prompts come from the PR's base commit.** A PR cannot weaken the review it is reviewed by; a PR that changes them gets the framework-change review and calibration.
- **Routing:** a file goes to every prompt whose `applies_to` matches its new or old path; unclaimed files go to the code review.
- **The record lives in the check run** written by the framework-bot App. Users cannot edit it, so overrides are applied to findings nobody can quietly remove.
- **Overrides:** `/override <12-hex fingerprint> <justification>` from `gate.developer_login` only, justification of at least `min_justification_chars`; G1 cannot be overridden; `not_reviewable` cannot be overridden. Fingerprint = rule + file + normalized quoted evidence (lines excluded); if the reviewer quotes differently later, the override stops applying and the gate asks again (fails closed).
- **Outage:** a review that cannot reach a verdict leaves the check failing ("waiting"); the first outage time is kept across retries. After `deferral_threshold_hours`, the `ai-review-deferred` label plus a `/defer <justification>` comment posted after the outage began defer it. Findings from reviews that did run still block. The merge commit is re-reviewed later without overrides or deferral.
- **Developer approval** (the second sign-off): a separate required check, `developer-approval`. Only `gate.developer_login` can approve, and the approval must name the commit: `/approve <sha prefix, 7–40 hex>`. A bare `/approve`, or one naming an earlier commit, does not count, so a push the developer has not seen (for example by the AI agent) never inherits an approval. `/unapprove` withdraws it; the latest valid command wins.
- **Forks:** refused; the workflow never runs with secrets for fork PRs.

## Known limits

- **Harness upgrades** cannot be compared live (both checkouts run with the same harness). Compare a new kit tag against the last weekly report with `--compare-to`. Cache keys include the harness version, so old results are never reused across versions.
- **Spend caps** in `review.yaml` are reported (token totals) but not yet enforced across runs; enforcement needs persisted monthly totals.
- The workflows build `fk` from the kit source at the pinned tag. Publishing it as a packaged tool is optional later.
- The broken-trunk protocol (automatic revert) is not part of this kit yet: Layer 4 tooling must treat a failing `ai-review-post-merge` check as a commit-deterministic failure.

## Building and testing

```
dotnet test tools/FrameworkKit.slnx
```
