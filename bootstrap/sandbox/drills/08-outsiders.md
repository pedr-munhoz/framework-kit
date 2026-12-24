---
name: "Drill 8 — Outsiders (optional, second account)"
about: Commands and fork PRs from another account are refused visibly
title: "Drill 8 — Outsiders (optional, second account)"
labels: drill
---
**Goal:** only the developer's account counts, and forks never get secrets.

## Steps
1. From a second GitHub account, on an open PR: comment `/approve <head sha>` and `/override <fingerprint> <justification>`.
2. From that account, fork the sandbox and open a PR.

## Expected
- Both commands are listed as ignored ("only @<developer> can …"); the checks do not change.
- The fork PR's `ai-review` run skips the review jobs (`pull_request_target` does not wait for approval), so the required checks stay missing.

## Record
- [ ] What actually happened (link the check runs / comments)
- [ ] Tokens and cost, from the report or the review record
- [ ] Classification of anything surprising: **A** new work · **B** framework correction (open a PR against the kit) · **C** no action, with the reason
