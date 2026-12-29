# Framework kit tools (`fk`)

Check logic for the Solo Development Framework, in C#. This is gate code: a bug here silently loosens a gate, so changes to it need care. It has unit tests, script tests and an isolation probe, run in CI. It does not yet meet the framework's own rules for specs, mutation testing and required review.

## What is here

| Path | Purpose |
|---|---|
| `src/FrameworkKit.Review/Policy` | Reads `policy/review.yaml`; rejects moving model aliases |
| `src/FrameworkKit.Review/Prompts` | Loads prompt files; reads the version header and the closed rule catalog from the rule table |
| `src/FrameworkKit.Review/Inputs` | Review inputs as XML-tagged sections; `RequestBuilder` renders them (**shared by real PR reviews and calibration**); untrusted content cannot open or close a harness tag; oversized inputs are "not reviewable" without a model call |
| `src/FrameworkKit.Review/Model` | The two transports (Claude Code CLI on a subscription; Messages API over `HttpClient`, retrying 408/429/5xx/529), chosen per policy; replay client for offline tests |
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

## Model transports

`transport` in `policy/review.yaml` selects how the model is called. Reviews read it from the default branch, like the rest of the policy.

| | `claude-cli` | `api` (default when absent) |
|---|---|---|
| Credential | `CLAUDE_CODE_OAUTH_TOKEN` (from `claude setup-token`), or the machine's `claude` login | `ANTHROPIC_API_KEY` |
| Paid by | The subscription's usage limits | API billing |
| Pinned in the policy | `model`, `claude_cli.version`, `claude_cli.effort`, `max_output_tokens` | `model`, `max_output_tokens`, `temperature` |
| Retries | The CLI's own | The harness: 408, 429, 5xx |

How a `claude-cli` review runs:
- One `claude -p` call: the prompt file as system prompt, the rendered change on stdin, an empty working folder, with `--safe-mode`, no setting sources, no tools, no MCP servers and no session storage.
- With tools off the CLI would still read any file named as `@path` in its input, which a pull request controls. The harness switches the CLI's attachments off **and** puts a zero-width space before every `@` (removed again from the answer). `tools/tests/cli-isolation/probe.py` checks both against the real CLI and a local stand-in for the model; kit CI runs it. Run it before pinning a new CLI version: `python3 -I tools/tests/cli-isolation/probe.py --fk <path to the built FrameworkKit.Cli.dll>`.
- The CLI's environment is an allow-list. It receives the subscription token and never the GitHub token or an API key.
- The harness uses `claude` from `PATH` when it reports the pinned version; otherwise it installs `@anthropic-ai/claude-code@<version>` with npm into `FK_CLI_CACHE` (default: the local application data folder).
- No verdict (the check waits, as in an outage) unless the CLI succeeds in exactly one turn and reports usage of the pinned model only. A usage limit, an expired token, a timeout (10 minutes) or a failed install all end this way.

Differences from the `api` transport:
- The CLI adds its own short system text and an environment note (including the date) to the request. Both can change between CLI versions, which is why the version is pinned and a change is calibrated.
- `temperature` cannot be set.
- An answer longer than `max_output_tokens` makes the CLI continue or give up, and either way it is reported as no verdict. The hourly retry will not cure it: split the change, or raise the limit by PR.
- The `claude` options and switches used here are the CLI's, not a stable API contract. Before merging an upgrade, run the isolation probe against the new version and calibrate it. A project pinning a version the kit's CI has not probed is running it unchecked.

Local calibration uses your signed-in `claude`: `dotnet run --project tools/src/FrameworkKit.Cli -- calibrate --candidate . --out out`.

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
- model, parameters, transport, CLI version or effort changed → every case, compared;
- a prompt changed → that prompt's cases, compared (and a warning if its version was not bumped);
- a case new or changed while behavior is unchanged → candidate only; must pass or is reported as a known gap;
- a case removed → reported as a loosening.

Both configurations review the **candidate's** version of each case, so a comparison varies only the review behavior.

Outputs: `report.json` (machine-readable; passed to the framework-change review as `<calibration_results>`), `report.md` (PR comment and job summary), `raw/<label>/<case>/run<n>.json` (every review result).

## `fk review-event`

One entry point for every event of the review workflow; what to do per event is decided in C#:

