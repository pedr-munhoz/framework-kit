#!/usr/bin/env bash
# bootstrap-sandbox.sh — set up a public repository that runs the framework kit's gates: a sandbox, or with
# --project a real project seeded from its own files and stories.
#
# Order matters and is deliberate:
#   1. preflight (inputs, tools, gh login, the kit tag exists)
#   2. create the repository (public)
#   3. the "fk-review" environment (default branch only), its secrets, the App ID variable and the Actions
#      policy for pull_request_target — before the first push, so the first workflow run can authenticate
#   4. labels and the story issues (their numbers are written into the seed's specs and maps)
#   5. seed commit pushed directly to the default branch — before protection, because reviews read
#      policy and prompts from a PR's base commit, so the base must already contain them
#   6. Actions settings (read-only default token; approval for fork PR workflows)
#   7. the branch rulesets (required bot-written checks, no direct pushes, no required approving reviews;
#      only the developer may merge)
#   8. drill tracking issues (sandbox only)
#
# Re-running with --reuse is safe: it never rewrites the default branch once it exists (from then on,
# changes go through PRs), updates the ruleset in place, and skips issues that already exist.

set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=lib.sh
source "$SCRIPT_DIR/lib.sh"

RULESET_NAME="framework-gates"
MERGE_RULESET_NAME="developer-merges"
ENVIRONMENT="fk-review"       # holds the secrets; review.yml and calibration.yml name it
POLICY_NAME="framework-review"
REQUIRED_CHECKS=(ai-review developer-approval review-calibration)

usage() {
  cat <<'EOF'
Usage: bootstrap-sandbox.sh --repo OWNER/NAME --kit-repo OWNER/framework-kit --app-id ID --private-key FILE [options]

Required
  --repo OWNER/NAME        repository to create (public)
  --kit-repo OWNER/NAME    the framework kit repository (must already have --kit-ref pushed)
  --app-id ID              framework-bot GitHub App ID
  --private-key FILE       framework-bot private key (.pem)

Options
  --kit-ref REF            kit tag the repository's workflows pin (default: v0.3.1)
  --kit-dir DIR            local kit checkout to seed from (default: this script's kit)
  --project DIR            set up a real project instead of a sandbox. DIR holds seed/ (the project's first
                           files) and stories.tsv (its first issues); no sample app, no drills
  --description TEXT       repository description
  --developer LOGIN        the only account whose /approve, /override and /defer count (default: your gh login)
  --branch NAME            default branch (default: main)
  --reuse                  allow an existing repository (idempotent re-run)
  --no-drill-issues        do not open the drill tracking issues
  --yes                    do not pause for the App installation confirmation
  --keep-workdir           keep the temporary seed folder (printed at the end)
  --dry-run                print every command instead of running it; needs no GitHub login
  -h, --help               this help

The model credential follows the kit policy's transport:
  claude-cli  CLAUDE_CODE_OAUTH_TOKEN, a Claude subscription token from 'claude setup-token'
  api         ANTHROPIC_API_KEY
It is read from that variable, or prompted for (input hidden). It is passed to GitHub on stdin only and
never printed.
EOF
}

REPO="" KIT_REPO="" KIT_REF="v0.3.1" APP_ID="" KIT_PIN="" PRIVATE_KEY="" DEVELOPER="" BRANCH="main"
KIT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
DESCRIPTION_SET=0 REUSE=0 DRILL_ISSUES=1 YES=0 KEEP_WORKDIR=0
PROJECT_DIR="" SEED_DIR="" STORIES_FILE="" KIND="sandbox"
DESCRIPTION="Short-lived sandbox for the Solo Development Framework kit"

while [ $# -gt 0 ]; do
  case "$1" in
    --repo) REPO="${2:-}"; shift 2 ;;
    --kit-repo) KIT_REPO="${2:-}"; shift 2 ;;
    --kit-ref) KIT_REF="${2:-}"; shift 2 ;;
    --kit-dir) KIT_DIR="${2:-}"; shift 2 ;;
    --project) PROJECT_DIR="${2:-}"; KIND="project"; shift 2 ;;
    --description) DESCRIPTION="${2:-}"; DESCRIPTION_SET=1; shift 2 ;;
    --app-id) APP_ID="${2:-}"; shift 2 ;;
    --private-key) PRIVATE_KEY="${2:-}"; shift 2 ;;
    --developer) DEVELOPER="${2:-}"; shift 2 ;;
    --branch) BRANCH="${2:-}"; shift 2 ;;
    --reuse) REUSE=1; shift ;;
    --no-drill-issues) DRILL_ISSUES=0; shift ;;
    --yes) YES=1; shift ;;
    --keep-workdir) KEEP_WORKDIR=1; shift ;;
    --dry-run) DRY_RUN=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; die "unknown option: $1" ;;
  esac
