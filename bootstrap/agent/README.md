# The agent user

Runs the AI agent as its own Linux user, with its own GitHub identity, so that it cannot read the developer's
credentials, change its own restrictions, or merge its own work. The Linux user is the boundary. Claude Code's
settings and its Bash sandbox are a second layer: the sandbox is documented as not being a security boundary.

Written for one developer on a systemd distribution. Missing packages are installed with `pacman` only; elsewhere,
install them yourself and pass `--skip-packages`.

## Set it up

1. **Look first.** `bootstrap/agent/setup-agent-user.sh --dry-run --developer "$USER"` prints every command and needs no root.
2. **Create the user:** `sudo bootstrap/agent/setup-agent-user.sh`.
3. **Create the `ai-agent` GitHub App** on your account: no webhook, installed on the one repository only. Repository
   permissions: Contents and Pull requests read/write; Issues, Checks and Actions read. Note its App ID and download
   a private key.
4. **Add the App:**

   ```bash
   sudo bootstrap/agent/setup-agent-user.sh --repo you/project --app-id 123456 --private-key ~/Downloads/ai-agent.pem
   ```

   Then delete the downloaded key. Root keeps its own copy.
5. **Install and sign in to Claude Code as the agent,** and make its own clone:

   ```bash
   sudo -iu agent
   curl -fsSL https://claude.ai/install.sh | bash
   git clone https://github.com/you/project.git && cd project && claude
   ```

   `/status` must list the managed settings and show no sandbox problem.
6. **Run the drill,** with the number of an open pull request you have not approved:

   ```bash
   sudo bootstrap/agent/verify-agent-user.sh --repo you/project --pr 12 --enable-auto-mode
   ```

   It really attempts each forbidden action. If the branch protection is missing, an empty commit reaches `main` and the
   pull request is merged; that is a failed drill. Auto mode becomes available to the agent only if every check passes.

Running the setup again is safe. It also turns auto mode back off, so run the drill again afterwards.

## What it installs

| Path | Purpose | Agent's access |
|---|---|---|
| `/etc/claude-code/managed-settings.json` | Sandbox required, no unsandboxed retries, no bypass mode, no claude.ai connectors, artifacts or cloud tasks, allowed hosts, deny rules | Read |
| `/etc/framework-kit/` | The App's private key and the token's repository and permissions | None |
| `/usr/local/lib/framework-kit/` | Token refresh, git credential helper, `gh` wrapper | Read |
| `/run/framework-kit-agent/token` | A token for one repository, valid for one hour, replaced every 20 minutes | Read |
| `framework-kit-agent-token.timer` | Runs the refresh | None |

It also sets the developer's home folder to mode 700.

- **Only the agent can read the policy file,** so your own Claude Code sessions keep your own settings. They start
  without the policy and note that they could not read it.
- **Unix sockets are open inside the sandbox** because .NET builds use them. Any socket the agent can reach is one its
  Linux user may use anyway; this is why that user must never join the `docker` group.
- **.NET builds in the agent's sessions carry no commit ID.** The sandbox hides `.gitmodules`, which .NET would need to
  read, so the policy turns that lookup off. CI builds are unaffected. Git prints a harmless warning about the same file.
- **The agent's git ignores the sandbox's placeholder files,** such as `.bashrc` and `.vscode` at the root of a
  repository. To add a real one that is not tracked yet, it needs `git add -f`.
- **The token has no Workflows permission.** You push changes under `.github/workflows/` yourself. To change that, give
  the App the permission and add `"workflows": "write"` in `/etc/framework-kit/agent.json`.
- **To allow another host,** edit `allowedDomains` in `files/managed-settings.json`, then run the setup and the drill again.

## Daily use

Work in a shell from `sudo -iu agent`, and review on GitHub as yourself. Don't run the agent's branches under your own
account: that code would have your access.

If GitHub calls fail with an expired token, see `systemctl status framework-kit-agent-token.service`.

## Limits

- There is no network firewall. The project's contents and the agent's own token can still leave the machine.
- What stops the agent from merging a pull request you have approved is the repository's `developer-merges` ruleset, which
  the bootstrap creates. To check it, run the drill once more on an approved pull request before you merge it.
- The agent is signed in to your Claude subscription and uses its limits. The policy turns off the tools that reach
  the rest of that account; check `/mcp` after a Claude Code update, since new ones can appear.
- Cloud sessions are not covered.

To remove it all: disable the timer, delete the paths above and the two unit files, then `sudo userdel --remove agent`.
