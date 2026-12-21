#!/usr/bin/env bash
# Optional user-local discovery for Codex and Claude Code. No provider settings
# or credentials are needed. Keep the source or portable folder in place.
set -euo pipefail
here="$(cd -P -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
skill="$here/plan-studio"
if [[ ! -x "$skill/plan" ]]; then skill="$here/../.agents/skills/plan-studio"; fi
skill="$(cd -P "$skill" && pwd)"
if [[ ! -f "$skill/SKILL.md" || ! -x "$skill/plan" ]]; then
  echo "Keep the complete Plan Studio folder together." >&2
  exit 1
fi
# Build the source version once before linking to it from read-only workspaces.
if [[ ! -x "$skill/../floorplan-gen" ]]; then
  "$skill/plan" --list-samples > /dev/null
fi
status=0
for root in "${CODEX_HOME:-$HOME/.codex}" "${CLAUDE_CONFIG_DIR:-$HOME/.claude}"; do
  link="$root/skills/plan-studio"
  if [[ -d "$link" && "$(cd -P "$link" && pwd)" == "$skill" ]]; then
    echo "Already linked in $root"
  elif [[ -e "$link" || -L "$link" ]]; then
    echo "Kept existing skill at $link" >&2
    status=1
  else
    mkdir -p "$root/skills"
    ln -s "$skill" "$link"
    echo "Linked Plan Studio by EBA in $root"
  fi
done
echo "Start a new chat and ask your agent to use Plan Studio."
exit "$status"