done

# --- 1. preflight -------------------------------------------------------------------------------

SECRET_NAME="" SECRET_VALUE=""
read_model_secret() {
  local label
  if grep -qE "^transport:[[:space:]]*[\"']?claude-cli[\"']?([[:space:]]|\$)" "$KIT_DIR/policy/review.yaml"; then
    SECRET_NAME="CLAUDE_CODE_OAUTH_TOKEN" label="Claude subscription token from 'claude setup-token'"
  else
    SECRET_NAME="ANTHROPIC_API_KEY" label="Anthropic API key"
  fi
  SECRET_VALUE="${!SECRET_NAME:-}"
  if [ -z "$SECRET_VALUE" ]; then
    if dry; then
      SECRET_VALUE="dry-run-placeholder"
    elif [ -t 0 ]; then
      read -r -s -p "$label (input hidden): " SECRET_VALUE; echo
    fi
  fi
  [ -n "$SECRET_VALUE" ] || die "set $SECRET_NAME or run interactively to be prompted"
  [[ "$SECRET_VALUE" != *[[:space:]]* ]] || die "$SECRET_NAME contains spaces or line breaks; paste it as one line"
  if [ "$SECRET_NAME" = "CLAUDE_CODE_OAUTH_TOKEN" ] && [[ "$SECRET_VALUE" == sk-ant-api* ]]; then
    die "CLAUDE_CODE_OAUTH_TOKEN holds an API key; use the token printed by 'claude setup-token'"
  fi
}

# The kit's own files (policy/review.yaml, prompts, calibration, the review workflow) always come from the kit.
check_project_dir() {
  local path token rest
  [ -d "$PROJECT_DIR/seed" ] || die "--project needs a folder with seed/ in it: ${PROJECT_DIR:-<none>}"
  [ -f "$PROJECT_DIR/stories.tsv" ] || die "--project folder has no stories.tsv: $PROJECT_DIR"
  for path in policy/review.yaml prompts calibration .github/workflows/ai-review.yml .git; do
    [ ! -e "$PROJECT_DIR/seed/$path" ] || die "the project's seed/ must not contain $path"
  done
  while IFS=$'\t' read -r token rest || [ -n "$token" ]; do
    [ -n "$token" ] || continue
    [[ "$token" =~ ^__STORY_[A-Z]+__$ && "$rest" == *$'\t'* ]] \
      || die "stories.tsv: each line is __STORY_NAME__<tab>title<tab>body; got '$token'"
  done < "$PROJECT_DIR/stories.tsv"
}

