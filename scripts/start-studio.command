#!/usr/bin/env bash
# Double-click on macOS. The same launcher works from the source checkout or
# from the portable package, whose runtime and server are next to this file.
set -euo pipefail
cd "$(dirname "$0")"
port=5127
url="http://127.0.0.1:$port"
ready() {
  curl --noproxy '*' -fsS --max-time 2 "$url/api/health" 2>/dev/null | grep -Eq '"engine"[[:space:]]*:[[:space:]]*"FloorPlanGeneration"'
}

if ready; then
  echo "Plan Studio by EBA is running at $url"
  if [[ "$*" != "--no-browser" ]]; then open "$url"; fi
  exit 0
fi
echo "Plan Studio by EBA • $url"
echo "Keep this window open while working. Press Control-C to stop the local server."
if [[ "$*" != "--no-browser" ]]; then
  launcher=$$
  (
    for ((attempt=0; attempt<180; ++attempt)); do
      kill -0 "$launcher" 2>/dev/null || exit 0
      if ready; then open "$url"; exit 0; fi
      sleep 1
    done
  ) &
fi
if [[ -x runtime/dotnet && -f studio/FloorPlanGeneration.Web.dll ]]; then
  cd studio
  export DOTNET_ROOT="$PWD/../runtime"
  exec "$DOTNET_ROOT/dotnet" FloorPlanGeneration.Web.dll --urls "$url"
fi
exec ./run-web.sh "$port"
