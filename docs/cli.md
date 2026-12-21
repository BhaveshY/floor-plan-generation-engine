# Plan Studio by EBA · Command reference

Run these commands from the repository root with .NET 8. For the installed skill, see the [design workflow](plan-handoff.md).

## Run the CLI directly

```sh
dotnet run --project FloorPlanGeneration.Cli -- --write-sample apartment-120 --output apartment.json
dotnet run --project FloorPlanGeneration.Cli -- --input apartment.json --bundle outputs/home
dotnet run --project FloorPlanGeneration.Cli -- --input apartment.json --export ifc --variant-id variant-01 --output plan.ifc
dotnet run --project FloorPlanGeneration.Cli -- --input apartment.json --export dxf --variant-id variant-01 --output plan.dxf
```

Set `generationSettings.layoutMode` to `single_dwelling` and `program.dwelling.connectedPlan` to true. Start from the [sample](../samples/floor-plan-generation/apartment-120-input.json) to see all required geometry. Dimensions are in metres and +Y is north. Keep the same input and seed when selecting an option. On machines with only the local SDK, use `./.dotnet/dotnet`.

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
- `docs/engine.md` - detailed architecture, schemas, Rhino layer naming, and MVP limitations.
- `docs/rhino-grasshopper-adapter-contract.md` - dependency-free adapter contract for Rhino and Grasshopper projects.
- `docs/roadmap.md` - concise remaining gaps and next integration steps.
- `samples/floor-plan-generation/*.json` - rectangular, L-shaped, moderately irregular, and infeasible sample inputs.

## Local web API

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

Use the local .NET tool feed to install a build from source.

```bash
dotnet pack FloorPlanGeneration.Cli/FloorPlanGeneration.Cli.csproj --configuration Release

dotnet tool install FloorPlanGeneration.Cli \
  --tool-path .tools \
  --add-source FloorPlanGeneration.Cli/bin/Release \
  --version 0.4.0

.tools/floorplan-gen --list-samples
.tools/floorplan-gen --sample rectangular-core --output outputs/rectangular-core-output.json --summary
```

## AI Agent Contract

Claude Code, Codex, and other automation tools should use the structured CLI manifest instead of scraping text from the documentation.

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

## Design Principles

- Headless JSON I/O core.
- Deterministic generation with seed-based variation.
- Honest validation failures with machine-readable diagnostics.
- Standalone Rhino/Grasshopper component in `adapters/grasshopper`.
- Strict CLI JSON parsing: unknown JSON properties fail fast instead of being silently ignored.
- Engine schema version `1.3` with strict input schema, output schema, and compact golden contract fixtures.
- Portable hypergraph output: recursive `DataNode` JSON (`name`, `area`, `angle`, `mergeid`, `final`, `children`, `connected`, `treeNodeMesh`) plus explicit hyperedges and matrices.
- Adapter-facing output metadata for schema version, seed, effective generation settings, floorplate bounds/areas, stable `externalId` values, and predictable layer names such as `FP::Input::Boundary`, `FP::Input::Fixed`, `FP::Generated::Units`, `FP::Generated::Corridors`, and `FP::Generated::Diagnostics`.