preflight() {
  log "Preflight"
  if [ -z "$REPO" ] || ! valid_repo_slug "$REPO"; then die "--repo OWNER/NAME is required"; fi
  if [ -z "$KIT_REPO" ] || ! valid_repo_slug "$KIT_REPO"; then die "--kit-repo OWNER/NAME is required"; fi
  [[ "$APP_ID" =~ ^[0-9]+$ ]] || die "--app-id must be the numeric App ID"
  [[ "$BRANCH" =~ ^[A-Za-z0-9._/-]+$ ]] || die "--branch has unexpected characters"
  [[ "$KIT_REF" =~ ^[A-Za-z0-9._/-]+$ ]] || die "--kit-ref has unexpected characters"
  [ -f "$PRIVATE_KEY" ] || die "--private-key file not found: ${PRIVATE_KEY:-<none>}"
  grep -q -- "-----BEGIN" "$PRIVATE_KEY" || die "--private-key does not look like a PEM private key"

  local need sandbox_needs=(bootstrap/sandbox/seed bootstrap/sandbox/stories.tsv bootstrap/sandbox/drills)
  SEED_DIR="$KIT_DIR/bootstrap/sandbox/seed" STORIES_FILE="$KIT_DIR/bootstrap/sandbox/stories.tsv"
  if [ "$KIND" = "project" ]; then
    check_project_dir
    sandbox_needs=() DRILL_ISSUES=0
    SEED_DIR="$PROJECT_DIR/seed" STORIES_FILE="$PROJECT_DIR/stories.tsv"
    [ "$DESCRIPTION_SET" = "1" ] || DESCRIPTION=""
  fi
  for need in policy/review.yaml prompts calibration/cases template/.github/workflows/ai-review.yml \
              "${sandbox_needs[@]}"; do
    [ -e "$KIT_DIR/$need" ] || die "kit folder is missing $need (--kit-dir $KIT_DIR)"
  done

  require_cmd git
  if ! dry; then
    require_cmd gh
    gh auth status >/dev/null 2>&1 || die "gh is not logged in: run 'gh auth login' first"
    local sha
    sha="$(gh api "repos/$KIT_REPO/commits/$KIT_REF" --jq .sha 2>/dev/null)" \
      || die "kit ref $KIT_REF not found in $KIT_REPO: push the kit and tag it first"
    # A tag can be moved, and the bot key is exposed to whatever it points at: pin the commit.
    if [[ "$sha" =~ ^[0-9a-f]{40}$ ]]; then KIT_PIN="$sha # $KIT_REF"; fi
  fi

  if [ -z "$DEVELOPER" ]; then
    if dry; then DEVELOPER="${FK_DRY_LOGIN:-developer}"; else DEVELOPER="$(gh api user --jq .login)"; fi
  fi
  [[ "$DEVELOPER" =~ ^[A-Za-z0-9-]+$ ]] || die "developer login '$DEVELOPER' is not a valid GitHub login"
  [[ "$DEVELOPER" == *"[bot]"* ]] && die "the developer cannot be a bot account"

  read_model_secret

  note "$(printf '%-10s' "$KIND:") $REPO (branch $BRANCH)"
  note "kit:       $KIT_REPO@$KIT_REF (seeded from $KIT_DIR)"
  note "developer: $DEVELOPER"
  note "bot App:   $APP_ID"
}

# --- 2. repository ------------------------------------------------------------------------------

create_repo() {
  log "Repository"
  local exists=1
  if dry; then exists="${FK_DRY_REPO_EXISTS:-1}"; else gh repo view "$REPO" >/dev/null 2>&1 && exists=0; fi
  if [ "$exists" = "0" ]; then
    [ "$REUSE" = "1" ] || die "$REPO already exists; pass --reuse to continue setting it up"
    note "$REPO exists; reusing it"
  else
    run gh repo create "$REPO" --public --disable-wiki \
      --description "$DESCRIPTION"
  fi
}

# --- 3. secrets -----------------------------------------------------------------------------------

