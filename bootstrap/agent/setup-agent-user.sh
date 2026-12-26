#!/usr/bin/env bash
# setup-agent-user.sh — run the AI agent as its own Linux user, with its own short-lived GitHub token.
#
# Run as root on the developer's machine. Safe to run again: it updates what it installed and never
# touches a user that has more access than the agent may have. See README.md for the manual steps.

set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
FILES="$SCRIPT_DIR/files"
# shellcheck source=../lib.sh
source "$SCRIPT_DIR/../lib.sh"

usage() {
  cat <<'EOF'
Usage: sudo setup-agent-user.sh [--developer LOGIN] [--agent NAME] [--skip-packages] [--dry-run]
                                [--repo OWNER/NAME --app-id ID --private-key FILE]

  --developer      whose home folder to close (default: the user who called sudo)
  --agent          name of the user to create (default: agent)
  --skip-packages  do not install missing packages (pacman only)
  --repo, --app-id, --private-key
                   the ai-agent GitHub App and the one repository it may use. Give all three, or none
                   to prepare the user first and add the App in a second run
  --dry-run        print the commands; needs no root
EOF
}

DEVELOPER="${SUDO_USER:-}" AGENT="agent" REPO="" APP_ID="" KEY="" PACKAGES=1
while [ $# -gt 0 ]; do
  case "$1" in
    --developer) DEVELOPER="${2:-}"; shift 2 ;;
    --agent) AGENT="${2:-}"; shift 2 ;;
    --repo) REPO="${2:-}"; shift 2 ;;
    --app-id) APP_ID="${2:-}"; shift 2 ;;
    --private-key) KEY="${2:-}"; shift 2 ;;
    --skip-packages) PACKAGES=0; shift ;;
    --dry-run) DRY_RUN=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; die "unknown argument: $1" ;;
  esac
done

LIB=/usr/local/lib/framework-kit
ETC=/etc/framework-kit
POLICY=/etc/claude-code/managed-settings.json

# --- Preflight: nothing changes until all of this holds --------------------------------------------
dry || [ "$(id -u)" = 0 ] || die "run this as root (sudo), or with --dry-run"
[[ "$AGENT" =~ ^[a-z][a-z0-9-]{0,30}$ ]] || die "not a usable user name: '$AGENT'"
[ -n "$DEVELOPER" ] || die "--developer is required when not run through sudo"
[ "$DEVELOPER" != root ] || die "--developer must be your own login, not root"
[ "$DEVELOPER" != "$AGENT" ] || die "the agent needs its own user, not the developer's"
DEV_HOME="$(getent passwd "$DEVELOPER" | cut -d: -f6)"
[ -n "$DEV_HOME" ] || die "no such user: $DEVELOPER"
[ "$DEV_HOME" != / ] || die "$DEVELOPER has no home folder of their own"
require_cmd openssl python3 systemctl

WITH_APP=0
if [ -n "$REPO$APP_ID$KEY" ]; then
  if [ -z "$REPO" ] || [ -z "$APP_ID" ] || [ -z "$KEY" ]; then
    die "--repo, --app-id and --private-key go together"
  fi
  valid_repo_slug "$REPO" || die "--repo must look like OWNER/NAME"
  [[ "$APP_ID" =~ ^[0-9]+$ ]] || die "--app-id must be a number"
  openssl pkey -in "$KEY" -noout 2>/dev/null || die "not a readable private key: $KEY"
  KEY="$(realpath "$KEY")"
  WITH_APP=1
fi

if getent passwd "$AGENT" >/dev/null; then
  [ "$(id -Gn "$AGENT")" = "$AGENT" ] || die "user '$AGENT' is in other groups ($(id -Gn "$AGENT")); it must only be in its own"
  NEW_USER=0
else
  NEW_USER=1
fi

cd /   # the agent cannot enter the developer's home, where this usually starts
as_agent() { run runuser -u "$AGENT" -- env -i "HOME=/home/$AGENT" PATH=/usr/local/bin:/usr/bin:/bin "$@"; }

# install_file <mode> <group> <source> <target> — root-owned copy, with __AGENT__ filled in.
install_file() {
  local mode="$1" group="$2" source="$3" target="$4" filled
  filled="$(mktemp)"
  cp "$source" "$filled"
  replace_in_file "$filled" __AGENT__ "$AGENT"
  if dry; then
    printf '+ install %s as %s (root:%s, %s)\n' "$(basename "$source")" "$target" "$group" "$mode"
  else
    install -o root -g "$group" -m "$mode" "$filled" "$target"
  fi
  rm -f "$filled"
}

# --- Packages, system-wide so the agent does not depend on anything in the developer's home ---------
if [ "$PACKAGES" = 1 ]; then
  missing=()
  while read -r command package; do
    command -v "$command" >/dev/null 2>&1 || missing+=("$package")
  done <<'EOF'
