# Plan Studio by EBA · End-to-end verification

Run the end-to-end workflows on a fresh output directory with the built launcher. The scripts also accept the portable Mac launcher. Start Studio on port 5127 for the browser round trip. The QA tools install separately from the product. The examples below use a POSIX shell, Python 3.11 and Node.js.

```sh
python3 -m venv .venv
. .venv/bin/activate
python -m pip install ifcopenshell pytest ezdxf numpy shapely jsonschema
npm install --prefix .qa playwright
export NODE_PATH="$PWD/.qa/node_modules"
.qa/node_modules/.bin/playwright install chromium

plan=./.agents/skills/plan-studio/plan
python scripts/check-agent-workflow.py --plan "$plan" --output outputs/commission
python scripts/check-survey.py --plan "$plan" --output outputs/imports
node scripts/check-workspace.cjs outputs/live "$plan"
python scripts/check-exchange.py 'outputs/commission/Paired edit/plan' outputs/commission/Approved/plan outputs/imports/landing/plan outputs/imports/gallery/plan
python scripts/check-site.py 'outputs/commission/Campus revised' --before outputs/commission/Campus \
  --changed B/03,B/04,B/05,B/06,B/07 --express
python scripts/check-site.py 'outputs/commission/District revised' --before outputs/commission/District \
  --changed B02/03,B02/04,B02/05,B02/06,B02/07 --topology
python scripts/check-site.py 'outputs/commission/Riverside revised' --before outputs/commission/Riverside \
  --changed B02/03,B02/04,B02/05,B02/06,B02/07
python scripts/check-site.py 'outputs/commission/New mix' --before 'outputs/commission/Riverside revised' \
  --changed B02/03,B02/04,B02/05,B02/06,B02/07 --topology
"$plan" --sample courtyard --bundle outputs/courtyard
"$plan" --input outputs/courtyard/design.plan.json --level B/03 --move unit-north-08-bedroom-3.west=0.30 --bundle outputs/bedroom
node scripts/check-review.cjs outputs/bedroom 'outputs/commission/Riverside revised'
```

The live workflow compares the entire downloaded ZIP with an independent command-line run. The offline workflow navigates the full building schedule at multiple viewport widths. The exchange checks reopen DXF and IFC with independent readers. Add `--duplex /path/to/Duplex_A_20110907.ifc` to the survey run for the [public Duplex A model](https://github.com/compas-dev/compas_ifc/blob/0daa70547a272302db3d970066b366b569eab106/data/Duplex_A_20110907.ifc). External drawings stay outside the product.

For portable builds run `scripts/package-mac.sh` on macOS with a matching SDK in `.dotnet`, or `python3 scripts/package-windows.py --arch x64` or `--arch arm64` with Python 3 and a .NET 8 SDK. Use `python3 scripts/package-unix.py linux-x64`, `linux-arm64` or `osx-x64` to pair the managed files in the Apple silicon build with another runtime. The Python packagers verify pinned Microsoft archives and accept `--runtime-dir` to reuse them. When publishing, pin the new release and asset digests in both installers and update the installer and portable Windows digests in [INSTALL.md](../INSTALL.md).