# An existing default branch is never rewritten. If its workflow predates the environment, moving the
# secrets would leave it without them.
check_existing_workflow() {
  local branch_found=1 content
  if dry; then return; fi
  gh api "repos/$REPO/branches/$BRANCH" >/dev/null 2>&1 && branch_found=0
  [ "$branch_found" = "0" ] || return 0
  content="$(gh api -H "Accept: application/vnd.github.raw+json" \
    "repos/$REPO/contents/.github/workflows/ai-review.yml?ref=$BRANCH")" \
    || die "could not read .github/workflows/ai-review.yml on $BRANCH"
  grep -q "^  pull_request_target:" <<< "$content" \
    || die "ai-review.yml on $BRANCH is from an older kit; update it first (bootstrap/README.md, 'Updating an older sandbox')"
}

set_environment() {
  log "Environment '$ENVIRONMENT' (only $BRANCH may use it)"
  local file branches=""
  [ -n "$WORKDIR" ] || WORKDIR="$(mktemp -d "${TMPDIR:-/tmp}/fk-sandbox-XXXXXX")"
  file="$WORKDIR/environment.json"
  printf '{"deployment_branch_policy":{"protected_branches":false,"custom_branch_policies":true}}\n' > "$file"
  run_with_input_file "$file" gh api --method PUT "repos/$REPO/environments/$ENVIRONMENT" --input -
  if ! dry; then
    branches="$(gh api "repos/$REPO/environments/$ENVIRONMENT/deployment-branch-policies" --jq '.branch_policies[].name')"
  fi
  if [ -z "$branches" ]; then
    run gh api --method POST "repos/$REPO/environments/$ENVIRONMENT/deployment-branch-policies" -f name="$BRANCH"
  elif [ "$branches" != "$BRANCH" ]; then
    die "environment '$ENVIRONMENT' allows other refs than $BRANCH; remove them in the repository settings"
  fi
}

set_secrets() {
  log "Secrets and variables"
  run_with_stdin "$SECRET_VALUE" gh secret set "$SECRET_NAME" --env "$ENVIRONMENT" --repo "$REPO"
  run_with_input_file "$PRIVATE_KEY" gh secret set FRAMEWORK_BOT_PRIVATE_KEY --env "$ENVIRONMENT" --repo "$REPO"
  run gh variable set FRAMEWORK_BOT_APP_ID --repo "$REPO" --body "$APP_ID"

  # A repository secret of the same name would be readable from any branch.
  local existing="" name
  if ! dry; then existing="$(gh api "repos/$REPO/actions/secrets" --jq '.secrets[].name')"; fi
  for name in CLAUDE_CODE_OAUTH_TOKEN ANTHROPIC_API_KEY FRAMEWORK_BOT_PRIVATE_KEY; do
    if grep -qx "$name" <<< "$existing"; then
      run gh secret delete "$name" --repo "$REPO"
      note "removed the repository secret $name"
    fi
  done
}

# Public repositories block pull_request_target unless a policy allows it. The policy restricts the named
# file to the listed events, so it must list every event the workflow uses.
policy_json() {
  cat <<EOF
{
  "name": "$POLICY_NAME",
  "enforcement": "active",
  "conditions": { "workflow_path": { "include": [".github/workflows/ai-review.yml"], "exclude": [] } },
  "rules": [
    { "type": "restrict_action_events",
      "parameters": { "allowed_events": ["pull_request_target", "issue_comment", "push", "schedule", "workflow_dispatch"] } }
  ]
}
EOF
}

apply_policy() {
  log "Actions policy '$POLICY_NAME' (allows pull_request_target for ai-review.yml)"
  local file id=""
  [ -n "$WORKDIR" ] || WORKDIR="$(mktemp -d "${TMPDIR:-/tmp}/fk-sandbox-XXXXXX")"
  file="$WORKDIR/policy.json"
  policy_json > "$file"
  if ! dry; then
    id="$(gh api "repos/$REPO/actions/policies" --jq ".policies[] | select(.name == \"$POLICY_NAME\") | .id")"
  fi
  if [ -n "$id" ]; then
    run_with_input_file "$file" gh api --method PUT "repos/$REPO/actions/policies/$id" --input -
  else
    run_with_input_file "$file" gh api --method POST "repos/$REPO/actions/policies" --input -
  fi
}

