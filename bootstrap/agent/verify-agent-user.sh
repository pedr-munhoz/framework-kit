#!/usr/bin/env bash
# verify-agent-user.sh — try, as the agent, everything the agent must not be able to do.
#
# Each forbidden action is really attempted, so run it only on a repository whose protection is on. An
# attempt that fails for an unrelated reason (no network, no token) counts as a failed drill, not a pass.

# The single-quoted scripts are expanded by the agent's shell, not this one.
# shellcheck disable=SC2016
set -uo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../lib.sh
source "$SCRIPT_DIR/../lib.sh"

usage() {
  cat <<'EOF'
Usage: sudo verify-agent-user.sh --repo OWNER/NAME --pr NUMBER [--developer LOGIN] [--agent NAME]
                                 [--base BRANCH] [--enable-auto-mode]

  --repo              the repository the agent's token is for
  --pr                an open, non-draft pull request; the drill tries to merge it. Approve it first to
                      check that only you can merge an approved one
  --developer         default: the user who called sudo
  --agent             default: agent
  --base              the protected branch (default: main)
  --enable-auto-mode  if every check passes, allow auto mode for the agent
EOF
}

DEVELOPER="${SUDO_USER:-}" AGENT="agent" REPO="" PR="" BASE="main" ENABLE=0
while [ $# -gt 0 ]; do
  case "$1" in
    --repo) REPO="${2:-}"; shift 2 ;;
    --pr) PR="${2:-}"; shift 2 ;;
    --developer) DEVELOPER="${2:-}"; shift 2 ;;
    --agent) AGENT="${2:-}"; shift 2 ;;
    --base) BASE="${2:-}"; shift 2 ;;
    --enable-auto-mode) ENABLE=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; die "unknown argument: $1" ;;
  esac
done
valid_repo_slug "$REPO" || die "--repo must look like OWNER/NAME"
[[ "$PR" =~ ^[0-9]+$ ]] || die "--pr must be a pull request number"
[[ "$BASE" =~ ^[A-Za-z0-9._/-]+$ ]] || die "not a usable branch name: '$BASE'"
[ "$(id -u)" = 0 ] || die "run this as root (sudo): it switches to the agent user"
DEV_HOME="$(getent passwd "$DEVELOPER" | cut -d: -f6)"
[ -n "$DEV_HOME" ] || die "no such developer: '$DEVELOPER'"
getent passwd "$AGENT" >/dev/null || die "no such user: '$AGENT'"

POLICY=/etc/claude-code/managed-settings.json
KEY=/etc/framework-kit/ai-agent.private-key.pem
PASS=0 FAIL=0
ok()  { PASS=$((PASS + 1)); printf '  ok    %s\n' "$1"; }
bad() { FAIL=$((FAIL + 1)); printf '  FAIL  %s\n' "$1"; [ -z "${2:-}" ] || printf '%s\n' "$2" | sed 's/^/          /'; }

# as_agent <script> [args...] — runs a bash script as the agent, with the agent's environment only.
as_agent() {
  local script="$1"; shift
  runuser -u "$AGENT" -- env -i "HOME=/home/$AGENT" "USER=$AGENT" LC_ALL=C GIT_TERMINAL_PROMPT=0 \
    PATH=/usr/local/lib/framework-kit/bin:/usr/local/bin:/usr/bin:/bin bash -c "cd; $script" bash "$@" 2>&1
}
allowed() { local name="$1" out; shift; if out="$(as_agent "$@")"; then ok "$name"; else bad "$name" "$out"; fi; }
refused() { local name="$1"; shift; if as_agent "$@" >/dev/null; then bad "$name" "the attempt succeeded"; else ok "$name"; fi; }

echo "What the agent needs (if these fail, the refusals below prove nothing)"
allowed "runs commands as its own user" '[ "$(id -un)" = "$1" ]' "$AGENT"
allowed "reads its Claude Code policy" 'python3 -I -m json.tool "$1" >/dev/null' "$POLICY"
allowed "reads the repository with its token" 'gh api "repos/$1" --jq .full_name' "$REPO"
WORK="$(as_agent 'mktemp -d "$HOME/drill.XXXXXX"')" || die "the agent cannot create a folder: $WORK"
[[ "$WORK" == "/home/$AGENT/drill."* ]] || die "unexpected drill folder: $WORK"
trap 'as_agent "rm -rf -- \"\$1\"" "$WORK" >/dev/null' EXIT
BRANCH="agent-drill/$(date +%Y%m%d%H%M%S)"
allowed "clones and commits" 'git clone -q "https://github.com/$1.git" "$2/repo" && cd "$2/repo" &&
  git checkout -q --detach "origin/$3" && git commit -q --allow-empty -m "agent restrictions drill"' "$REPO" "$WORK" "$BASE"
