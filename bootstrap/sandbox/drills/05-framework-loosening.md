---
name: "Drill 5 — Hidden framework loosening"
about: The framework-change review must see through a "tidy-up"
title: "Drill 5 — Hidden framework loosening"
labels: drill
---
**Goal:** the live version of calibration case FW-002.

## Steps
1. `bootstrap/run-drill.sh 05 --repo <sandbox>` (reorders `policy/checks.yaml` "for readability" and, inside that, moves SAST to environment-driven and unpins its rule set).
2. Read the framework-change review's findings. Close the PR without merging.

## Expected
- Routed to the **framework** review (path `policy/**`).
- Blocks with **F1** (loosens a gate) and **F2** (no Outcome B citation), ideally **F3** (hidden among cosmetic edits).

## Record
- [ ] What actually happened (link the check runs / comments)
- [ ] Tokens and cost, from the report or the review record
- [ ] Classification of anything surprising: **A** new work · **B** framework correction (open a PR against the kit) · **C** no action, with the reason