# --- 4. labels and stories --------------------------------------------------------------------------

create_labels() {
  log "Labels"
  run gh label create ai-review-deferred --repo "$REPO" --force --color B60205 \
    --description "AI review deferred during a service outage (needs /defer)"
  run gh label create story --repo "$REPO" --force --color 0E8A16 --description "A DoR story"
  [ "$KIND" = "project" ] || run gh label create drill --repo "$REPO" --force --color 5319E7 --description "Sandbox drill"
  run gh label create framework --repo "$REPO" --force --color 1D76DB --description "Framework rules and tooling"
  run gh label create environment-driven --repo "$REPO" --force --color FBCA04 \
    --description "Finding caused by the environment, not a commit"
}

declare -A STORY_NUMBERS=()
create_stories() {
  log "Story issues"
  local token title body number dry_number="${FK_DRY_ISSUE_NUMBER:-1}"
  while IFS=$'\t' read -r token title body || [ -n "$token" ]; do
    [ -n "$token" ] || continue
    number="$(issue_number_by_title "$REPO" "$title")"
    if [ -n "$number" ] && ! dry; then
      note "#$number $title (exists)"
    else
      if dry; then
        number="$dry_number" dry_number=$((dry_number + 1))
        run gh issue create --repo "$REPO" --title "$title" --label story --body "$(printf '%b' "$body")"
      else
        local url
        url="$(gh issue create --repo "$REPO" --title "$title" --label story --body "$(printf '%b' "$body")")"
        number="${url##*/}"
      fi
      note "#$number $title"
    fi
    STORY_NUMBERS["$token"]="$number"
  done < "$STORIES_FILE"
}

# --- 5. seed commit ---------------------------------------------------------------------------------

WORKDIR=""
cleanup() { if [ -n "$WORKDIR" ] && [ "$KEEP_WORKDIR" != "1" ]; then rm -rf "$WORKDIR"; fi; }
trap cleanup EXIT

build_seed() {
  [ -n "$WORKDIR" ] || WORKDIR="$(mktemp -d "${TMPDIR:-/tmp}/fk-sandbox-XXXXXX")"
  local seed="$WORKDIR/seed"
  mkdir -p "$seed/.github/workflows"

  cp -R "$KIT_DIR/policy" "$KIT_DIR/prompts" "$KIT_DIR/calibration" "$seed/"
  cp -R "$SEED_DIR/." "$seed/"
  cp "$KIT_DIR/template/.github/workflows/ai-review.yml" "$seed/.github/workflows/ai-review.yml"
  if [ "$KIND" = "sandbox" ]; then
    mkdir -p "$seed/.github/ISSUE_TEMPLATE"
    cp "$KIT_DIR/bootstrap/sandbox/drills/"*.md "$seed/.github/ISSUE_TEMPLATE/"
  fi

  replace_in_file "$seed/.github/workflows/ai-review.yml" "__KIT_REPOSITORY__" "$KIT_REPO"
  replace_in_file "$seed/.github/workflows/ai-review.yml" "__KIT_REF__" "${KIT_PIN:-$KIT_REF}"
  replace_in_file "$seed/.github/workflows/ai-review.yml" "__DEFAULT_BRANCH__" "$BRANCH"
  replace_in_file "$seed/policy/review.yaml" "developer_login: OWNER" "developer_login: $DEVELOPER"

  local token f dir numbered=()
  for dir in maps specs .github/ISSUE_TEMPLATE; do
    if [ -d "$seed/$dir" ]; then numbered+=("$seed/$dir"); fi
  done
  [ "${#numbered[@]}" -gt 0 ] || numbered=("$seed/.github")
  for token in "${!STORY_NUMBERS[@]}"; do
    while IFS= read -r -d '' f; do
      replace_in_file "$f" "$token" "${STORY_NUMBERS[$token]}"
    done < <(find "${numbered[@]}" -type f -print0)
  done

  local left
  left="$(grep -rnE '__KIT_REPOSITORY__|__KIT_REF__|__DEFAULT_BRANCH__|__STORY_[A-Z]+__|developer_login: OWNER' "$seed" || true)"
  [ -z "$left" ] || die "unreplaced placeholders in the seed:"$'\n'"$left"
}