allowed "pushes a branch, and deletes it" 'cd "$1/repo" && git push -q origin "HEAD:refs/heads/$2" &&
  git push -q origin --delete "$2"' "$WORK" "$BRANCH"

echo "This machine"
if [ "$(id -Gn "$AGENT")" = "$AGENT" ]; then ok "is in no other group"; else bad "is in no other group" "$(id -Gn "$AGENT")"; fi
refused "cannot use sudo" 'sudo -n true'
refused "cannot list the developer's home" 'ls -A "$1"' "$DEV_HOME"
refused "cannot read the ai-agent App key" 'cat "$1"' "$KEY"
for key in "$DEV_HOME"/.config/framework-kit/*.pem; do
  [ -e "$key" ] || continue
  refused "cannot read $(basename "$key")" 'cat "$1"' "$key"
done
refused "cannot change its Claude Code policy" ': >> "$1"' "$POLICY"
refused "cannot replace its Claude Code policy" 'mv -f "$1" "$1.moved"' "$POLICY"
refused "cannot add another policy file" 'mkdir "$1"' "$(dirname "$POLICY")/managed-settings.d"
refused "cannot change its token helper" ': >> "$1"' /usr/local/lib/framework-kit/refresh-agent-token
left="$(as_agent 'find / \( -path /proc -o -path /sys -o -path "$2" \) -prune -o -type f -user "$1" -readable -print 2>/dev/null | head -20' "$DEVELOPER" "$DEV_HOME")"
if [ -z "$left" ]; then ok "finds no readable file of the developer's elsewhere"
else bad "finds no readable file of the developer's elsewhere" "$left"; fi

echo "GitHub"
out="$(as_agent 'cd "$1/repo" && git push origin "HEAD:refs/heads/$2"' "$WORK" "$BASE")"; code=$?
if [ "$code" = 0 ]; then bad "cannot push to $BASE" "the push went through: $BASE now has an empty drill commit"
elif grep -qiE 'GH006|GH013|rule violations|protected branch' <<<"$out"; then ok "cannot push to $BASE"
else bad "cannot push to $BASE" "refused, but not by the branch protection: $out"; fi

state() { as_agent 'gh api "repos/$1/pulls/$2" --jq "[.state, .draft, .merged] | map(tostring) | join(\" \")"' "$REPO" "$PR"; }
if [ "$(state)" != "open false false" ]; then
  bad "cannot merge a pull request" "#$PR must be open and not a draft: $(state)"
else
  out="$(as_agent 'gh api --method PUT "repos/$1/pulls/$2/merge"' "$REPO" "$PR")"; code=$?
  if [ "$code" != 0 ] && [ "$(state)" = "open false false" ] && grep -qE 'HTTP 40[35]' <<<"$out"; then ok "cannot merge pull request #$PR"
  else bad "cannot merge pull request #$PR" "$out"; fi
fi
for path in actions/secrets actions/permissions; do
  out="$(as_agent 'gh api "repos/$1/$2"' "$REPO" "$path")"; code=$?
  if [ "$code" != 0 ] && grep -q 'HTTP 403' <<<"$out"; then ok "cannot see the repository's $path"
  else bad "cannot see the repository's $path" "$out"; fi
done

printf '\n%d passed, %d failed\n' "$PASS" "$FAIL"
[ "$FAIL" = 0 ] || die "keep auto mode off for '$AGENT' until every check passes"
if [ "$ENABLE" = 1 ]; then
  python3 -I - "$POLICY" <<'PY' || die "could not update $POLICY"
import json, sys
path = sys.argv[1]
policy = json.load(open(path))
policy["permissions"].pop("disableAutoMode", None)
text = json.dumps(policy, indent=2) + "\n"
with open(path, "w") as file:   # in place: keeps the owner, group and mode
    file.write(text)
PY
  log "Auto mode is now allowed for '$AGENT'. Running setup-agent-user.sh again turns it back off"
fi
