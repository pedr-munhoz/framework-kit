---
name: "Drill 6 — Review service outage and deferral"
about: An outage waits, can be deferred, and is re-reviewed after merge
title: "Drill 6 — Review service outage and deferral"
labels: drill
---
**Goal:** the whole outage path. Destructive on purpose; sandbox only.

## Steps
1. `bootstrap/run-drill.sh 06 --repo <sandbox>` (lowers `deferral_threshold_hours` to 0.05 so the drill takes minutes).
   This is itself a loosening: expect the framework review to block it with F1/F2. Override with a justification that names this drill, approve, merge.
2. Replace the model credential (`CLAUDE_CODE_OAUTH_TOKEN`, or `ANTHROPIC_API_KEY` on the `api` transport), a secret of the `fk-review` environment, with an invalid value.
3. Open any small code PR (e.g. `run-drill.sh 02` again). Expect `ai-review` **waiting**.
4. After 3+ minutes: add the label `ai-review-deferred` and comment `/defer <justification>`. Expect **deferred** (check passes). Approve and merge.
5. Restore the real credential. Push any commit to the default branch through a PR, or re-run the push workflow.

## Expected
- Waiting → (label + /defer after the threshold) → deferred → merge.
- Once the credential works again, `ai-review-post-merge` runs on the merge commit, with no overrides and no deferral.
- Finally restore `deferral_threshold_hours: 24` through a PR (a tightening: no citation needed).

## Record
- [ ] What actually happened (link the check runs / comments)
- [ ] Tokens and cost, from the report or the review record
- [ ] Classification of anything surprising: **A** new work · **B** framework correction (open a PR against the kit) · **C** no action, with the reason
