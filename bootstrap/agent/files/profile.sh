# shellcheck shell=sh
# framework-kit: PATH for the agent user only. Installed in /etc/profile.d.
if [ "$(id -un)" = "__AGENT__" ]; then
  PATH="/usr/local/lib/framework-kit/bin:$HOME/.local/bin:$PATH"
  export PATH
fi
