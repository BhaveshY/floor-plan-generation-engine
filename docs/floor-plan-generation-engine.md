# Floor Plan Generation Engine

This document describes the floor plan generation engine added under `FloorPlanGeneration*`. The core is a dependency-light .NET library with CLI and local web adapters. It can be wrapped by Grasshopper/Rhino components without putting RhinoCommon into the engine itself.

## Architecture

- `FloorPlanGeneration` targets `netstandard2.0` and contains the public `FloorPlanEngine`.
- `FloorPlanGeneration.Schema` defines JSON-serializable DTOs: `EngineInput`, `EngineOutput`, `LayoutVariant`, units, rooms, corridors, walls, openings, labels, diagnostics, metrics, and validation checks.
- `FloorPlanGeneration.Geometry` contains lightweight 2D primitives, polygon cleanup, predicate checks, and facade exposure helpers.
- `FloorPlanGeneration.Generation` contains deterministic seeded candidate generation, unit-mix selection, corridor strategy derivation, room templates, wall/opening/label output, topology output, and hypergraph assembly.
- `FloorPlanGeneration.Topology` emits both a simple graph and a portable hypergraph contract covering floorplate, fixed elements, corridors, units, rooms, walls, doors, facade relationships, incidence, and matrices.
- `FloorPlanGeneration.Cli` is a `net8.0` command-line adapter using `System.Text.Json`.
- `FloorPlanGeneration.Web` is a local `net8.0` ASP.NET Core workbench with sample loading, JSON editing, validation, generation, SVG preview, diagnostics, and output export.
- `FloorPlanGeneration.Tests` contains xUnit coverage for deterministic generation and failure paths.
- `schemas/` contains published Draft 2020-12 JSON Schema artifacts for the input and output contracts.

The public orchestration path is:

1. Normalize missing optional input sections and defaults.
2. Validate the input contract before generation: required outer boundary, finite numbers, positive rule values, supported strictness, unit target ranges, variant-count bounds, and scoring weights.
3. Clean the floorplate, holes, and fixed element polygons.
4. Stop on invalid geometry diagnostics such as self-intersection.
5. Run conservative feasibility checks for usable area and corridor-plus-unit-band depth.
6. Generate deterministic corridor/unit/room candidates from the cleaned input.
7. Split corridor and unit placement intervals around holes and blocking fixed elements.
8. Normalize generated output ordering, bounds, layers, and duplicate corridor connection labels.
9. Build the portable hypergraph: recursive `DataNode` tree, explicit nodes, hyperedges, incidence records, and subdivision/adjacency/area/angle/incidence matrices.
10. Validate geometry containment, overlap, corridor width, doors, fixed-core access, daylight requirements, hypergraph contract integrity, and strict unit-mix constraints.
11. Score each variant and rank valid variants before invalid variants.

## Local Web App

The web app is meant for non-technical users and quick review sessions. It runs locally, uses the same engine library as the CLI, and does not require any external modeling tool.

Windows users can double-click `scripts/run-web.bat`. PowerShell users can run:

```sh
./scripts/run-web.ps1
```

macOS/Linux users can run:

```sh
./scripts/run-web.sh
```

The helper scripts start `FloorPlanGeneration.Web` at `http://localhost:5127`. If a global .NET 8 SDK is not available, the Windows and shell helpers install a local SDK copy into `.dotnet/` for this repo.

The browser workbench supports:

- Opening a local `EngineInput` JSON file.
- Loading bundled samples.
- Autosaving the current draft in the browser.
- Validating without generation.
- Generating variants and selecting between ranked variants.
- Exporting the visible plan preview as SVG.
- Saving the full `EngineOutput` JSON.

The app exposes a small local API:

- `GET /api/health`: returns engine status and bundled sample names.
- `GET /api/manifest`: returns the local API contract for scripts and agents.
- `GET /api/samples`: lists available starter inputs.
- `GET /api/samples/{name}`: returns an `EngineInput` sample JSON file.
- `GET /api/schemas/input` and `GET /api/schemas/output`: return the packaged schema artifacts.
- `POST /api/generate`: accepts `{ input, seed, variants, validateOnly }` and returns a response wrapper containing the full `EngineOutput`.

## Input Schema

The CLI accepts camelCase JSON matching `EngineInput`.

The published schema is `schemas/floor-plan-engine-input.schema.json`. The CLI can print the same artifact without reading input:

```sh
dotnet run --project FloorPlanGeneration.Cli -- --print-input-schema
```

Main sections:

