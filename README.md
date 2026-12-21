# Plan Studio

Describe a residential project in Codex. Plan Studio generates a dimensioned drawing you can open offline, an editable project and checked IFC and DXF files. Ask for revisions in the same conversation.

## Install with Codex

Open a writable project in **local Codex** and paste this message.

> Install Plan Studio from https://github.com/BhaveshY/floor-plan-generation-engine for my user. Follow INSTALL.md, generate a sample and show me the interactive drawing.

Choose native Windows or WSL according to where you use Codex. Each has its own skill directory. The runtime is included, and the same skill works across projects. [Installation guide for agents](INSTALL.md) · [Portable downloads](https://github.com/BhaveshY/floor-plan-generation-engine/releases/latest)

In a new chat, try a multi-building project.

> $plan-studio Show me the Waterside campus. In Building B, compare option 2 on levels 3–7. Keep the cores and grid fixed. Show the difference and confirm the other floors stayed unchanged.

## Run from a checkout

Open this checkout with the .NET 8 SDK. The [skill](.agents/skills/plan-studio/SKILL.md) runs `plan.cmd` on Windows and `plan` on macOS and Linux. [Windows ZIP instructions](docs/windows.txt) cover using the self-contained folder directly.

```sh
plan=./.agents/skills/plan-studio/plan
"$plan" --sample campus --bundle outputs/first
"$plan" --input outputs/first/design.plan.json --level B/03-07 --keep cores --keep grid --variant-id variant-02 --preview
"$plan" --input outputs/first/design.plan.json --level B/03-07 --keep cores --keep grid --variant-id variant-02 --bundle outputs/revised
```

Open `outputs/revised/index.html`. Use **Before** or **Changes**. Select **Site** for the whole development. Keep `design.plan.json` for the next change. **Save request** ties your instructions to this exact project.

## Choose a starting point

| Task | Starting point |
| --- | --- |
| One connected apartment | [Apartment 120](samples/floor-plan-generation/apartment-120-input.json) |
| Homes around a stair, lift and shaft | [Landing](samples/floor-plan-generation/landing-floor.json) |
| Irregular plate, angled façade, turns or void | [Gallery](samples/floor-plan-generation/gallery-floor.json), [Bent hall](samples/floor-plan-generation/bent-floor.json), [Courtyard loop](samples/floor-plan-generation/court-floor.json) |
| Compare walks for larger homes and all homes | [Terrace](samples/floor-plan-generation/terrace-floor.json) with `--priority family-access` or `--priority access` |
| Several buildings and a split wing | [Campus](samples/floor-plan-generation/campus-site.json) |
| 1,856 homes across 117 storeys, six floor types and aligned services | [Riverside](samples/floor-plan-generation/riverside-site.json) |
| Earlier corridor design with the same site, for comparison | [Garden district](samples/floor-plan-generation/garden-district-site.json) |
| Existing drawing | `--survey existing.ifc --storey "Level 1" --bundle survey` or `--survey existing.dxf --bundle survey` |
| Print conventions and mandatory limits | [Practice standard](samples/floor-plan-generation/practice-office.json) with `--office` |

Read [the handoff guide](docs/plan-handoff.md) for measured geometry, office templates, approved apartment libraries, site revisions, commands and BIM import. Use `--ai-manifest` for machine-readable options. See [third-party notices](THIRD-PARTY-NOTICES.md) for dependencies.

## Optional browser studio

Run `./scripts/run-web.sh` or `.\scripts\run-web.ps1`. The scripts can prepare a local .NET SDK. The Mac and Windows ZIPs include a **Start Studio** launcher. Open [Plan Studio](http://127.0.0.1:5127), drop in a saved project and select a room. Adjust a highlighted partition or opening, keep selected objects fixed and choose the scope. Apply queued changes, undo or redo, and save the complete ZIP. Text notes stay with you until you give them to the agent.

The [previous single-floor editor](http://127.0.0.1:5127/index.html) is still available for older projects, freehand adjustments and its optional 3D view. Its optional signed-in CLI readers are separate from the headless workflow.

## Run the CLI directly

```sh
dotnet run --project FloorPlanGeneration.Cli -- --write-sample apartment-120 --output apartment.json
dotnet run --project FloorPlanGeneration.Cli -- --input apartment.json --bundle outputs/home
dotnet run --project FloorPlanGeneration.Cli -- --input apartment.json --export ifc --variant-id variant-01 --output plan.ifc
dotnet run --project FloorPlanGeneration.Cli -- --input apartment.json --export dxf --variant-id variant-01 --output plan.dxf
```

Set `generationSettings.layoutMode` to `single_dwelling` and `program.dwelling.connectedPlan` to true. Start from the [sample](samples/floor-plan-generation/apartment-120-input.json) to see all required geometry. Dimensions are in metres and +Y is north. Keep the same input and seed when selecting an option. On machines with only the local SDK, use `./.dotnet/dotnet`.

If you just want to get an output JSON file without opening the web app, run one of these commands.

Windows PowerShell:

```powershell
.\scripts\run-sample.ps1
```

Windows double-click:

```text
scripts\run-sample.bat
```

macOS/Linux:

```bash
./scripts/run-sample.sh
```

The script writes `outputs/rectangular-core-output.json`. If .NET 8 is not installed, the script installs a local copy into `.dotnet/` for this folder.

To try another built-in sample:

```powershell
.\scripts\run-sample.ps1 -Sample l-shaped-core
```

Available sample names:

```bash
dotnet run --project FloorPlanGeneration.Cli -- --list-samples
```

## What is included

- `FloorPlanGeneration/` - deterministic C# engine, geometry validation, topology graph, portable hypergraph output, candidate generation, ranking, diagnostics.
- `FloorPlanGeneration.Exchange/` - measured building model, polygon geometry, drafting and BIM writers.
- `FloorPlanGeneration.Cli/` - headless residential solver, site coordination, survey intake, shared review and command-line runner.
- `FloorPlanGeneration.Web/` - loopback review app and optional single-floor workbench.
- `FloorPlanGeneration.Tests/` - xUnit tests for valid generation and failure diagnostics.
- `schemas/*.schema.json` - published JSON Schema artifacts for the input and output contracts.
- `docs/floor-plan-generation-engine.md` - detailed architecture, schemas, Rhino layer naming, and MVP limitations.
- `docs/rhino-grasshopper-adapter-contract.md` - dependency-free adapter contract for Rhino and Grasshopper projects.
- `docs/roadmap.md` - concise remaining gaps and next integration steps.
- `samples/floor-plan-generation/*.json` - rectangular, L-shaped, moderately irregular, and infeasible sample inputs.

## Quick Start

Run the web app with the helper script. It uses an installed .NET 8 SDK when available and otherwise installs a local SDK under `.dotnet/` for this repo:

```powershell
.\scripts\run-web.ps1
```

If you already have .NET 8 on your PATH, this direct command also works:

```bash
dotnet run --project FloorPlanGeneration.Web --urls http://localhost:5127
```

Then open `http://localhost:5127`.

Useful local web API endpoints:

```bash
curl http://localhost:5127/api/manifest
curl http://localhost:5127/api/samples
curl -X POST http://localhost:5127/api/generate \
  -H "Content-Type: application/json" \
  -d "{\"sampleName\":\"rectangular-core\",\"variants\":1}"
```

Run the CLI sample with the helper script:

```powershell
.\scripts\run-sample.ps1
```

Or, with .NET 8 already on PATH:

```bash
dotnet build FloorPlanGeneration.sln

dotnet run --project FloorPlanGeneration.Cli -- \
  --sample rectangular-core \
  --output outputs/rectangular-core-output.json \
  --summary
```

Validate a contract, cleanup, and feasibility dry run without generating variants:

```bash
dotnet run --project FloorPlanGeneration.Cli -- \
  --sample rectangular-core \
  --validate-only \
  --summary
```

Create a starter input file that you can edit:

```bash
dotnet run --project FloorPlanGeneration.Cli -- \
  --write-sample rectangular-core \
  --output my-first-floorplate.json
```

Print the published JSON Schema artifacts without reading engine input:

```bash
dotnet run --project FloorPlanGeneration.Cli -- --print-input-schema
dotnet run --project FloorPlanGeneration.Cli -- --print-output-schema
dotnet run --project FloorPlanGeneration.Cli -- --print-model-schema
```

Useful CLI overrides:

```bash
dotnet run --project FloorPlanGeneration.Cli -- \
  --sample l-shaped-core \
  --output outputs/l-shaped-output.json \
  --seed 5601 \
  --variants 5 \
  --summary
```

The moderately irregular sample exercises a stepped floorplate with one fixed core:

```bash
dotnet run --project FloorPlanGeneration.Cli -- \
  --sample moderately-irregular-core \
  --output outputs/moderately-irregular-output.json \
  --summary
```

The infeasible sample is expected to return exit code `2` and failed JSON with diagnostics:

```bash
dotnet run --project FloorPlanGeneration.Cli -- \
  --sample infeasible-narrow \
  --summary
```

## Packaged Tool

After packing the CLI, it can be installed as a local .NET tool:

```bash
dotnet pack FloorPlanGeneration.Cli/FloorPlanGeneration.Cli.csproj --configuration Release

dotnet tool install FloorPlanGeneration.Cli \
  --tool-path .tools \
  --add-source FloorPlanGeneration.Cli/bin/Release \
  --version 0.2.0

.tools/floorplan-gen --list-samples
.tools/floorplan-gen --sample rectangular-core --output outputs/rectangular-core-output.json --summary
```

## AI Agent Contract

Claude Code, Codex, and other automation tools should use the structured CLI manifest instead of scraping this README:

```bash
dotnet run --project FloorPlanGeneration.Cli -- --ai-manifest
```

The CLI is designed to be agent-friendly:

- stdout is JSON for generation, validation, schema, sample, and manifest commands.
- `--export ifc|dxf|model|svg` writes the selected drawing to stdout or `--output`. Failed exports report a reason on stderr.
- `--summary` writes compact run status to stderr.
- Omit `--input` and `--sample` to use stdin. `--bundle` accepts an engine input, saved Studio project, or site. It prints a compact report and writes files only after successful checks.
- `--variants` accepts values from `1` through `20`.
- exit code `0` means success, `2` means failed engine/CLI JSON output, `3` means partial output with `--fail-on-partial`, and `64` means usage error.
- Full graph mode includes `topology.hypergraph`. Drawing mode skips the dense matrices while checking physical access and geometry. If the full matrix budget is exceeded, use fewer variants or `--bundle`.

## Checking the studio and exports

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
python scripts/check-exchange.py outputs/commission/Approved/plan outputs/imports/landing/plan outputs/imports/gallery/plan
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

For portable builds run `scripts/package-mac.sh` on macOS with a matching SDK in `.dotnet`, or `python3 scripts/package-windows.py --arch x64` or `--arch arm64` with Python 3 and a .NET 8 SDK. Use `python3 scripts/package-unix.py linux-x64`, `linux-arm64` or `osx-x64` to pair the managed files in the Apple silicon build with another runtime. The Python packagers verify pinned Microsoft archives and accept `--runtime-dir` to reuse them. When publishing, pin the new release and asset digests in both installers and update the installer and portable Windows digests in [INSTALL.md](INSTALL.md).

## Design Principles

- Headless JSON I/O core.
- Deterministic generation with seed-based variation.
- Honest validation failures with machine-readable diagnostics.
- Standalone Rhino/Grasshopper component in `adapters/grasshopper`.
- Strict CLI JSON parsing: unknown JSON properties fail fast instead of being silently ignored.
- Engine schema version `1.3` with strict input schema, output schema, and compact golden contract fixtures.
- Portable hypergraph output: recursive `DataNode` JSON (`name`, `area`, `angle`, `mergeid`, `final`, `children`, `connected`, `treeNodeMesh`) plus explicit hyperedges and matrices.
- Adapter-facing output metadata for schema version, seed, effective generation settings, floorplate bounds/areas, stable `externalId` values, and predictable layer names such as `FP::Input::Boundary`, `FP::Input::Fixed`, `FP::Generated::Units`, `FP::Generated::Corridors`, and `FP::Generated::Diagnostics`.

## Scope

These are residential design studies. Connected single dwellings use a rectangular envelope. The polygon solver supports explicit bays, irregular outlines, voids, fixed zones and piecewise-linear access. The search is bounded and may miss a feasible subdivision. Stairs and lifts reserve space. Professional design and review are needed for stairs, egress, accessibility, structure, glazing performance and services. The handoff is IFC2X3 and layered DXF. Native application import and reload require separate checks. See [the roadmap](docs/roadmap.md).
