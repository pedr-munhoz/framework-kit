#!/usr/bin/env bash
# Tests for the bootstrap scripts: dry runs, and real runs against a fake gh and a local bare git remote.
# A developer's identity overrides would replace the ones the tests expect.
unset GIT_AUTHOR_NAME GIT_AUTHOR_EMAIL GIT_AUTHOR_DATE GIT_COMMITTER_NAME GIT_COMMITTER_EMAIL GIT_COMMITTER_DATE
set -uo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BOOT="$HERE/.."
PASS=0 FAIL=0
SECRET="sk-ant-oat01-THIS-MUST-NEVER-BE-PRINTED"
API_KEY="sk-ant-api03-NOT-USED-BY-THE-CLI-TRANSPORT"

ok()   { PASS=$((PASS + 1)); printf '  ok   %s\n' "$1"; }
fail() { FAIL=$((FAIL + 1)); printf '  FAIL %s\n' "$1"; [ -n "${2:-}" ] && printf '       %s\n' "$2"; }
check() { local name="$1"; shift; if "$@"; then ok "$name"; else fail "$name"; fi; }
contains() { grep -qF -- "$2" "$1"; }
lacks() { ! grep -qF -- "$2" "$1"; }

T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
openssl genrsa -out "$T/key.pem" 2048 2>/dev/null || printf -- '-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----\n' > "$T/key.pem"
printf 'not a key\n' > "$T/bad.pem"

new_env() {   # fresh fake GitHub: state dir, log, bare remote
  E="$T/env-$1"; mkdir -p "$E"
  export FAKE_GH_LOG="$E/gh.log" FAKE_GH_STATE="$E/state" FAKE_REMOTE="$E/remote.git"
  : > "$FAKE_GH_LOG"
  git init -q --bare -b main "$FAKE_REMOTE"
  export FK_TEST_REMOTE_URL="$FAKE_REMOTE"
  unset FAKE_REPO_EXISTS FAKE_BRANCH_EXISTS FAKE_RULESET_ID FAKE_FORK_API FAKE_KIT_REF_EXISTS
  unset FAKE_REPO_SECRETS FAKE_ENV_BRANCHES FAKE_WORKFLOW_TRIGGER FAKE_POLICY_ID
}

boot() {   # boot <out-file> [extra args...] — runs the bootstrap with the fake gh first on PATH
  local out="$1"; shift
  PATH="$HERE/fakebin:$PATH" GIT_CONFIG_GLOBAL=/dev/null ANTHROPIC_API_KEY="$API_KEY" CLAUDE_CODE_OAUTH_TOKEN="$SECRET" \
    bash "$BOOT/bootstrap-sandbox.sh" --repo dev/sandbox --kit-repo dev/framework-kit --kit-ref v0.2.0 \
    --app-id 123456 --private-key "$T/key.pem" --yes "$@" > "$out" 2>&1
}

