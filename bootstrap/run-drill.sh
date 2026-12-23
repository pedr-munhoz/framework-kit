#!/usr/bin/env bash
# run-drill.sh — open the branch and pull request for a sandbox drill (drills 02–07).
#
# Each drill lives in bootstrap/drills/NN/: drill.conf (branch, title, commit message, optional edit),
# body.md (PR description) and files/ (overlaid onto the repository at the same paths).
# Story numbers are looked up by title, so the drills work whatever numbers the sandbox's issues got.

set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=lib.sh
source "$SCRIPT_DIR/lib.sh"

usage() {
  cat <<'EOF'
Usage: run-drill.sh NN --repo OWNER/NAME [--model MODEL_ID] [--base BRANCH] [--dry-run]

  NN             drill number: 02, 03, 04, 05, 06 or 07 (01 and 08 are manual; see their issues)
  --repo         the sandbox repository
  --model        drill 07 only: the candidate model ID (exact, versioned)
  --base         base branch (default: main)
  --dry-run      print the commands; needs no GitHub login
EOF
}

DRILL="" REPO="" MODEL="" BASE="main"
while [ $# -gt 0 ]; do
  case "$1" in
    --repo) REPO="${2:-}"; shift 2 ;;
    --model) MODEL="${2:-}"; shift 2 ;;
    --base) BASE="${2:-}"; shift 2 ;;
    --dry-run) DRY_RUN=1; shift ;;
    -h|--help) usage; exit 0 ;;
    [0-9][0-9]) DRILL="$1"; shift ;;
    *) usage >&2; die "unknown argument: $1" ;;
  esac
done

DRILL_DIR="$SCRIPT_DIR/drills/$DRILL"
if [ -z "$DRILL" ] || [ ! -f "$DRILL_DIR/drill.conf" ]; then
  usage >&2
  die "unknown drill '${DRILL:-}' (have: $(find "$SCRIPT_DIR/drills" -mindepth 1 -maxdepth 1 -type d -printf '%f ' | tr -s ' '))"
fi
if [ -z "$REPO" ] || ! valid_repo_slug "$REPO"; then die "--repo OWNER/NAME is required"; fi

BRANCH="" EXISTING_BRANCH=0 OPEN_PR=1 TITLE="" COMMIT_MSG="" EDIT_FILE="" EDIT_FROM="" EDIT_TO="" EDIT_MODEL=0
# shellcheck source=/dev/null
source "$DRILL_DIR/drill.conf"
[ -n "$BRANCH" ] && [ -n "$COMMIT_MSG" ] || die "$DRILL_DIR/drill.conf must set BRANCH and COMMIT_MSG"
if [ "$EDIT_MODEL" = "1" ]; then
  [ -n "$MODEL" ] || die "drill $DRILL needs --model <candidate model ID>"
  [[ "$MODEL" =~ ^[A-Za-z0-9._:-]+$ ]] || die "--model has unexpected characters"
fi

require_cmd git
if ! dry; then
  require_cmd gh
  gh auth status >/dev/null 2>&1 || die "gh is not logged in: run 'gh auth login' first"
fi

LOGIN="${FK_DRY_LOGIN:-developer}"
dry || LOGIN="$(gh api user --jq .login)"

# Story numbers, by title (same table the bootstrap used).
declare -A STORIES=()
while IFS=$'\t' read -r token title _; do
  [ -n "$token" ] || continue
  n="$(issue_number_by_title "$REPO" "$title")"
  [ -n "$n" ] || die "story issue '$title' not found in $REPO; was the sandbox bootstrapped?"
  STORIES["$token"]="$n"
done < "$SCRIPT_DIR/sandbox/stories.tsv"

WORK="$(mktemp -d "${TMPDIR:-/tmp}/fk-drill-XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

# The PR body, with story numbers filled in.
BODY_FILE="$WORK/body.md"
if [ -f "$DRILL_DIR/body.md" ]; then cp "$DRILL_DIR/body.md" "$BODY_FILE"; else : > "$BODY_FILE"; fi
for token in "${!STORIES[@]}"; do replace_in_file "$BODY_FILE" "$token" "${STORIES[$token]}"; done

