# Plan Studio

Plan Studio is a local floor plan toolkit for agents. Give Codex or Claude Code a residential brief. It can generate checked alternatives, return a dimensioned sketch, revise a specific room and export a coordinated set of drawings. You can review each result in a single offline HTML file.

## Use with an agent

- **Windows** — Extract the x64 or ARM64 ZIP. Open the **Plan Studio** folder containing **AGENTS.md** in Codex as a local Windows project. Start a chat and type `$plan-studio Show me the Courtyard sample.` The skill and runtime are included. [Windows instructions](docs/windows.txt)
- **Mac** — The portable Mac archive includes its own runtime. Open **Install skill.command** once. In a new chat, use `$plan-studio` in Codex or `/plan-studio` in Claude Code.
- **Source checkout** — With the .NET 8 SDK, open the repository in Codex. The [Plan Studio skill](.agents/skills/plan-studio/SKILL.md) runs `plan.cmd` on Windows and `plan` on macOS or Linux. Run `./scripts/install-skill.command` on macOS or Linux to link it for other projects.

> Use Plan Studio. Show me the Courtyard sample. On level 03 of Building B, grow the bedroom in North 08 by moving the left wall 30 cm. Keep the rest of the site fixed and show me what changed.

The [Courtyard example](samples/floor-plan-generation/courtyard-site.json) has 400 homes in four buildings. The [Garden district example](samples/floor-plan-generation/garden-district-site.json) uses six floor types across 12 buildings and includes three- and four-bedroom apartments. The agent can also start from a [single apartment](samples/floor-plan-generation/apartment-120-input.json) or create a brief from scratch. No design application or model API is required by the engine.

```sh
./.agents/skills/plan-studio/plan --sample courtyard --bundle outputs/first
./.agents/skills/plan-studio/plan --input outputs/first/design.plan.json \
  --level B/03 --move unit-north-08-bedroom-3.west=0.30 --bundle outputs/revised
```

Open `outputs/revised/index.html`. Use **Before** to compare the edit. Choose **Site** to navigate the buildings. Keep `design.plan.json` for the next request. The site IFC includes the placed storeys, and each distinct floor has a local SVG, DXF and building model. See [the handoff guide](docs/plan-handoff.md) for units, constraints, limits and BIM coordination.

## Optional browser studio

If you want the visual app, run one of these commands from the repo folder.

Windows double-click:

```text
scripts\run-web.bat
```

Windows PowerShell:

```powershell
.\scripts\run-web.ps1
```

macOS/Linux:

```bash
./scripts/run-web.sh
```

On macOS you can also double-click `scripts/start-studio.command`. Open [the studio](http://127.0.0.1:5127). Use the same browser and address to see your autosaved draft.

1. Choose **Apartment 120**, type a brief or open a JSON input. The deterministic parser understands common English and German wording. Signed-in Codex and Claude CLIs are optional brief readers.
2. Select an option, choose **Edit**, then select a room. Type a precise size or drag a shared wall. Review the adjacent rooms and use **Run checks** after dragging.
3. **Save** writes a portable `.plan.json` with the brief, input, active option and edits. **Open** regenerates and checks the chosen layout.
4. **Export** downloads checked IFC, DXF and model JSON or prints a scaled A3 sheet. The original hypergraph and legacy adapter payloads remain unavailable for manual edits. **Download plan report** records their freshness separately from validation.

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
- `FloorPlanGeneration.Exchange/` - building model, IFC and DXF writers, with no external CAD dependency.
- `FloorPlanGeneration.Cli/` - command-line runner and drawing exporter.
- `FloorPlanGeneration.Web/` - local web app for editing inputs, generating variants, previewing layouts, and inspecting diagnostics.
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
dotnet test FloorPlanGeneration.sln --no-build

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
  --version 0.1.0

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

Run the .NET tests with the server stopped. Generate the two site bundles above for the review and IFC checks. For the optional browser checks, start the studio on port 5127 with `FLOORPLAN_AI_PROVIDER=off`. The QA tools require Node.js and Python 3.10+ and install separately from the product. The examples use a POSIX shell and [uv](https://docs.astral.sh/uv/).

```sh
npm install --prefix .tools/qa playwright
.tools/qa/node_modules/.bin/playwright install chromium
export NODE_PATH="$PWD/.tools/qa/node_modules"
./.agents/skills/plan-studio/plan --sample garden-district --bundle outputs/district
node scripts/check-review.cjs outputs/revised outputs/district
node scripts/check-studio.cjs outputs/qa outputs/revised/plans/B-03 outputs/district/plans/terrace-ground
./.agents/skills/plan-studio/plan --input outputs/first/design.plan.json --level B/03 \
  --apply-floor outputs/qa/agent-floor.plan.json --bundle outputs/returned
cmp outputs/revised/site.ifc outputs/returned/site.ifc
uv run --python 3.11 --with ifcopenshell --with shapely --with numpy \
  python scripts/check-site.py outputs/revised --before outputs/first --changed B/03 --express
uv run --python 3.11 --with ifcopenshell --with shapely --with numpy python scripts/check-site.py outputs/district
uv run --python 3.11 --with shapely python scripts/check-apartments.py
uv run --python 3.11 --with ifcopenshell --with ezdxf --with shapely --with jsonschema --with pytest \
  python scripts/check-exchange.py outputs/qa/apartment-120 outputs/qa/option-2 outputs/qa/edited outputs/qa/reopened outputs/qa/family
python3 adapters/grasshopper/test_fp_generate.py
```

The studio check saves real downloads and screenshots under `outputs/qa/`. The apartment check measures coverage, access and openings across a fixed matrix of briefs. The exchange check reads the resulting IFC, DXF and JSON back with independent libraries. Test the final files in the target design application before issuing them.

On macOS, `scripts/package-mac.sh` creates a portable archive for the architecture of the local SDK in `.dotnet/`. The archive contains the runtime, agent skill, installer, studio, CLI and handoff guide. It is unsigned.

With Python 3 and the .NET 8 SDK, run `python3 scripts/package-windows.py --arch x64` or `--arch arm64` from any supported build host. The script checks the Microsoft runtime ZIP against its pinned SHA-512 digest, publishes the CLI and editor, generates the Courtyard example and writes a portable project under `outputs/`. Use `--runtime-dir` to reuse a downloaded runtime.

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

Connected apartments use one rectangular envelope, up to four bedrooms and an optional pinned entry. Older single-dwelling inputs keep the band generator unless they enable the connected settings. Site projects use counts, straight halls and aligned vertical cores on stacked residential floors. Individual building studies also support rectangular, L-shaped and moderately irregular orthogonal strategies. Generation is a bounded search. Treat plans as schematic studies and have a professional review clearances, code compliance and construction details. See [the roadmap](docs/roadmap.md).
