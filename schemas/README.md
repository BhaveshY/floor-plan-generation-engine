# Floor Plan Engine Schemas

JSON Schema (draft 2020-12) for engine v3:

- `floor-plan-engine-input.schema.json`: the `EngineInput` document (`src/FloorPlan.Engine/Input/EngineInput.cs`).
- `floor-plan-engine-output.schema.json`: the `EngineOutput` document (`src/FloorPlan.Engine/Output/OutputDtos.cs`), plus an `editResponse` definition for the result of an edit.

The current contract version is `3.0`. Each schema carries a versioned `$id` under `/schemas/3.0/`, and the output reports the same version in `schemaVersion` and `metadata.schemaVersion`. Both files are embedded in the engine: the studio serves them at `GET /api/schemas/input` and `GET /api/schemas/output`. The Pages workflow (`.github/workflows/pages.yml`) publishes them at `/schemas/` and `/schemas/3.0/`.

## Input

- Same shape as 1.2, camelCase. The reader is strict: unknown properties (including `$schema`) are rejected with status `invalid_input` and diagnostic `input.json`.
- Lengths are in `project.units` (`m`, `cm` or `mm`); areas are those units squared. Out-of-range rules (`minCorridorWidth`, `doorWidth`, `gridModule`) are clamped with an `input.value_clamped` warning; `variantCount` is clamped to 1-20.
- Floor plates, holes and fixed elements must be rectilinear (axis-aligned) polygons.
- `generationSettings.layoutMode`: `multi_unit` (default) or `single_dwelling` (uses `program.dwelling`). `staedtebau_v2` is accepted but generated as `multi_unit`.
- Fields that v3 does not use are marked `"deprecated": true` and still accepted: `staedtebau`, `rules.corridorSpine` / `driftToMargin` / `usePortfolioPriors`, `generationSettings.timeLimitMilliseconds` / `weightedVariation` / `recommendVariant` / `critiqueVariants`, `targetUnitTypes[].targetArea` / `minFacadeWidth`, `access.corridorStartPoints` / `corridorEndPoints`, `facade.daylightCapableEdges`.

## Output: changes from 1.2

- Coordinates, lengths and areas are always metres / m² (`metadata.units` is `"m"`), whatever the input units; every room and corridor is an exact axis-aligned rectangle.
- Top level: `status` is `succeeded`, `partial`, `failed` or `invalid_input`; adds `projectName`, `variantCount`, `validVariantCount`, `bestVariantId` and `site` (floor plate rings, bounds, gross area, cores, snapped entrances). `recommendation` and `critique` are gone.
- Variants are ranked (`rank`, `score`, `strategy`, `status` `valid`/`invalid`) and add `windows` (room, location, width, axis, host wall, `span`).
- Doors gain `kind`, `axis`, `hinge`, `swingInto` and `span`; walls gain `sides` (the spaces on each side).
- `metrics` adds net, circulation, core and common-storage areas, unit/room counts, `unitMix` counts, `unitQuality` and `daylight`.
- Removed: `externalId`, `layer` names, the portable hypergraph, `unoccupied` areas and per-variant summaries. `topology` is a containment tree plus one edge per door.

## Version policy

- Patch releases may clarify descriptions or tighten tests without changing accepted or emitted JSON.
- Minor releases may add optional input fields or additive output fields. Consumers should ignore unknown output fields unless pinned to an exact schema.
- Breaking changes require a major version, a new `$id`, and migration notes before replacing the stable schema file names.
