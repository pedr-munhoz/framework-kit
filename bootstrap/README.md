# Bootstrap

Scripts that set up repositories to run the kit's gates. `bootstrap-sandbox.sh` sets up a **sandbox**, used to run the kit against live GitHub and the live model, or a **real project** (`--project`).

## Before you run it (manual, needs your accounts)

1. The kit repository exists on GitHub, contains this kit, and has the tag you will pin (e.g. `v0.3.1`).
2. The model credential for the policy's `transport`:
   - `claude-cli` (the kit default): a token from `claude setup-token`, run on your machine while signed in to your Claude subscription. It is valid for one year. Keep paid extra usage turned off: the subscription's usage limit is then the spending cap.
   - `api`: an Anthropic API key with a **hard spend limit** set in the Console.
3. The **framework-bot** GitHub App, created on your account:
   - permissions: Checks read/write, Pull requests read/write, Issues read/write, Contents read, Metadata read;
   - no webhook;
   - note its **App ID** and download a **private key** (`.pem`).
4. `gh auth login` done, with a token that can create repositories and manage settings.
5. The AI agent has its **own credential without admin access** ([agent/README.md](agent/README.md) sets one up). Whoever can change the repository's settings can change the gates.

## `bootstrap-sandbox.sh`

```bash
bootstrap/bootstrap-sandbox.sh \
  --repo you/framework-sandbox \
  --kit-repo you/framework-kit --kit-ref v0.3.1 \
  --app-id 123456 --private-key ~/Downloads/framework-bot.private-key.pem
```

It prompts for the credential with input hidden, or reads it from `CLAUDE_CODE_OAUTH_TOKEN` / `ANTHROPIC_API_KEY`. Prefer the prompt: it keeps the value out of your shell history.

Try it first with `--dry-run`: it prints every command, needs no login, and with `--keep-workdir` leaves the prepared seed for inspection.

### A real project

```bash
bootstrap/bootstrap-sandbox.sh --project ~/my-project-setup --description "What it is" \
  --repo you/my-project --kit-repo you/framework-kit \
  --app-id 123456 --private-key ~/path/to/framework-bot.private-key.pem
```

`--project` takes a folder, kept outside the kit, with:

- `seed/`: the project's first files, such as its README, `maps/` and `policy/protected-paths.yaml`. The kit adds its own `policy/review.yaml`, `prompts/`, `calibration/` and `ai-review.yml`, so the folder must not contain them.
- `stories.tsv`: its first issues, one per line, as `__STORY_NAME__`, title and body separated by tabs (`\n` in the body is a line break). The same token in `maps/` or `specs/` becomes the issue's number.

It opens no drills. Every file in `seed/` is published, so check the folder first with `--dry-run --keep-workdir`.

### What it does, in this order


| Step | Why this order |
|---|---|
| Preflight: inputs, `gh` login, the kit tag exists | Fails before changing anything |
| Create the public repository | — |
| Environment `fk-review`, usable only by the default branch | Holds the secrets |
| Environment secrets (`CLAUDE_CODE_OAUTH_TOKEN` or `ANTHROPIC_API_KEY`, and `FRAMEWORK_BOT_PRIVATE_KEY`) and variable `FRAMEWORK_BOT_APP_ID`; repository secrets of those names are removed | Before the first push, so the first workflow run can authenticate. Secrets go on stdin only and are never printed |
| Actions policy `framework-review` | Public repositories block `pull_request_target` without it. It lists every event `ai-review.yml` uses: add any new trigger to both |
| Labels and the story issues | Their numbers are written into the seed's specs (`# Traceability: #N`) and maps |
| Pause: install the framework-bot App on the repository | The App installation cannot be scripted; `--yes` skips the pause |
| Seed commit pushed straight to the default branch | Before protection: reviews read policy and prompts from the default branch, so it must contain them |
| Actions settings: read-only default token; approval required for all fork PR workflows | If the fork-approval API call fails, the script prints the manual step |
| Ruleset `framework-gates` | Requires the bot-written checks `ai-review`, `developer-approval`, `review-calibration` (source: the App); blocks deletion and force pushes; requires PRs, merged by merge commit or squash (no rebase merges); **no** required approving reviews; no bypass actors |
| Ruleset `developer-merges` | Only the developer's account can update the default branch, and only through a PR, so the agent cannot merge even an approved one. Your merge button reads **Bypass rules and merge**: the bypass covers this ruleset only, never the required checks |
| Drill tracking issues (sandbox only) | One per drill, labelled `drill` |

Re-running with `--reuse` is safe: it never rewrites the default branch once it exists, updates the rulesets and the policy in place and skips issues that already exist.

### Updating an older sandbox

A sandbox whose `ai-review.yml` still triggers on `pull_request` has to move by hand, once. The pull request that updates the workflow gets no required checks, so:

1. Disable the `framework-gates` ruleset.
2. Merge a change that replaces `ai-review.yml` with the current template, pinned to a kit version that matches it.
3. Run `bootstrap-sandbox.sh --reuse`. It creates the environment and policy, moves the secrets and turns the ruleset back on.

### Other secrets, and optional hardening

A secret stored on the repository can be read by a workflow on any branch. Keep a project's own secrets, such as deploy keys, in environments limited to the branches that need them.

Optionally, also give the agent's credential no **Workflows** permission. The kit does not check this. The cost: you push every change under `.github/workflows/` yourself, including kit version bumps and the project's own CI and deploy workflows.

## `run-drill.sh`

```bash
bootstrap/run-drill.sh 02 --repo you/framework-sandbox
bootstrap/run-drill.sh 07 --repo you/framework-sandbox --model <candidate exact model ID>
```

Opens the branch and PR for drills 02–07 from `drills/NN/` (`drill.conf`, `body.md`, `files/`). Story numbers are looked up by title. Re-running a drill uses a fresh branch name. Drills 01 and 08 are manual; their issues say how.

| Drill | What it proves |
|---|---|
| 01 | Calibration baseline against the live model (manual: Run workflow) |
| 02 | A clean PR passes `ai-review`; `developer-approval` waits for `/approve <sha>` |
| 03 | A push after approval resets it |
| 04 | The live reviewer finds the planted C1 bug and the G1 manipulation; G1 cannot be overridden |
| 05 | The framework-change review sees through a "tidy-up" that loosens a gate |
| 06 | Outage → waiting → deferral → post-merge re-review once the service returns |
| 07 | A model change produces a current-vs-candidate calibration comparison |
| 08 | Commands and fork PRs from another account are refused (manual, second account) |

## Tests

`bash bootstrap/tests/run-tests.sh` runs both scripts in dry-run mode, and in real mode against a fake `gh` (`tests/fakebin/gh`) and a local bare git repository standing in for GitHub. It checks, among other things, that the model credential reaches GitHub on stdin exactly and appears in no argument and no output; that secrets are set before the first push, on the environment only; the environment's branch rule and the policy's events; the ruleset payload; idempotent re-runs; the refusals; and every drill's branch and PR body. The kit's CI runs these tests and shellcheck on every push.
