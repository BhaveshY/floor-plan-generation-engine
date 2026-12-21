#!/usr/bin/env bash
# Install the local runtime and Codex skill for the current user.
set -euo pipefail

fail() { printf '%s\n' "$*" >&2; exit 1; }
version=v0.3.0
case "$(uname -s)-$(uname -m)" in
  Darwin-arm64)
    package=Plan-Studio-osx-arm64.zip
    digest=c8ce99294206492649e666d6f0a70a2a96f0def7b2be9b089fd0316a952c57cb ;;
  Darwin-x86_64)
    package=Plan-Studio-osx-x64.tar.gz
    digest=2b07f1ddac9f55653ba5d8b6b18c9de64f97c7860d628830d91d82bb1b2c6dc4 ;;
  Linux-x86_64)
    package=Plan-Studio-linux-x64.tar.gz
    digest=622a3fee51dc926b2a9bbc6daecc43116fc6d79a876c29b35b71a034791ecb19 ;;
  Linux-aarch64|Linux-arm64)
    package=Plan-Studio-linux-arm64.tar.gz
    digest=4f69a3b14a772fe5c143169a25f6c69efcb4c4b2fd4bad604c61b7bca97e590a ;;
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
      "https://github.com/BhaveshY/plan-studio-by-eba/releases/download/$version/$package" -o "$stage/$package"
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
printf 'Plan Studio by EBA %s is ready. Launcher: %s/plan\n' "$version" "$target"