log "Drill $DRILL on $REPO (branch $BRANCH)"
CLONE="$WORK/repo"
run gh repo clone "$REPO" "$CLONE" -- -q
if dry; then mkdir -p "$CLONE"; fi
cd "$CLONE"

if [ "$EXISTING_BRANCH" = "1" ]; then
  run git checkout -q "$BRANCH"
else
  # A drill can be run again (drill 6 reuses drill 2): pick a fresh branch name if this one exists.
  if ! dry && git ls-remote --exit-code --heads origin "$BRANCH" >/dev/null 2>&1; then
    stamped="$BRANCH-$(date +%Y%m%d%H%M%S)"
    BRANCH="$stamped" n=1
    # The stamp is to the second, so a quick second run can find it taken too.
    while git ls-remote --exit-code --heads origin "$BRANCH" >/dev/null 2>&1; do
      n=$((n + 1)); BRANCH="$stamped-$n"
    done
    note "branch exists; using $BRANCH"
  fi
  run git checkout -q -b "$BRANCH" "origin/$BASE"
fi

if [ -d "$DRILL_DIR/files" ]; then
  while IFS= read -r -d '' f; do
    rel="${f#"$DRILL_DIR/files/"}"
    note "overlay $rel"
    run mkdir -p "$(dirname "$rel")"
    run cp "$f" "$rel"
  done < <(find "$DRILL_DIR/files" -type f -print0 | sort -z)
fi

if [ -n "$EDIT_FILE" ]; then
  note "edit $EDIT_FILE: '$EDIT_FROM' → '$EDIT_TO'"
  if ! dry; then
    grep -qF -- "$EDIT_FROM" "$EDIT_FILE" || die "'$EDIT_FROM' not found in $EDIT_FILE"
    replace_in_file "$EDIT_FILE" "$EDIT_FROM" "$EDIT_TO"
  fi
fi

if [ "$EDIT_MODEL" = "1" ]; then
  note "edit policy/review.yaml: model → $MODEL"
  if ! dry; then
    current="$(grep -E '^model:' policy/review.yaml | head -1)"
    [ -n "$current" ] || die "no 'model:' line in policy/review.yaml"
    replace_in_file policy/review.yaml "$current" "model: $MODEL   # candidate under evaluation (drill 7)"
  fi
fi

if ! dry; then
  for token in "${!STORIES[@]}"; do
    while IFS= read -r -d '' f; do replace_in_file "$f" "$token" "${STORIES[$token]}"; done \
      < <(git ls-files -z -m -o --exclude-standard)
  done
fi

run git add -A
# Run again after its merge, a drill's files already match the base: add a marker line so there is a commit.
if ! dry && [ "$EXISTING_BRANCH" != "1" ] && git diff --cached --quiet; then
  marker_file="$(find "$DRILL_DIR/files" -type f -name '*.cs' -print 2>/dev/null | sort | head -1)"
  [ -n "$marker_file" ] || die "drill $DRILL changes nothing on origin/$BASE"
  marker_file="${marker_file#"$DRILL_DIR/files/"}"
  printf '\n// drill %s run again: %s\n' "$DRILL" "$(date +%Y%m%d%H%M%S)" >> "$marker_file"
  note "files already match origin/$BASE; added a marker line to $marker_file"
  run git add -A
fi
run git -c "user.name=$LOGIN" -c "user.email=$LOGIN@users.noreply.github.com" commit -q -m "$COMMIT_MSG"
run git push -q -u origin "$BRANCH"

if [ "$OPEN_PR" = "1" ]; then
  run gh pr create --repo "$REPO" --base "$BASE" --head "$BRANCH" --title "$TITLE" --body-file "$BODY_FILE"
else
  note "pushed a new commit to $BRANCH; its PR re-runs the checks"
fi
log "Done. Follow the drill's issue for what to check."