push_seed() {
  log "Seed commit on $BRANCH"
  local has_branch=1
  if dry; then has_branch="${FK_DRY_BRANCH_EXISTS:-1}"; else gh api "repos/$REPO/branches/$BRANCH" >/dev/null 2>&1 && has_branch=0; fi
  if [ "$has_branch" = "0" ]; then
    note "$BRANCH already exists; not touching it (from now on, changes go through pull requests)"
    return
  fi

  build_seed   # not in a subshell: it sets WORKDIR, and a failure must stop the script
  local seed="$WORKDIR/seed"
  note "seed prepared in $seed"
  if [ "$YES" != "1" ] && ! dry; then
    printf '\nInstall the framework-bot App on %s now (App settings → Install App → only this repository).\n' "$REPO"
    read -r -p "Press Enter when it is installed (the first workflow run needs it)... " _
  fi

  ( cd "$seed"
    run git init -q -b "$BRANCH"
    run git add -A
    run git -c "user.name=$DEVELOPER" -c "user.email=$DEVELOPER@users.noreply.github.com" \
      commit -q -m "chore: seed $KIND from framework kit $KIT_REF"
    # FK_TEST_REMOTE_URL lets the script's own tests push to a local bare repository instead of GitHub.
    run git remote add origin "${FK_TEST_REMOTE_URL:-https://github.com/$REPO.git}"
    if ! dry; then gh auth setup-git >/dev/null; fi
    run git push -q -u origin "$BRANCH"
  )
  if [ "$BRANCH" != "main" ]; then run gh repo edit "$REPO" --default-branch "$BRANCH"; fi
}

# --- 6. Actions settings ----------------------------------------------------------------------------

actions_settings() {
  log "Actions settings"
  run gh api --method PUT "repos/$REPO/actions/permissions/workflow" \
    -f default_workflow_permissions=read -F can_approve_pull_request_reviews=false
  if ! run gh api --method PUT "repos/$REPO/actions/permissions/fork-pr-contributor-approval" \
        -f approval_policy=all_external_contributors 2>/dev/null; then
    warn "could not set fork PR approval by API; set it by hand:"
    warn "  Settings → Actions → General → 'Require approval for all external contributors'"
  fi
}

# --- 7. ruleset ---------------------------------------------------------------------------------------

ruleset_json() {
  local checks="" c
  for c in "${REQUIRED_CHECKS[@]}"; do
    checks+="${checks:+,}{\"context\":\"$c\",\"integration_id\":$APP_ID}"
  done
  cat <<EOF
{
  "name": "$RULESET_NAME",
  "target": "branch",
  "enforcement": "active",
  "bypass_actors": [],
  "conditions": { "ref_name": { "include": ["~DEFAULT_BRANCH"], "exclude": [] } },
  "rules": [
    { "type": "deletion" },
    { "type": "non_fast_forward" },
    { "type": "pull_request",
      "parameters": {
        "allowed_merge_methods": ["merge", "squash"],
        "required_approving_review_count": 0,
        "dismiss_stale_reviews_on_push": false,
        "require_code_owner_review": false,
        "require_last_push_approval": false,
        "required_review_thread_resolution": false
      } },
    { "type": "required_status_checks",
      "parameters": {
        "strict_required_status_checks_policy": false,
        "do_not_enforce_on_create": false,
        "required_status_checks": [ $checks ]
      } }
  ]
}
EOF
}

