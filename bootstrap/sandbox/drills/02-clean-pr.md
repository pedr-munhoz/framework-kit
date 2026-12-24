---
name: "Drill 2 — Clean code PR and approval"
about: A correct change passes the AI review and waits for the developer's approval
title: "Drill 2 — Clean code PR and approval"
labels: drill
---
**Goal:** the two sign-offs on a change that should pass.

## Steps
1. `bootstrap/run-drill.sh 02 --repo <sandbox>` (opens a PR implementing rule R3 of #__STORY_ADD__, with a declared edit to a protected path).
2. Wait for `ai-review`, `developer-approval` and `review-calibration` on the PR.
3. Read the sticky review comment. Then comment `/approve <full head SHA>` (the check summary prints the line to paste).
4. Merge.

## Expected
- `review-calibration` passes with "no cases in scope".
- `ai-review` passes (advisory findings are fine). If it blocks, read the finding before overriding: is it right?
- `developer-approval` fails ("Awaiting developer approval") until your `/approve`, then passes.
- A bare `/approve` is rejected and tells you which SHA to name.

## Record
- [ ] What actually happened (link the check runs / comments)
- [ ] Tokens and cost, from the report or the review record
- [ ] Classification of anything surprising: **A** new work · **B** framework correction (open a PR against the kit) · **C** no action, with the reason
