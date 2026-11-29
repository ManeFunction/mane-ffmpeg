#!/usr/bin/env bash
# Points the shell at the .NET SDK in ~/.dotnet (installed with dotnet-install.sh) instead of an older
# system-wide one, such as /usr/local/share/dotnet on Intel Macs. The project needs the .NET 10 SDK.
# Usage:
#   source scripts/macos-legacy-dotnet.sh          # sets DOTNET_ROOT and PATH in the current shell
#   scripts/macos-legacy-dotnet.sh dotnet test      # runs one command with them set

DOTNET_ROOT="$HOME/.dotnet"
export DOTNET_ROOT

# Put ~/.dotnet and its global tools first, without repeating them when sourced again.
case ":$PATH:" in
  ":$DOTNET_ROOT:$DOTNET_ROOT/tools:"*) ;;
  *) PATH="$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH" ;;
esac
export PATH

if [ ! -x "$DOTNET_ROOT/dotnet" ]; then
  echo "macos-legacy-dotnet: no dotnet in $DOTNET_ROOT; install it with" >&2
  echo "  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0" >&2
fi

# Sourced: stop here and keep the variables. Executed: run the given command.
if [ -n "${ZSH_EVAL_CONTEXT:-}" ]; then
  case "$ZSH_EVAL_CONTEXT" in *:file*) return 0 ;; esac
elif [ -n "${BASH_SOURCE:-}" ] && [ "${BASH_SOURCE[0]}" != "$0" ]; then
  return 0
fi

if [ "$#" -eq 0 ]; then
  echo "Usage: source $0   or   $0 <command> [args...]" >&2
  exit 2
fi
exec "$@"