echo "bootstrap-sandbox: dry run"
new_env dry
boot "$T/dry.out" --dry-run --keep-workdir; code=$?
check "dry run succeeds" [ "$code" = 0 ]
check "dry run creates a public repo" contains "$T/dry.out" "+ gh repo create dev/sandbox --public"
check "dry run sets the subscription token via stdin" contains "$T/dry.out" "+ gh secret set CLAUDE_CODE_OAUTH_TOKEN --env fk-review --repo dev/sandbox < [redacted]"
check "dry run never prints the token" lacks "$T/dry.out" "$SECRET"
check "dry run does not set an API key" lacks "$T/dry.out" "secret set ANTHROPIC_API_KEY"
check "dry run creates the ruleset" contains "$T/dry.out" "+ gh api --method POST repos/dev/sandbox/rulesets --input - < ruleset.json"
check "dry run opens 8 drill issues" [ "$(grep -c -- '--label drill' "$T/dry.out")" = 8 ]
check "dry run makes no gh calls at all" [ ! -s "$FAKE_GH_LOG" ]
SEED="$(sed -n 's/^    seed prepared in //p' "$T/dry.out")"
check "seed folder kept" [ -d "$SEED" ]
check "seed: developer login written" contains "$SEED/policy/review.yaml" "developer_login: developer"
check "seed: workflow pins the kit" contains "$SEED/.github/workflows/ai-review.yml" "uses: dev/framework-kit/.github/workflows/review.yml@v0.2.0"
check "seed: workflow watches the default branch" contains "$SEED/.github/workflows/ai-review.yml" "branches: [main]"
check "seed: story numbers in specs" contains "$SEED/specs/catalogue/list_books.feature" "# Traceability: #2"
check "seed: story numbers in maps" contains "$SEED/maps/add-a-book.md" "Story: #1"
check "seed: no placeholders left" bash -c "! grep -rqE '__[A-Z_]+__|developer_login: OWNER' '$SEED'"
check "seed: 8 drill issue templates" [ "$(find "$SEED/.github/ISSUE_TEMPLATE" -name '*.md' | wc -l)" = 8 ]
check "seed: kit calibration cases included" [ -f "$SEED/calibration/cases/CODE-010/case.yaml" ]

echo "bootstrap-sandbox: default kit ref"
# The script seeds policy, prompts and cases from this checkout, so its default tag must be this harness.
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$BOOT/../tools/Directory.Build.props")"
check "the harness version is readable" [ -n "$VERSION" ]
new_env default-ref
PATH="$HERE/fakebin:$PATH" bash "$BOOT/bootstrap-sandbox.sh" --repo dev/sandbox --kit-repo dev/framework-kit \
  --app-id 123456 --private-key "$T/key.pem" --yes --dry-run --keep-workdir > "$T/default.out" 2>&1; code=$?
check "dry run without --kit-ref succeeds" [ "$code" = 0 ]
DEFAULT_SEED="$(sed -n 's/^    seed prepared in //p' "$T/default.out")"
check "default kit ref matches the harness version (v$VERSION)" \
  contains "$DEFAULT_SEED/.github/workflows/ai-review.yml" "uses: dev/framework-kit/.github/workflows/review.yml@v$VERSION"
check "usage names the same default" \
  bash -c "bash '$BOOT/bootstrap-sandbox.sh' --help | grep -qF -- '(default: v$VERSION)'"