- `project`: `id`, `name`, `units`, `tolerance`, `seed`.
- `floorplate`: required `outer` polygon and optional `holes`.
- `fixedElements`: blocking or non-blocking polygons such as cores, stairs, shafts, and elevators.
- `access`: entry points, vertical core access points, optional corridor centerlines.
- `facade`: optional explicit daylight-capable segments. If omitted, the outer floorplate boundary is treated as daylight-capable.
- `program`: target unit types and room type rules.
- `rules`: minimum corridor width, room size, door width, daylight requirements, and minimum unit area.
- `generationSettings`: variant count, soft time limit, strictness, weighted variation, and scoring weights.

Polygon rings may be open or closed. The engine stores unique vertices internally and reports cleanup diagnostics when it removes duplicate, closing, or collinear points.

Example input:

```sh
samples/floor-plan-generation/rectangular-core-input.json
```

Additional samples:

- `samples/floor-plan-generation/l-shaped-core-input.json`: L-shaped floorplate with a blocking core; expected to produce valid variants.
- `samples/floor-plan-generation/moderately-irregular-core-input.json`: stepped orthogonal floorplate with one blocking core and core access point; expected to produce valid variants.
- `samples/floor-plan-generation/infeasible-narrow-input.json`: deliberately too narrow for the MVP corridor and unit-band heuristic; expected to return failed JSON with no variants.

The CLI uses strict `System.Text.Json` parsing. Unknown JSON properties are rejected with `cli.invalid_json` so misspelled contract fields do not silently fall back to defaults. Sample inputs are covered by schema tests.

## Output Schema

`EngineOutput` contains:

- `projectId`
- `status`: `succeeded`, `partial`, `failed`, or `validated` for `--validate-only`
- `metadata`: schema version, engine version, project units/tolerance, deterministic seed, effective generation settings, predictable layer names, and floorplate bounds/area summaries
- `variants`: ranked `LayoutVariant` results
- `diagnostics`: top-level cleanup, generation, validation, or CLI diagnostics

The published output schema is `schemas/floor-plan-engine-output.schema.json` and can be printed with:

```sh
dotnet run --project FloorPlanGeneration.Cli -- --print-output-schema
```

Each variant contains:

- `variantId`, `externalId`, `seed`, `status`
- `units`, each with stable `externalId`, type, polygon, bounds, layer, area, rooms, facade length, and score
- `rooms`, duplicated at variant level for easier adapters, each with stable `externalId`, bounds, and layer
- `corridors`, with stable `externalId`, polygon, bounds, layer, centerline, width, and connected ids
- `walls`, `doorsOpenings`, `labels`, each with stable `externalId` and predictable generated layer names
- `metrics`: gross area, sellable area, corridor area, net-gross ratio, efficiency, unit-mix match, score
- `validation`: checks with severity, source id, and reason
- `topology`: graph nodes and edges for containment, corridor access, and facade exposure, plus `topology.hypergraph`

`topology.hypergraph` is the portable contract for Rhino, Grasshopper, CLI automation, Codex, Claude Code, and graph-processing scripts. It contains:

- `root`: recursive hypergraph `DataNode` JSON using the same key names as the source hypergraph library: `name`, `area`, `angle`, `mergeid`, `final`, `children`, `connected`, and `treeNodeMesh` with `Area` and `Centroid`.
- `nodes`: flattened floor-plan nodes for DataNodes, floorplate, outside facade, walls, and doors.
- `hyperedges`: multi-member relationships for subdivision, DataNode adjacency, containment, circulation access, facades, constraints, and doors.
- `incidence`: one row per node/hyperedge membership, with stable external ids and member roles.
- `matrices`: deterministic `nodeOrder`, `hyperedgeOrder`, `subdivisionConnectivity`, `adjacencyConnectivity`, `area`, `angle`, and `incidence` matrices.

`metadata.layers` is the adapter-facing layer map. Current keys are `inputBoundary`, `inputHoles`, `inputFixed`, `inputAccess`, `inputFacade`, `units`, `rooms`, `corridors`, `walls`, `doors`, `labels`, `diagnostics`, and `topology`.

External ids use the deterministic URI-like pattern `fp://{projectId}/variants/{variantId}/{category}/{elementId}`. They are intended for Rhino user strings, Grasshopper data tree keys, hypergraph incidence keys, BIM mapping, and compact golden contract tests.

## CLI Usage

Read from a file and write to a file:

```sh
dotnet run --project FloorPlanGeneration.Cli -- --input samples/floor-plan-generation/rectangular-core-input.json --output samples/floor-plan-generation/rectangular-core-output.json
```

Read from stdin and write to stdout:

```sh
dotnet run --project FloorPlanGeneration.Cli -- < samples/floor-plan-generation/rectangular-core-input.json
```

Validate only, without candidate generation:

