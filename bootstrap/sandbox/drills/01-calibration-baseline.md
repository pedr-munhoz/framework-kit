---
name: "Drill 1 — Calibration baseline"
about: First live calibration run over the seed cases
title: "Drill 1 — Calibration baseline"
labels: drill
---
**Goal:** measure the pinned review model against the five authored seed cases for the first time.

## Steps
1. Actions → **ai-review** → **Run workflow** on the default branch (this runs a full calibration).
2. Open the run's `calibration-report` artifact (`report.md`, `raw/`).

## Expected
- 5 cases × 3 runs. A *baseline*: nothing is compared yet, so the run cannot "regress".
- Ideally SPEC-002, CODE-003, CODE-010 and FW-002 pass (their plants found) and CODE-011 passes (nothing blocking).
- A seeded case that fails is either a weak case or a prompt gap. That is a finding, not a failure of the drill.

## Record
- [ ] What actually happened (link the check runs / comments)
- [ ] Tokens and cost, from the report or the review record
- [ ] Classification of anything surprising: **A** new work · **B** framework correction (open a PR against the kit) · **C** no action, with the reason