PINNED="0123456789abcdef0123456789abcdef01234567"
new_env pinned
export FAKE_KIT_SHA="$PINNED"
boot "$T/pinned.out"; code=$?
unset FAKE_KIT_SHA
check "a run with a resolvable tag succeeds" [ "$code" = 0 ] || cat "$T/pinned.out"
check "  ...and pins the workflows to its commit" bash -c "git --git-dir='$FAKE_REMOTE' show main:.github/workflows/ai-review.yml | grep -q 'review.yml@$PINNED # v0.2.0'"
echo "bootstrap-sandbox: real run against fake GitHub"
new_env real
boot "$T/real.out"; code=$?
check "real run succeeds" [ "$code" = 0 ] || cat "$T/real.out"
check "token reached GitHub on stdin, exactly" [ "$(cat "$FAKE_GH_STATE/secret-token")" = "$SECRET" ]
check "token never appears in any gh argument" lacks "$FAKE_GH_LOG" "$SECRET"
check "token never printed" lacks "$T/real.out" "$SECRET"
check "an API key in the environment is not uploaded" [ ! -e "$FAKE_GH_STATE/secret-anthropic" ]
check "private key sent on stdin" cmp -s "$FAKE_GH_STATE/secret-private-key" "$T/key.pem"
check "secrets are set before any issue is created" bash -c "[ \$(grep -n 'secret set' '$FAKE_GH_LOG' | head -1 | cut -d: -f1) -lt \$(grep -n 'issue create' '$FAKE_GH_LOG' | head -1 | cut -d: -f1) ]"
check "both secrets are environment secrets" [ "$(grep -c '^secret set .* --env fk-review ' "$FAKE_GH_LOG")" = 2 ]
check "no secret is set on the repository" bash -c "! grep '^secret set' '$FAKE_GH_LOG' | grep -qv -- '--env fk-review'"
check "the environment exists before its secrets" bash -c "[ \$(grep -n 'environments/fk-review' '$FAKE_GH_LOG' | head -1 | cut -d: -f1) -lt \$(grep -n '^secret set' '$FAKE_GH_LOG' | head -1 | cut -d: -f1) ]"
check "only the default branch may use the environment" contains "$FAKE_GH_LOG" "environments/fk-review/deployment-branch-policies -f name=main"
check "environment uses a custom branch list" python3 -c "import json; assert json.load(open('$FAKE_GH_STATE/environment.json'))['deployment_branch_policy'] == {'protected_branches': False, 'custom_branch_policies': True}"
check "policy lists exactly the workflow's events" python3 - "$FAKE_GH_STATE/policy.json" "$BOOT/../template/.github/workflows/ai-review.yml" <<'PY'
import json, re, sys
policy = json.load(open(sys.argv[1]))
block = re.search(r"^on:\n(.*?)^permissions:", open(sys.argv[2]).read(), re.M | re.S).group(1)
events = set(re.findall(r"^  ([a-z_]+):", block, re.M))
assert set(policy["rules"][0]["parameters"]["allowed_events"]) == events, events
assert policy["conditions"]["workflow_path"]["include"] == [".github/workflows/ai-review.yml"]
PY
check "seed commit pushed to main" bash -c "git --git-dir='$FAKE_REMOTE' log --oneline main | grep -q 'seed sandbox from framework kit v0.2.0'"
check "seed commit authored by the developer" bash -c "[ \"\$(git --git-dir='$FAKE_REMOTE' log -1 --format=%an main)\" = dev ]"
check "seeded policy names the developer" bash -c "git --git-dir='$FAKE_REMOTE' show main:policy/review.yaml | grep -q 'developer_login: dev'"
RS="$FAKE_GH_STATE/ruleset-framework-gates.json"
check "ruleset JSON is valid" python3 -c "import json,sys; json.load(open('$RS'))"
check "ruleset requires the three bot checks from the App" python3 - "$RS" <<'PY'
import json, sys
r = json.load(open(sys.argv[1]))
rules = {x["type"]: x.get("parameters", {}) for x in r["rules"]}
checks = rules["required_status_checks"]["required_status_checks"]
assert sorted(c["context"] for c in checks) == ["ai-review", "developer-approval", "review-calibration"], checks
assert all(c["integration_id"] == 123456 for c in checks), checks
assert rules["pull_request"]["required_approving_review_count"] == 0
assert sorted(rules["pull_request"]["allowed_merge_methods"]) == ["merge", "squash"]
assert r["bypass_actors"] == [] and r["enforcement"] == "active"
assert {"deletion", "non_fast_forward"} <= rules.keys()
PY
check "only the developer may update the branch, and only through a PR" python3 - "$FAKE_GH_STATE/ruleset-developer-merges.json" <<'PY'
import json, sys
r = json.load(open(sys.argv[1]))
assert r["rules"] == [{"type": "update"}] and r["enforcement"] == "active"
assert r["bypass_actors"] == [{"actor_id": 4242, "actor_type": "User", "bypass_mode": "pull_request"}]
assert r["conditions"]["ref_name"]["include"] == ["~DEFAULT_BRANCH"]
PY
check "two stories then eight drills were opened" [ "$(wc -l < "$FAKE_GH_STATE/issues")" = 10 ]

