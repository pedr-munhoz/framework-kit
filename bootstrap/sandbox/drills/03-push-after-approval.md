---
name: "Drill 3 — A push after approval resets it"
about: An approval never carries over to a commit the developer has not seen
title: "Drill 3 — A push after approval resets it"
labels: drill
---
**Goal:** prove that approvals are bound to one commit.

## Steps
1. Before merging drill 2's PR (or on a new PR from `run-drill.sh 02`): approve it with `/approve <sha>`.
2. `bootstrap/run-drill.sh 03 --repo <sandbox>` (pushes one more commit to the same branch).

## Expected
- The new head shows `developer-approval` failing again.
- Its summary notes that your earlier approval names a different commit and does not carry over.
- `ai-review` runs again for the new head.

## Record
- [ ] What actually happened (link the check runs / comments)
- [ ] Tokens and cost, from the report or the review record
- [ ] Classification of anything surprising: **A** new work · **B** framework correction (open a PR against the kit) · **C** no action, with the reason
