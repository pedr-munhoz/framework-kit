#!/usr/bin/env bash
# Shared helpers for the kit's bootstrap scripts. Sourced, not executed.
#
# Every command with a side effect goes through `run` (or `run_with_stdin` for secrets), so --dry-run
# prints exactly what would happen and never touches GitHub. Secrets are only ever passed on stdin,
# never as arguments, and are never printed.

DRY_RUN="${DRY_RUN:-0}"

log()  { printf '==> %s\n' "$*"; }
note() { printf '    %s\n' "$*"; }
warn() { printf 'WARNING: %s\n' "$*" >&2; }
die()  { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

dry() { [ "$DRY_RUN" = "1" ]; }

_quote() {
  local out="" a
  for a in "$@"; do out+="$(printf '%q' "$a") "; done
  printf '%s' "${out% }"
}

run() {
  if dry; then printf '+ %s\n' "$(_quote "$@")"; else "$@"; fi
}

# run_with_stdin <value> <command...> — feeds <value> on stdin; prints "[redacted]" in dry runs.
run_with_stdin() {
  local value="$1"; shift
  if dry; then printf '+ %s < [redacted]\n' "$(_quote "$@")"; else printf '%s' "$value" | "$@"; fi
}

# run_with_input_file <file> <command...> — like run, with stdin from a file (e.g. JSON payloads).
run_with_input_file() {
  local file="$1"; shift
  if dry; then printf '+ %s < %s\n' "$(_quote "$@")" "$(basename "$file")"; else "$@" < "$file"; fi
}

require_cmd() {
  local c
  for c in "$@"; do command -v "$c" >/dev/null 2>&1 || die "'$c' is required but not installed"; done
}

valid_repo_slug() { [[ "$1" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]]; }

# replace_in_file <file> <from> <to> — literal (not regex) replacement of every occurrence.
replace_in_file() {
  local file="$1" from="$2" to="$3" content
  content="$(cat "$file"; printf x)"
  content="${content%x}"
  content="${content//"$from"/"$to"}"
  printf '%s' "$content" > "$file"
}

# issue_number_by_title <repo> <exact title> — prints the number of the oldest open or closed issue with that title.
issue_number_by_title() {
  local repo="$1" title="$2"
  if dry; then printf '%s\n' "${FK_DRY_ISSUE_NUMBER:-1}"; return; fi
  gh issue list --repo "$repo" --state all --limit 200 --json number,title \
    --jq "[.[] | select(.title == \"$title\")] | sort_by(.number) | .[0].number // empty"
}