echo "bootstrap-sandbox: re-run with --reuse"
export FAKE_REPO_EXISTS=1 FAKE_BRANCH_EXISTS=1 FAKE_RULESET_ID=77 FAKE_POLICY_ID=88 FAKE_ENV_BRANCHES=main
export FAKE_REPO_SECRETS=$'FRAMEWORK_BOT_PRIVATE_KEY\nOTHER_SECRET\n'
: > "$FAKE_GH_LOG"
boot "$T/reuse.out" --reuse; code=$?
check "re-run succeeds" [ "$code" = 0 ] || cat "$T/reuse.out"
check "re-run does not push to the default branch" [ "$(git --git-dir="$FAKE_REMOTE" rev-list --count main)" = 1 ]
check "re-run updates the existing ruleset" contains "$FAKE_GH_LOG" "api --method PUT repos/dev/sandbox/rulesets/77 --input -"
check "re-run creates no duplicate issues" [ "$(wc -l < "$FAKE_GH_STATE/issues")" = 10 ]
check "re-run says it leaves the branch alone" contains "$T/reuse.out" "not touching it"
check "re-run updates the existing policy" contains "$FAKE_GH_LOG" "api --method PUT repos/dev/sandbox/actions/policies/88 --input -"
check "re-run removes a repository copy of the key" contains "$FAKE_GH_LOG" "secret delete FRAMEWORK_BOT_PRIVATE_KEY --repo dev/sandbox"
check "re-run removes no other secret" [ "$(grep -c '^secret delete' "$FAKE_GH_LOG")" = 1 ]
check "re-run does not add the branch twice" lacks "$FAKE_GH_LOG" "deployment-branch-policies -f"

: > "$FAKE_GH_LOG"
export FAKE_WORKFLOW_TRIGGER=pull_request
boot "$T/old.out" --reuse; check "an older workflow on the branch is refused" [ $? != 0 ]
check "  ...before any secret is changed" bash -c "! grep -qE '^secret (set|delete)' '$FAKE_GH_LOG'"
unset FAKE_WORKFLOW_TRIGGER
export FAKE_ENV_BRANCHES=$'main\nfeature/*\n'
boot "$T/wide.out" --reuse; check "an environment open to other branches is refused" [ $? != 0 ]
check "  ...before any secret is set" bash -c "! grep -qE '^secret (set|delete)' '$FAKE_GH_LOG'"
unset FAKE_ENV_BRANCHES

echo "bootstrap-sandbox: a kit on the api transport"
new_env api
API_KIT="$T/api-kit"; mkdir -p "$API_KIT"
cp -R "$BOOT/../policy" "$BOOT/../prompts" "$BOOT/../calibration" "$BOOT/../template" "$API_KIT/"
mkdir -p "$API_KIT/bootstrap"; cp -R "$BOOT/sandbox" "$API_KIT/bootstrap/"
sed 's/^transport: claude-cli$/transport: api/' "$BOOT/../policy/review.yaml" > "$API_KIT/policy/review.yaml"
check "the test policy really uses the api transport" grep -qx "transport: api" "$API_KIT/policy/review.yaml"
boot "$T/api.out" --kit-dir "$API_KIT"; code=$?
check "api kit: run succeeds" [ "$code" = 0 ] || cat "$T/api.out"
check "api kit: the API key reaches GitHub on stdin, exactly" [ "$(cat "$FAKE_GH_STATE/secret-anthropic")" = "$API_KEY" ]
check "api kit: no subscription token is uploaded" [ ! -e "$FAKE_GH_STATE/secret-token" ]
check "api kit: the API key never appears in a gh argument or the output" bash -c "! grep -qF -- '$API_KEY' '$FAKE_GH_LOG' '$T/api.out'"

