---
name: "Drill 7 — Review model change"
about: Changing the pinned model triggers a current-vs-candidate calibration
title: "Drill 7 — Review model change"
labels: drill
---
**Goal:** see the comparison report and the framework review's rule F4 work together.

## Steps
1. `bootstrap/run-drill.sh 07 --repo <sandbox> --model <candidate exact model ID>`.
2. Read the `review-calibration` check and the calibration report comment. Close without merging unless you mean to switch.

## Expected
- All cases run for both models (5 × 3 × 2 calls).
- `review-calibration` fails on any case the current model passes and the candidate does not.
- The framework review reports the change (F7 self-protection; F4 if results regress) and receives the report.

## Record
- [ ] What actually happened (link the check runs / comments)
- [ ] Tokens and cost, from the report or the review record
- [ ] Classification of anything surprising: **A** new work · **B** framework correction (open a PR against the kit) · **C** no action, with the reason