bwrap bubblewrap
socat socat
git git
gh github-cli
dotnet dotnet-sdk
node nodejs
npm npm
EOF
  if [ "${#missing[@]}" -gt 0 ]; then
    log "Installing missing packages: ${missing[*]}"
    if ! dry; then command -v pacman >/dev/null 2>&1 || die "install these yourself, then use --skip-packages: ${missing[*]}"; fi
    run pacman -S --needed "${missing[@]}"
  fi
fi

# --- The user, and the developer's home ------------------------------------------------------------
log "User '$AGENT': no password, no sudo, no extra groups"
if [ "$NEW_USER" = 1 ]; then
  run useradd --create-home --home-dir "/home/$AGENT" --user-group --shell /bin/bash "$AGENT"
fi
run chmod 700 "/home/$AGENT"
log "Closing $DEV_HOME to other users"
run chmod 700 "$DEV_HOME"

# --- Root-owned files the agent uses but cannot change ---------------------------------------------
log "Installing the Claude Code policy (read by '$AGENT' only; other users' sessions are unaffected)"
run install -d -o root -g root -m 755 /etc/claude-code "$LIB" "$LIB/bin"
run install -d -o root -g root -m 700 "$ETC"
if ! dry && [ -e "$POLICY" ] && ! cmp -s "$FILES/managed-settings.json" "$POLICY"; then
  cp --backup=numbered -p "$POLICY" "$ETC/managed-settings.previous.json"
  note "the previous policy is kept in $ETC/managed-settings.previous.json"
fi
install_file 640 "$AGENT" "$FILES/managed-settings.json" "$POLICY"
install_file 755 root "$FILES/refresh-agent-token" "$LIB/refresh-agent-token"
install_file 755 root "$FILES/git-credential-ai-agent" "$LIB/git-credential-ai-agent"
install_file 644 root "$FILES/gitignore" "$LIB/gitignore"
install_file 755 root "$FILES/gh" "$LIB/bin/gh"
install_file 644 root "$FILES/profile.sh" /etc/profile.d/framework-kit-agent.sh

# The sandbox can only open folders that exist. Written as the agent: root must not follow links there.
as_agent mkdir -p "/home/$AGENT/.nuget" "/home/$AGENT/.local/share/NuGet" "/home/$AGENT/.dotnet" \
  "/home/$AGENT/.templateengine" "/home/$AGENT/.npm"
as_agent git config --global credential.helper "$LIB/git-credential-ai-agent"
as_agent git config --global core.excludesFile "$LIB/gitignore"
# The sandbox blocks writes to .git/config, so no command may need one.
as_agent git config --global push.default current
as_agent git config --global branch.autoSetupMerge false

# --- The GitHub token ------------------------------------------------------------------------------
if [ "$WITH_APP" = 1 ]; then
  log "Token refresh for $REPO"
  config="$(mktemp)"
  python3 -I - "$REPO" "$APP_ID" "$ETC/ai-agent.private-key.pem" > "$config" <<'PY'
import json, sys
repo, app_id, key = sys.argv[1:]
print(json.dumps({
    "repo": repo, "app_id": int(app_id), "private_key": key,
    # What the token may do. Anything missing here is refused by GitHub, whatever the App itself holds.
    "permissions": {"contents": "write", "pull_requests": "write", "issues": "read",
                    "checks": "read", "actions": "read", "metadata": "read"},
}, indent=2))
PY
  run install -o root -g root -m 600 "$KEY" "$ETC/ai-agent.private-key.pem"
  install_file 600 root "$config" "$ETC/agent.json"
  rm -f "$config"
  install_file 644 root "$FILES/framework-kit-agent-token.service" /etc/systemd/system/framework-kit-agent-token.service
  install_file 644 root "$FILES/framework-kit-agent-token.timer" /etc/systemd/system/framework-kit-agent-token.timer
  run systemctl daemon-reload
  run systemctl start framework-kit-agent-token.service
  run systemctl enable --now framework-kit-agent-token.timer

  if dry; then
    printf '+ set the git author of %s to the App'"'"'s bot account\n' "$AGENT"
  else
    identity="$("$LIB/refresh-agent-token" --identity)"
    as_agent git config --global user.name "$(sed -n 1p <<<"$identity")"
    as_agent git config --global user.email "$(sed -n 2p <<<"$identity")"
  fi
  warn "delete your copy of the App key now: $KEY (root keeps its own in $ETC)"
fi

log "Done. Auto mode stays off for '$AGENT' until verify-agent-user.sh passes"
[ "$WITH_APP" = 1 ] || note "next: create the ai-agent App, then run this again with --repo, --app-id and --private-key"