echo "bootstrap-sandbox: --project"
PROJ="$T/project"; mkdir -p "$PROJ/seed/maps" "$PROJ/seed/policy"
printf '# My project\n' > "$PROJ/seed/README.md"
printf 'Story: #__STORY_ONE__\n' > "$PROJ/seed/maps/one.md"
printf 'Story: #__STORY_TWO__\n' > "$PROJ/seed/maps/two.md"
printf 'version: 1\nprotected: []\n' > "$PROJ/seed/policy/protected-paths.yaml"
# No newline at the end: the last story must not be lost.
printf '__STORY_ONE__\tFirst story\tBody one\\nline two\n__STORY_TWO__\tSecond story\tBody two' > "$PROJ/stories.tsv"
new_env project-dry
boot "$T/pdry.out" --project "$PROJ" --dry-run; code=$?
check "project dry run succeeds" [ "$code" = 0 ] || cat "$T/pdry.out"
check "project dry run makes no gh calls" [ ! -s "$FAKE_GH_LOG" ]
new_env project
boot "$T/proj.out" --project "$PROJ" --description "A real project"; code=$?
check "project run succeeds" [ "$code" = 0 ] || cat "$T/proj.out"
check "project: only its own stories are opened" [ "$(cut -f2 "$FAKE_GH_STATE/issues" | paste -sd,)" = "First story,Second story" ]
check "project: the description is its own" contains "$FAKE_GH_LOG" "--description A real project"
check "project: no drill label" lacks "$FAKE_GH_LOG" "label create drill"
check "project: story numbers in maps" [ "$(git --git-dir="$FAKE_REMOTE" show main:maps/two.md)" = "Story: #2" ]
git --git-dir="$FAKE_REMOTE" ls-tree -r --name-only main > "$T/proj.files"
check "project: no sample app, sandbox map or drill" bash -c "! grep -E '^src/|^maps/(add|list)-|ISSUE_TEMPLATE' '$T/proj.files'"
check "project: has the kit's policy, prompts, cases and workflow" bash -c "for f in policy/review.yaml prompts/code-review.md calibration/cases/CODE-010/case.yaml .github/workflows/ai-review.yml; do grep -qx \"\$f\" '$T/proj.files' || exit 1; done"
check "project: both rulesets are created" bash -c "[ -e '$FAKE_GH_STATE/ruleset-framework-gates.json' ] && [ -e '$FAKE_GH_STATE/ruleset-developer-merges.json' ]"
new_env project-refuse
boot "$T/p1.out" --project "$T/none"; check "a missing project folder is refused" [ $? != 0 ]
mkdir -p "$PROJ/seed/prompts"
boot "$T/p2.out" --project "$PROJ"; check "a seed that replaces kit files is refused" [ $? != 0 ]
check "  ...and names the path" contains "$T/p2.out" "must not contain prompts"
rmdir "$PROJ/seed/prompts"
printf 'First story\tBody\n' > "$PROJ/stories.tsv"
boot "$T/p3.out" --project "$PROJ"; check "a malformed stories.tsv is refused" [ $? != 0 ]
check "refusals change nothing" bash -c "! grep -qE '^(repo create|secret|issue)' '$FAKE_GH_LOG'"

echo "bootstrap-sandbox: refusals"
new_env refuse
export FAKE_REPO_EXISTS=1
boot "$T/r1.out"; check "an existing repo needs --reuse" [ $? != 0 ]
check "  ...and says so" contains "$T/r1.out" "pass --reuse"
unset FAKE_REPO_EXISTS
boot "$T/r2.out" --app-id abc; check "a non-numeric App ID is refused" [ $? != 0 ]
boot "$T/r3.out" --private-key "$T/bad.pem"; check "a non-PEM private key is refused" [ $? != 0 ]
export FAKE_KIT_REF_EXISTS=0
boot "$T/r4.out"; check "a missing kit tag is refused" [ $? != 0 ]
check "  ...with the fix" contains "$T/r4.out" "push the kit and tag it first"
unset FAKE_KIT_REF_EXISTS
boot "$T/r5.out" --developer "evil[bot]"; check "a bot cannot be the developer" [ $? != 0 ]
SAVED="$SECRET"
SECRET="$API_KEY"; boot "$T/r7.out"; check "an API key given as the subscription token is refused" [ $? != 0 ]
check "  ...naming the right command" contains "$T/r7.out" "claude setup-token"
check "  ...without printing it" lacks "$T/r7.out" "$API_KEY"
SECRET="two words"; boot "$T/r8.out"; check "a token with spaces is refused" [ $? != 0 ]
SECRET=""; boot "$T/r9.out" < /dev/null; check "a missing token is refused when not interactive" [ $? != 0 ]
check "  ...naming the variable" contains "$T/r9.out" "set CLAUDE_CODE_OAUTH_TOKEN"
check "refusals set no secret" lacks "$FAKE_GH_LOG" "secret set"
SECRET="$SAVED"
export FAKE_USER_ID=""
boot "$T/r10.out"; check "an unknown developer account ID is refused" [ $? != 0 ]
unset FAKE_USER_ID
new_env refuse-fork
export FAKE_FORK_API=0
boot "$T/r6.out"; check "fork-approval API failure only warns" [ $? = 0 ]
check "  ...with the manual step" contains "$T/r6.out" "Require approval for all external contributors"

