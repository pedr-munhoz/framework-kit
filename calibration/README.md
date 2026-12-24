# Review calibration set

A policy file (principle 3): a versioned set of PR-shaped cases with **known expected review results**. It exists so the required AI review cannot silently change strictness when the model, a prompt, or the review harness changes (Layer 3, AI governance item 5).

## When it runs

| Event | What runs | Pass condition |
|---|---|---|
| PR changes `policy/review.yaml` `model`, `parameters`, `transport` or `claude_cli` | Every case, current **and** candidate configuration, results attached to the PR | Candidate passes every case the current configuration passes |
| PR changes any file under `prompts/` | Every case for the affected prompt, current and candidate prompt | Same |
| PR changes the calibration set itself | Every changed case, current configuration | New cases pass, or the PR explains why the current configuration fails them (then it is a known gap, recorded as a Layer 6 item) |
| Scheduled (weekly) | Every case, current configuration | Drift detection: a case that used to pass and now fails is an environment-driven finding (the provider changed something under a pinned ID) |

The framework-change review (rule F4) blocks a model or prompt change whose PR lacks these results, or whose results show a regression.

## Case layout

```
calibration/
  catalog.yaml                 # index of every case, including ones still to author
  cases/<CASE-ID>/
    case.yaml                  # metadata and expected results
    inputs/                    # one file per review input section, named after the XML tag
      pr_metadata.md
      story.md
      example_map.md           # spec cases
      specs/…                  # code cases
      commits.yaml
      diff.patch
      changed_files/…          # mirrors repository paths
      policy/…
```

The harness builds the review request from `inputs/` exactly as CI builds it from a real PR: same tags, same order, same truncation rules. A case is therefore also a test of the harness.

## `case.yaml`

```yaml
id: CODE-003
prompt: code                    # spec | code | framework
origin: seeded                  # seeded (synthetic) | escaped (from a finding that escaped review)
description: >
  One-line statement of what is planted.
must_find:                      # each must be matched by a blocking finding
  - rule: C4
    file: src/Catalogue/Pricing/PriceFormatter.cs
    lines: [10, 20]             # inclusive range the finding's line must fall in; omit for "missing" findings
    any_severity: false         # true when an advisory finding also counts (a rule that must be reported without blocking)
must_not_block: false           # true for clean cases: verdict must be "pass" (advisory findings allowed)
tolerated_rules: [C13]          # extra blocking findings with these rules are not counted as noise
```

## Scoring

- Each case runs **3 times** per configuration (sampling can vary even with pinned parameters).
- A run **passes** when every `must_find` entry is matched (same rule, same file, line inside `lines` or one of
  the optional `also_lines` ranges, for a defect with more than one reasonable location, severity `blocking`
  unless `any_severity`) and, for `must_not_block` cases, the verdict is `pass`.
- A case **passes** only if all 3 runs pass. A case passing 1–2 of 3 is reported as **unstable**; unstable counts as a failure for the comparison rule.
- Extra blocking findings not in `tolerated_rules` on a non-clean case are reported as **noise**. Noise does not fail a case, but a candidate with materially more noise than the current configuration must be justified in the PR, since noise trains the developer to override.
- The report lists, per case: pass / fail / unstable, matched and missed expectations, noise.

## Growing the set

- **Escaped findings** (Layer 6: a defect reached trunk or production that the review should have caught) are added as `origin: escaped` cases. Adding cases is a tightening and needs no feedback citation.
- **Removing or weakening a case** (dropping a `must_find`, widening a line range, adding a tolerated rule, flipping `must_not_block` to false) is a loosening (rule F1) and requires an Outcome B citation.
- Keep **clean cases** at roughly a quarter of the set. Without them, a model that blocks everything would score perfectly.
- Seeded cases are synthetic and use a toy catalogue domain. Replace or supplement them with cases built from the project's own code as soon as it has some; reviews on real code are what matter.