| Event | Action |
|---|---|
| `pull_request_target` opened / synchronize / reopened / edited / ready_for_review | Publish `developer-approval` for the head (a new head starts unapproved); run the routed reviews; publish the `ai-review` check and the sticky comment |
| `pull_request_target` labeled / unlabeled; `issue_comment` with `/override` or `/defer` | Re-evaluate the gate from the stored record — no model call |
| `push` to the default branch | If the merged PR had a deferred review, re-review the merge commit (`ai-review-post-merge` check) |
| `issue_comment` with `/approve <sha>` or `/unapprove` | Re-evaluate the `developer-approval` check — no model call |
| `schedule` | Retry reviews whose service was unavailable: open PRs, and post-merge reviews on the last 30 default-branch commits |

Exit codes: 0 gate passes (or nothing to do), 1 blocked, 2 waiting on the service, 64 usage/configuration.

Rules the job enforces:
- **Policy and prompts come from the tip of the default branch, and only pull requests into it get required checks.** A PR cannot weaken the review it is reviewed by; a PR that changes them gets the framework-change review and calibration.
- **Line numbers:** changed files reach the reviewer with each line numbered; numbers copied into quoted evidence are removed before fingerprinting.
- **Kit version bumps:** when a PR moves the pinned kit version, the framework review also gets `<kit_changes>`, the difference between the two versions in the workflows and harness, read from the kit checkout.
- **Routing:** a file goes to every prompt whose `applies_to` matches its new or old path; unclaimed files go to the code review.
- **The record lives in the check run** written by the framework-bot App. Users cannot edit it, so overrides are applied to findings nobody can quietly remove.
- **Overrides:** `/override <12-hex fingerprint> <justification>` from `gate.developer_login` only, justification of at least `min_justification_chars`; G1 cannot be overridden; `not_reviewable` cannot be overridden. Fingerprint = rule + file + normalized quoted evidence (lines excluded); if the reviewer quotes differently later, the override stops applying and the gate asks again (fails closed).
- **Outage:** a review that cannot reach a verdict leaves the check failing ("waiting"); the first outage time is kept across retries. After `deferral_threshold_hours`, the `ai-review-deferred` label plus a `/defer <justification>` comment posted after the outage began defer it. Findings from reviews that did run still block. The merge commit is re-reviewed later without overrides or deferral.
- **Developer approval** (the second sign-off): a separate required check, `developer-approval`. Only `gate.developer_login` can approve, and the approval must name the commit: `/approve <full 40-character sha>` (the check prints the line to paste). A bare `/approve`, a prefix, an approval in an edited comment, or one naming an earlier commit, does not count, so a push the developer has not seen (for example by the AI agent) never inherits an approval. `/unapprove` withdraws it; the latest valid command wins.
- **The default branch's workflow and kit always run.** The caller triggers on `pull_request_target`, so a pull request that changes `ai-review.yml` or moves the kit pin is reviewed by the current version; the new one first runs after the merge.
- **Secrets** (the model credential and the bot key) belong to the `fk-review` environment, which only the default branch may use.
- **Broken kit on the default branch:** while the kit version pinned there does not build, no check can be written, including on the pull request that repins it. Disable the ruleset to merge the repin, then turn it back on.
- **Forks:** refused; the review jobs are skipped for fork PRs, so no secret is used.

## Known limits

- **Harness upgrades** cannot be compared live (both checkouts run with the same harness). Compare a new kit tag against the last weekly report with `--compare-to`. Cache keys include the harness version, so old results are never reused across versions.
- **Spending** is reported (token totals per run) but not capped. Set a limit at the provider, as the comment in `review.yaml` says.
- **The hourly retry is not hourly in practice.** GitHub starts scheduled runs late and skips some: on `framework-sandbox-3` they were 4 to 7.5 hours apart. A review that waited on an outage can stay waiting that long after the service returns; reopening the pull request or editing its description runs the review at once.
- The workflows build `fk` from the kit source at the pinned tag. Publishing it as a packaged tool is optional later.
- The broken-trunk protocol (automatic revert) is not part of this kit yet: Layer 4 tooling must treat a failing `ai-review-post-merge` check as a commit-deterministic failure.

## Building and testing

```
dotnet test tools/FrameworkKit.slnx
```