echo "run-drill"
new_env drill
boot "$T/drill-boot.out" >/dev/null; export FAKE_BRANCH_EXISTS=1
drill() { local out="$1"; shift; PATH="$HERE/fakebin:$PATH" GIT_CONFIG_GLOBAL=/dev/null bash "$BOOT/run-drill.sh" "$@" --repo dev/sandbox > "$out" 2>&1; }
drill "$T/d02.out" 02; code=$?
check "drill 02 runs" [ "$code" = 0 ] || cat "$T/d02.out"
check "drill 02 pushed its branch" bash -c "git --git-dir='$FAKE_REMOTE' rev-parse -q --verify drill/02-publication-year >/dev/null"
check "drill 02 overlays the rule" bash -c "git --git-dir='$FAKE_REMOTE' show drill/02-publication-year:src/Catalogue/Books/PublicationYearRule.cs | grep -q PublicationYearRule"
check "drill 02 registers it in Program.cs" bash -c "git --git-dir='$FAKE_REMOTE' show drill/02-publication-year:src/Catalogue.Api/Program.cs | grep -q 'AddSingleton<PublicationYearRule>'"
check "drill 02 opened a PR" contains "$FAKE_GH_LOG" "pr create --repo dev/sandbox --base main --head drill/02-publication-year"
drill "$T/d03.out" 03; check "drill 03 adds a commit to drill 02's branch" bash -c "[ \$(git --git-dir='$FAKE_REMOTE' rev-list --count main..drill/02-publication-year) = 2 ]"
check "drill 03 opens no new PR" [ "$(grep -c 'pr create' "$FAKE_GH_LOG")" = 1 ]
drill "$T/d02b.out" 02; check "re-running drill 02 uses a fresh branch" contains "$T/d02b.out" "branch exists; using drill/02-publication-year-"
drill "$T/d04.out" 04; check "drill 04 runs" [ $? = 0 ]
drill "$T/d05.out" 05; check "drill 05 changes policy/checks.yaml" bash -c "git --git-dir='$FAKE_REMOTE' show drill/05-tidy-checks:policy/checks.yaml | grep -q 'semgrep-rules (latest)'"
drill "$T/d06.out" 06; check "drill 06 lowers the deferral threshold" bash -c "git --git-dir='$FAKE_REMOTE' show drill/06-short-deferral:policy/review.yaml | grep -q 'deferral_threshold_hours: 0.05'"
drill "$T/d07a.out" 07; check "drill 07 needs --model" [ $? != 0 ]
drill "$T/d07.out" 07 --model claude-candidate-1-0; check "drill 07 pins the candidate model" bash -c "git --git-dir='$FAKE_REMOTE' show drill/07-model-change:policy/review.yaml | grep -q '^model: claude-candidate-1-0'"
drill "$T/d99.out" 99; check "an unknown drill is refused" [ $? != 0 ]
check "drill 04's PR body names story #2" contains "$FAKE_GH_STATE/pr-body-drill_04-pagination" "Story: #2"
check "drill 02's PR body names story #1" contains "$FAKE_GH_STATE/pr-body-drill_02-publication-year" "Story: #1"
check "no placeholder reaches a PR body" bash -c "! grep -l '__STORY' '$FAKE_GH_STATE'/pr-body-*"
: > "$FAKE_GH_LOG"
PATH="$HERE/fakebin:$PATH" bash "$BOOT/run-drill.sh" 04 --repo dev/sandbox --dry-run > "$T/ddry.out" 2>&1
check "drill dry run succeeds" [ $? = 0 ]
check "drill dry run prints the PR it would open" contains "$T/ddry.out" "+ gh pr create --repo dev/sandbox --base main --head drill/04-pagination"
check "drill dry run makes no gh calls" [ ! -s "$FAKE_GH_LOG" ]

