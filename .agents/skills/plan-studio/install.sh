#!/usr/bin/env bash
# Install the local runtime and Codex skill for the current user.
set -euo pipefail

fail() { printf '%s\n' "$*" >&2; exit 1; }
version=v0.2.0
case "$(uname -s)-$(uname -m)" in
  Darwin-arm64)
    package=Plan-Studio-osx-arm64.zip
    digest=1137549dec8e6768904ee507da54557a62f73b668c57000989572d2869e7a2a3 ;;
  Darwin-x86_64)
    package=Plan-Studio-osx-x64.tar.gz
    digest=222cca1feb69446278d953cbd433ca907dcf99ae8aaa773de3ec646cbbeb420d ;;
  Linux-x86_64)
    package=Plan-Studio-linux-x64.tar.gz
    digest=3a1756d54a180ca3be507afda44502ef54897e18c135f65eb70a67c65aa2f73c ;;
  Linux-aarch64|Linux-arm64)
    package=Plan-Studio-linux-arm64.tar.gz
    digest=3df1ec8650dcaf426e8adc8d55f5eb413ba7f6b94f6bd659d8acfbb7fb26f2a3 ;;
  *) fail "Use PowerShell on Windows or Bash on a supported Mac or Linux machine. See INSTALL.md." ;;
esac

target="$HOME/.agents/skills/plan-studio"
legacy="$HOME/.codex/skills/plan-studio"
if [[ -n "${CODEX_HOME:-}" ]]; then
  target="$CODEX_HOME/skills/plan-studio"
elif [[ ! -e "$target" && ! -L "$target" && ( -e "$legacy" || -L "$legacy" ) ]]; then
  target="$legacy"
fi
example=
archive=
while (( $# )); do
  case "$1" in
    --here) target="$(cd -P -- "$(dirname -- "$0")" && pwd)" ;;
    --example) example="${2:?Pass a new directory after --example}"; shift ;;
    --archive) archive="${2:?Pass the ZIP path after --archive}"; shift ;;
    *) fail "Use bash install.sh [--example NEW_DIRECTORY] [--archive ZIP] [--here]" ;;
  esac
  shift
done
[[ "$target" == /* ]] || target="$PWD/$target"
[[ -z "$example" || "$example" == /* ]] || example="$PWD/$example"
if [[ -n "$example" && ( -e "$example" || -L "$example" ) ]]; then fail "Choose a new directory. Kept $example."; fi

engine="$target/engine"
installed=no
if [[ -L "$target" ]]; then
  fail "Kept existing link at $target. Check the linked skill before installing."
elif [[ -e "$target" ]]; then
  [[ -f "$target/SKILL.md" && -f "$target/plan" ]] || fail "Kept unrelated folder at $target."
  if [[ -f "$engine/package.sha256" ]]; then
    [[ "$(cat "$engine/package.sha256")" == "$digest" ]] || fail "Kept another version at $target. Move it aside before switching versions."
    installed=yes
  elif [[ -e "$engine" || -L "$engine" || -f "$target/../../../FloorPlanGeneration.Cli/FloorPlanGeneration.Cli.csproj" ]] ||
       ! grep -Fq "$digest" "$target/install.sh" || ! grep -Fq 'engine/floorplan-gen' "$target/plan"; then
    fail "Kept existing skill at $target. Install into a clean profile or keep using the existing launcher."
  fi
fi

make_example() {
  local command="$1" folder="$2" file
  bash "$command" --sample landing --bundle "$folder" > "$stage/report.json"
  for file in index.html design.plan.json plan.svg plan.ifc plan.dxf; do
    [[ -s "$folder/$file" ]] || fail "Missing or empty example file $file."
  done
  grep -Eq '"checksPassed"[[:space:]]*:[[:space:]]*true' "$stage/report.json" ||
    fail "The example failed its design checks."
}

parent="$(dirname "$target")"
mkdir -p "$parent"
stage="$(mktemp -d "$parent/.plan-XXXXXXXX")"
trap 'rm -rf -- "$stage"' EXIT
if [[ "$installed" == no ]]; then
  if [[ -n "$archive" ]]; then
    cp "$archive" "$stage/$package"
  else
    curl -fsSL --retry 3 --proto '=https' --proto-redir '=https' \
      "https://github.com/BhaveshY/floor-plan-generation-engine/releases/download/$version/$package" -o "$stage/$package"
  fi
  checksum=(shasum -a 256)
  if command -v sha256sum >/dev/null; then checksum=(sha256sum); fi
  (cd "$stage" && printf '%s  %s\n' "$digest" "$package" | "${checksum[@]}" -c - >/dev/null) ||
    fail "SHA-256 mismatch for $package. Discarding the download."
  case "$package" in
    *.zip) unzip -q "$stage/$package" -d "$stage" ;;
    *.tar.gz) tar -xzf "$stage/$package" -C "$stage" ;;
  esac
  ready="$stage/ready"
  mv "$stage/Plan Studio/plan-studio" "$ready"
  mv "$stage/Plan Studio" "$ready/engine"
  rm "$ready/engine/Install skill.command"
  printf '%s\n' "$digest" > "$ready/engine/package.sha256"
  cat > "$ready/plan" <<'LAUNCH'
#!/usr/bin/env bash
set -euo pipefail
exec "$(cd -P -- "$(dirname -- "$0")" && pwd)/engine/floorplan-gen" "$@"
LAUNCH
  chmod +x "$ready/plan" "$ready/engine/floorplan-gen" "$ready/engine/runtime/dotnet"
  make_example "$ready/plan" "$stage/proof"
  if [[ -d "$target" ]]; then
    [[ ! -e "$engine" ]] || fail "Another installer created $engine. Try again."
    mv "$ready/engine" "$engine"
    chmod +x "$target/plan"
  else
    mv "$ready" "$target"
  fi
fi

if [[ -n "$example" ]]; then
  make_example "$target/plan" "$example"
  printf 'Drawing: %s/index.html\nEditable project: %s/design.plan.json\n' "$example" "$example"
elif [[ "$installed" == yes || -d "$stage/ready" ]]; then
  make_example "$target/plan" "$stage/check"
fi
printf 'Plan Studio %s is ready. Launcher: %s/plan\n' "$version" "$target"