```sh
dotnet run --project FloorPlanGeneration.Cli -- --input samples/floor-plan-generation/rectangular-core-input.json --validate-only --summary
```

Override the input seed or variant count without editing JSON:

```sh
dotnet run --project FloorPlanGeneration.Cli -- --input samples/floor-plan-generation/l-shaped-core-input.json --seed 5601 --variants 5 --summary
```

`--summary` writes a compact status line to stderr and leaves stdout clean for JSON when no `--output` path is supplied. `--fail-on-partial` returns a non-zero exit code for partial outputs, which is useful in automated checks.

`generationSettings.timeLimitMilliseconds` gives a deterministic work budget. The generator attempts at most one variant per 50 ms of that budget, always attempts one, and emits `generation.work_budget_reached` when the budget limits the count.

## AI Agent CLI Contract

For a visible drawing, use `--bundle <new-directory>` with a floor input, a saved Studio project, or a `plan-studio-site-1.0` document. Repeated floor types are solved once. A site edit uses `--level` to detach one storey before moving the partition or door. The compact JSON response links the drawing, gives totals and lists changed rooms and openings. See the [handoff guide](plan-handoff.md) and [agent skill](../.agents/skills/plan-studio/SKILL.md).

The headless path calls `GenerateForDrawing`. This checks the same floor geometry and physical connections and skips the five dense matrices. The standard `Generate` call keeps the graph contract and fails with `generation.graph_budget` if a request would allocate more than 16 million matrix cells. The optional Studio can opt into a drawing-only fallback with `allowDrawingOnly`.

The CLI exposes its capabilities as JSON.

```sh
dotnet run --project FloorPlanGeneration.Cli -- --ai-manifest
```

The manifest describes supported commands, sample names, schema URLs, stdout, stderr and exit codes.

- Generation, validation, schema, sample, and manifest commands write machine-readable data to stdout unless `--output` is supplied.
- `--summary` writes compact status to stderr so stdout stays parseable.
- Omit `--input` and `--sample` to read JSON from stdin.
- Usage errors return `64`, failed engine output returns `2`, and partial output with `--fail-on-partial` returns `3`.
- `topology.hypergraph` is machine-readable and does not require a Rhino process, so agents can inspect containment, adjacency, door, facade, and matrix relationships directly from JSON.

Schema tooling:

- `--print-input-schema`: writes the current input schema JSON.
- `--print-output-schema`: writes the current output schema JSON.
- With `--output`, schema commands write to the supplied file and do not read stdin or `--input`.

Exit codes:

- `0`: engine status is not `failed`, including `validated`
- `2`: engine returned failed JSON output
- `3`: engine returned partial JSON output and `--fail-on-partial` was supplied
- `64`: CLI argument error

## Grasshopper Adapter Mapping

Recommended MVP Grasshopper components:

- `FP Boundary`: converts the outer floorplate curve and hole curves into `floorplate.outer` and `floorplate.holes`.
- `FP Fixed Elements`: converts core, stair, elevator, shaft, and other fixed curves into `fixedElements`.
- `FP Access`: maps entry points, vertical core access points, and optional corridor guide lines into `access`.
- `FP Program Rules`: builds `program`, `rules`, and `generationSettings` from value lists, sliders, and tables.
- `FP Generate`: calls `FloorPlanEngine.Generate(input)` and returns output JSON plus typed variant objects.
- `FP Variant Picker`: sorts or selects a `LayoutVariant` by rank, score, or id.
- `FP Bake Variant`: maps units, rooms, corridors, walls, doors, and labels to Rhino geometry and layers.
- `FP Diagnostics`: displays top-level and selected-variant diagnostics grouped by severity and source id.
- `FP Topology Graph`: exposes `TopologyGraph.Nodes` and `TopologyGraph.Edges` for adjacency analysis or graph visualization.
- `FP Hypergraph`: exposes `topology.hypergraph.root`, `nodes`, `hyperedges`, `incidence`, and `matrices` for graph visualization, recursive subdivision analysis, or downstream optimization.

See `docs/rhino-grasshopper-adapter-contract.md` for the adapter boundary, component responsibilities, layer policy, external id policy, and failure handling rules.

Grasshopper geometry mapping:

- Closed planar boundary curve -> `floorplate.outer.points`
- Closed planar void curves -> `floorplate.holes`
- Core/stair/elevator/shaft curves -> `fixedElements`
- Corridor guide lines -> `access.corridorCenterlines`
- Door/core points -> `access.entryPoints` and `access.verticalCoreAccess`
- Facade sub-curves -> `facade.segments`
- Value lists/sliders/panels -> `program`, `rules`, and `generationSettings`

## Rhino Layers

Use these layer names when baking:

- `FP::Input::Boundary`
- `FP::Input::Holes`
- `FP::Input::Fixed`
- `FP::Input::Access`
- `FP::Input::Facade`
- `FP::Generated::Units`
- `FP::Generated::Rooms`
- `FP::Generated::Corridors`
- `FP::Generated::Walls`
- `FP::Generated::Doors`
- `FP::Generated::Labels`
- `FP::Generated::Diagnostics`
- `FP::Generated::Topology`

Labels produced by the engine already default to `FP::Generated::Labels`.

## Validation Guarantees

The MVP validates:

- Outer boundary has at least three points, finite coordinates, non-zero area, and no self-intersections.
- Holes and fixed elements are individually valid and contained by the floorplate.
- Clearly unusable floorplates fail before candidate generation when available area is below `rules.minUnitArea` or bounds cannot fit the MVP corridor width plus a unit band.
- Blocking fixed elements and holes are avoided by corridors and units.
- Generated corridors meet minimum width and stay inside the floorplate.
- Generated units stay inside the floorplate, do not overlap holes/fixed elements/corridors/other units, and meet minimum unit area.
- Generated rooms reference existing units, stay inside their units, have positive area, and satisfy configured daylight requirements for bedroom/living room types.
- Generated units have door/opening connections.
- Corridor connection lists include unit ids, vertical access point ids, and fixed core/stair/elevator ids when the corridor touches the fixed element, is face-adjacent, or shares a provided vertical core access point.
- Generated variants and elements expose non-empty `fp://` external ids that are unique within each variant.
- Generated elements use the published generated layer names.
- Each generated variant exposes a valid hypergraph contract with no dangling node, hyperedge, incidence, or matrix references.
- `generationSettings.strictness = "strict"` requires exact target unit counts when target counts are supplied.

Invalid contract values, invalid outer-boundary geometry, and conservative infeasibility checks stop before candidate generation and return failed diagnostics with no fake variants. When generation does run but cannot produce valid layouts, generation failure codes from variants are summarized at the top level.

## MVP Limits

- Geometry operations are lightweight polygon predicates and interval splitting, not a full constructive solid geometry kernel.
- Candidate generation is deterministic and heuristic; it does not solve a global optimization problem.
- Unit rooms are template-based rectangular subdivisions.
- Complex non-orthogonal, highly concave, multi-core, or code-constrained buildings may produce partial or failed variants.
- Facade handling is segment-length based and does not model view quality, obstructions, fire separation, or code-specific egress.
- Validation is architectural sanity checking, not permit-ready building code compliance.
- The engine does not mutate existing RGeoLib, samples, notebooks, or Python API surfaces.

## Connected apartments and BIM handoff

The [worked example](plan-handoff.md) covers the connected apartment solver, agent calls, editing, host import steps and design limits. The `apartment-120` input sets `generationSettings.layoutMode` to `single_dwelling` and `program.dwelling.connectedPlan` to true. The solver searches for independent access, daylight exposure, usable room proportions and low circulation area. A specified entrance, living orientation or open kitchen is a hard constraint. A failed search reports the problem instead of dropping rooms.

`FloorPlanGeneration.Exchange` runs the geometry checks again before building a shared model. It combines matching collinear walls and maps openings back to their hosts. The IFC2X3 writer places extruded walls, a slab and spaces within the storey. In a site file it applies the placement and floor height of each building. Openings use void relationships. Doors and windows fill them, and passages remain open. The layered DXF contains editable plan primitives. Model JSON preserves the individual space outlines and wall aliases for programmatic use.

## Wohnungsteiler Städtebau v2

Set `generationSettings.layoutMode` to `staedtebau_v2` to generate a deterministic rectangular residential floor from the external corners toward a central core.
The mode uses the `staedtebau` input section for façade grid and thickness, north/south mix strings, corridor correction, walls, bathrooms, and kitchens.

Default apartment constraints are 1Z 23–30 m², 2Z 35–55 m², and 3Z 55–85 m², with targets of 26/45/70 m² and minimum façade widths of 3.50/5.00/6.25 m.
Widths use whole façade-grid modules. Apartments stop at their maximum module capacity; remaining inner width is emitted in `variant.unoccupied` instead of being stretched away.

Each v2 variant adds:

- `unit.extras` for corridor-end and core-back areas.
- `unit.clear` for area-effective clear regions.
- `variant.unoccupied` for visible remainder geometry.
- `variant.summary` for gross, clear, circulation, remainder, efficiency, and reconciliation values.
- `staedtebau.*` structured diagnostics for Review Notes.

The Studio exposes these controls and can overlay the existing hypergraph directly on the plan. Run the canonical example with `--sample staedtebau-v2`.