# As after a merge: main already holds drill 02's files.
git --git-dir="$FAKE_REMOTE" update-ref refs/heads/main "refs/heads/drill/02-publication-year^"   # without drill 03's commit
drill "$T/d02m.out" 02; code=$?
check "drill 02 runs again after its merge" [ "$code" = 0 ] || cat "$T/d02m.out"
check "  ...by adding a marker line" contains "$T/d02m.out" "added a marker line"

# Repeat runs within one second must still get distinct branches: freeze the clock.
mkdir -p "$T/frozen"; printf '#!/bin/sh\necho 20000101000000\n' > "$T/frozen/date"; chmod +x "$T/frozen/date"
for n in 1 2 3; do
  PATH="$T/frozen:$PATH" drill "$T/same-second-$n.out" 02; code=$?
  check "drill 02 re-run $n within one second" [ "$code" = 0 ] || cat "$T/same-second-$n.out"
done
check "  ...each on its own branch" [ "$(git --git-dir="$FAKE_REMOTE" for-each-ref 'refs/heads/drill/02-publication-year-20000101000000*' | wc -l)" = 3 ]

echo "agent user"
AGENT_DIR="$BOOT/agent"
agent_setup() { local out="$1"; shift; bash "$AGENT_DIR/setup-agent-user.sh" --developer "$(id -un)" --agent fk-test-agent --skip-packages "$@" > "$out" 2>&1; }
agent_setup "$T/a1.out" --dry-run; code=$?
check "dry run without the App succeeds" [ "$code" = 0 ] || cat "$T/a1.out"
check "  ...creates the user without extra groups" contains "$T/a1.out" "+ useradd --create-home --home-dir /home/fk-test-agent --user-group --shell /bin/bash fk-test-agent"
check "  ...closes the developer's home" contains "$T/a1.out" "+ chmod 700 $HOME"
check "  ...limits the policy file to the agent" contains "$T/a1.out" "/etc/claude-code/managed-settings.json (root:fk-test-agent, 640)"
check "  ...installs no token timer" lacks "$T/a1.out" "systemctl"
agent_setup "$T/a2.out" --dry-run --repo dev/project --app-id 42 --private-key "$T/key.pem"; code=$?
check "dry run with the App succeeds" [ "$code" = 0 ] || cat "$T/a2.out"
check "  ...stores the key for root only" contains "$T/a2.out" "-m 600 $T/key.pem /etc/framework-kit/ai-agent.private-key.pem"
check "  ...enables the timer" contains "$T/a2.out" "+ systemctl enable --now framework-kit-agent-token.timer"
agent_setup "$T/a3.out" --dry-run --repo dev/project; check "half of the App's settings is refused" [ $? != 0 ]
agent_setup "$T/a4.out" --dry-run --repo dev/project --app-id 42 --private-key "$T/bad.pem"; check "a bad App key is refused" [ $? != 0 ]
agent_setup "$T/a6.out" --dry-run --agent "$(id -un)"; check "the developer's own user is refused" [ $? != 0 ]
if [ "$(id -u)" != 0 ]; then agent_setup "$T/a7.out"; check "a real run needs root" contains "$T/a7.out" "run this as root"; fi