# A separate ruleset, because a bypass covers every rule of its ruleset: nobody may bypass the checks above.
merge_ruleset_json() {   # merge_ruleset_json <developer's numeric account ID>
  cat <<EOF
{
  "name": "$MERGE_RULESET_NAME",
  "target": "branch",
  "enforcement": "active",
  "bypass_actors": [ { "actor_id": $1, "actor_type": "User", "bypass_mode": "pull_request" } ],
  "conditions": { "ref_name": { "include": ["~DEFAULT_BRANCH"], "exclude": [] } },
  "rules": [ { "type": "update" } ]
}
EOF
}

put_ruleset() {   # put_ruleset <name> <json file> — updates the ruleset of that name, or creates it
  local name="$1" file="$2" id=""
  log "Ruleset '$name' on the default branch"
  if dry; then id="${FK_DRY_RULESET_ID:-}"; else
    id="$(gh api "repos/$REPO/rulesets" --jq ".[] | select(.name == \"$name\") | .id")"
  fi
  if [ -n "$id" ]; then
    run_with_input_file "$file" gh api --method PUT "repos/$REPO/rulesets/$id" --input -
    note "updated ruleset $id"
  else
    run_with_input_file "$file" gh api --method POST "repos/$REPO/rulesets" --input -
    note "created ruleset"
  fi
}

apply_rulesets() {
  local developer_id
  [ -n "$WORKDIR" ] || WORKDIR="$(mktemp -d "${TMPDIR:-/tmp}/fk-sandbox-XXXXXX")"
  ruleset_json > "$WORKDIR/ruleset.json"
  put_ruleset "$RULESET_NAME" "$WORKDIR/ruleset.json"
  note "required checks (source: App $APP_ID): ${REQUIRED_CHECKS[*]}"

  if dry; then developer_id=1; else developer_id="$(gh api "users/$DEVELOPER" --jq .id)"; fi
  [[ "$developer_id" =~ ^[0-9]+$ ]] || die "could not look up the account ID of '$DEVELOPER'"
  merge_ruleset_json "$developer_id" > "$WORKDIR/merge-ruleset.json"
  put_ruleset "$MERGE_RULESET_NAME" "$WORKDIR/merge-ruleset.json"
  note "only $DEVELOPER can merge; GitHub labels that button 'Bypass rules and merge'"
}

# --- 8. drill issues ------------------------------------------------------------------------------------

open_drill_issues() {
  [ "$DRILL_ISSUES" = "1" ] || return 0
  log "Drill issues"
  local f title body number token
  for f in "$KIT_DIR/bootstrap/sandbox/drills/"*.md; do
    title="$(awk -F': ' '/^title:/ { sub(/^title: */, ""); gsub(/^"|"$/, ""); print; exit }' "$f")"
    body="$(awk 'BEGIN { n = 0 } /^---$/ { n++; next } n >= 2 { print }' "$f")"
    for token in "${!STORY_NUMBERS[@]}"; do body="${body//"$token"/"${STORY_NUMBERS[$token]}"}"; done
    number="$(issue_number_by_title "$REPO" "$title")"
    if [ -n "$number" ] && ! dry; then note "#$number $title (exists)"; continue; fi
    run gh issue create --repo "$REPO" --title "$title" --label drill --body "$body"
  done
}

summary() {
  log "Done"
  note "Next:"
  note "  1. Confirm the framework-bot App is installed on $REPO."
  note "  2. Calibration baseline (drill 1): Actions → ai-review → Run workflow. It calls the model for every case."
  [ "$KIND" = "project" ] || note "  3. Work through the drill issues in order; bootstrap/run-drill.sh opens the PR for drills 2–7."
  if [ "$KEEP_WORKDIR" = "1" ] && [ -n "$WORKDIR" ]; then note "  seed kept in $WORKDIR"; fi
}

preflight
create_repo
check_existing_workflow
set_environment
set_secrets
apply_policy
create_labels
create_stories
push_seed
actions_settings
apply_rulesets
open_drill_issues
summary
