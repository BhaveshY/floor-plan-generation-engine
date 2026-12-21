#!/usr/bin/env bash
# Build the portable macOS distribution from the local .NET 8 SDK. Include
# only the host and the matching runtimes, never the SDK, NuGet cache or fonts
# supplied separately by a design office.
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ "$(uname -s)" != "Darwin" || ! -x .dotnet/dotnet ]]; then
  echo "Run on macOS with a .NET 8 SDK installed in .dotnet." >&2
  exit 1
fi
sdk="$PWD/.dotnet"
version=$("$sdk/dotnet" --list-runtimes | awk '$1 == "Microsoft.AspNetCore.App" && $2 ~ /^8\./ {print $2}' | tail -1)
if [[ -z "$version" || ! -d "$sdk/shared/Microsoft.NETCore.App/$version" || ! -d "$sdk/host/fxr/$version" ]]; then
  echo "The local SDK needs matching 8.x .NET, ASP.NET Core and host runtimes." >&2
  exit 1
fi
arch=$("$sdk/dotnet" --info | awk '/^ RID:/ {print $2; exit}')
case "$arch" in osx-arm64|osx-x64) ;; *) echo "Use a macOS SDK." >&2; exit 1 ;; esac
out="$PWD/outputs"
mkdir -p "$out"
stage=$(mktemp -d "$out/studio-build.XXXXXX")
trap 'rm -rf "$stage"' EXIT
name="Plan Studio"
folder="$stage/$name"
mkdir -p "$folder/runtime/host/fxr" "$folder/runtime/shared/Microsoft.AspNetCore.App" "$folder/runtime/shared/Microsoft.NETCore.App"
cp "$sdk/dotnet" "$sdk/LICENSE.txt" "$sdk/ThirdPartyNotices.txt" "$folder/runtime/"
for part in host/fxr shared/Microsoft.AspNetCore.App shared/Microsoft.NETCore.App; do
  cp -R "$sdk/$part/$version" "$folder/runtime/$part/"
done
"$sdk/dotnet" publish FloorPlanGeneration.Web -c Release --no-self-contained -p:UseAppHost=false -o "$stage/web" --nologo
"$sdk/dotnet" publish FloorPlanGeneration.Cli -c Release --no-self-contained -p:UseAppHost=false -o "$stage/cli" --nologo
mkdir "$folder/studio" "$folder/cli"
for kind in web cli; do
  target=studio
  if [[ "$kind" == "cli" ]]; then target=cli; fi
  cp "$stage/$kind"/*.dll "$stage/$kind"/*.json "$folder/$target/"
  cp -R "$stage/$kind/schemas" "$stage/$kind/samples" "$folder/$target/"
done
mkdir -p "$folder/studio/wwwroot/fonts"
cp "$stage/web/wwwroot/"*.js "$stage/web/wwwroot/"*.css "$stage/web/wwwroot/"*.html "$folder/studio/wwwroot/"
cp "$stage/web/wwwroot/fonts/InterVariable.woff2" "$folder/studio/wwwroot/fonts/"
cp -R "$stage/web/wwwroot/vendor" "$folder/studio/wwwroot/"
cp scripts/start-studio.command "$folder/Start Studio.command"
cp docs/plan-handoff.md "$folder/Read me.md"
cp THIRD-PARTY-NOTICES.md "$folder/"
cp -R licenses "$folder/"
mkdir -p "$folder/plan-studio/agents" "$folder/plan-studio/assets"
cp .agents/skills/plan-studio/{SKILL.md,plan} "$folder/plan-studio/"
cp .agents/skills/plan-studio/agents/openai.yaml "$folder/plan-studio/agents/"
cp .agents/skills/plan-studio/assets/mark.svg "$folder/plan-studio/assets/"
cp scripts/install-skill.command "$folder/Install skill.command"
cat > "$folder/floorplan-gen" <<'LAUNCH'
#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
export DOTNET_ROOT="$root/runtime"
exec "$DOTNET_ROOT/dotnet" "$root/cli/FloorPlanGeneration.Cli.dll" "$@"
LAUNCH
chmod +x "$folder/floorplan-gen" "$folder/Start Studio.command" "$folder/runtime/dotnet"
chmod +x "$folder/plan-studio/plan" "$folder/Install skill.command"
"$folder/floorplan-gen" --sample landing --bundle "$folder/Example" > "$stage/example.json"
CODEX_HOME="$stage/codex" CLAUDE_CONFIG_DIR="$stage/claude" "$folder/Install skill.command" > "$stage/links.log"
"$stage/codex/skills/plan-studio/plan" --sample courtyard --bundle "$stage/site" > "$stage/site.log"
"$stage/claude/skills/plan-studio/plan" --input "$stage/site/design.plan.json" --level B/03 \
  --move unit-north-08-bedroom-3.west=0.30 --bundle "$stage/revised" > "$stage/revised.log"
test -s "$stage/revised/index.html" && test -s "$stage/revised/site.ifc" || exit 1
cd "$stage"
zip -q -r -X "Plan-Studio-$arch.zip" "$name" -x '*/.DS_Store' '*/._*'
mv "Plan-Studio-$arch.zip" "$out/"
echo "Built $out/Plan-Studio-$arch.zip"