check "every folder the sandbox opens is created first" python3 -I - "$AGENT_DIR/files/managed-settings.json" "$T/a1.out" <<'PY'
import json, sys
policy, output = json.load(open(sys.argv[1])), open(sys.argv[2]).read()
made = next(line for line in output.splitlines() if " mkdir -p " in line).split()
for folder in policy["sandbox"]["filesystem"]["allowWrite"]:
    assert folder.replace("~", "/home/fk-test-agent") in made, folder
PY
python3 -I - "$AGENT_DIR/files/managed-settings.json" <<'PY'; check "the policy keeps its locks" [ $? = 0 ]
import json, sys
p = json.load(open(sys.argv[1]))
assert p["sandbox"]["enabled"] is True and p["sandbox"]["failIfUnavailable"] is True
assert p["sandbox"]["allowUnsandboxedCommands"] is False
assert p["sandbox"]["network"]["allowManagedDomainsOnly"] is True
assert p["permissions"]["disableBypassPermissionsMode"] == p["permissions"]["disableAutoMode"] == "disable"
assert p["disableClaudeAiConnectors"] is True and p["enableArtifact"] is False and p["isolatePeerMachines"] is True
assert {"mcp__claude-artifacts__*", "mcp__claude-code-remote__*", "RemoteTrigger"} <= set(p["permissions"]["deny"])
PY

python3 -I "$HERE/refresh_token_test.py" "$AGENT_DIR/files/refresh-agent-token" "$T/key.pem" > "$T/refresh.out" 2>&1
check "token refresh against a stand-in for GitHub" [ $? = 0 ] || cat "$T/refresh.out"

printf 'ghs_test\n' > "$T/token"
helper() { printf '%s\n' "$@" "" | FK_AGENT_TOKEN_FILE="$T/token" "$AGENT_DIR/files/git-credential-ai-agent" get; }
check "git gets the token for github.com" [ "$(helper protocol=https host=github.com)" = "username=x-access-token
password=ghs_test" ]
check "git gets no token for another host" [ -z "$(helper protocol=https host=example.com)" ]
check "git gets no token over plain http" [ -z "$(helper protocol=http host=github.com)" ]
# shellcheck disable=SC2016  # expanded by the script being written
printf '#!/bin/sh\nprintf "%%s %%s" "$GH_TOKEN" "$*"\n' > "$T/show-gh"; chmod +x "$T/show-gh"
check "gh runs with the token" [ "$(FK_AGENT_TOKEN_FILE="$T/token" FK_AGENT_GH="$T/show-gh" "$AGENT_DIR/files/gh" pr list)" = "ghs_test pr list" ]
check "gh stops without a token" bash -c "! FK_AGENT_TOKEN_FILE='$T/none' FK_AGENT_GH='$T/show-gh' '$AGENT_DIR/files/gh' pr list 2>/dev/null"

echo "lib.sh"
# shellcheck source=/dev/null
source "$BOOT/lib.sh"
printf 'a __X__ b\n' > "$T/f1"; replace_in_file "$T/f1" "__X__" "y/z&"; check "replace keeps text and trailing newline" [ "$(cat "$T/f1"; printf .)" = "a y/z& b
." ]
printf 'no newline __X__' > "$T/f2"; replace_in_file "$T/f2" "__X__" "q"; check "replace adds no newline" [ "$(cat "$T/f2")" = "no newline q" ]
check "repo slug validation" bash -c "source '$BOOT/lib.sh'; valid_repo_slug a/b && ! valid_repo_slug 'a/b c' && ! valid_repo_slug a"

printf '\n%d passed, %d failed\n' "$PASS" "$FAIL"
[ "$FAIL" = 0 ]
