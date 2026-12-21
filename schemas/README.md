# Plan Studio by EBA · Schemas

## Agent inputs

Use the packaged schemas with the same executable that generates each design. The CLI writes raw schemas to stdout. The local API also serves them under `/api/schemas/{kind}`.

| Input | CLI | Schema |
| --- | --- | --- |
| Residential polygon brief | `--print-floor-schema` | [Floor](plan-studio-floor.schema.json) |
| Multi-building schedule | `--print-site-schema` | [Site](plan-studio-site.schema.json) |
| Office standards and apartment library | `--print-office-schema` | [Office](plan-studio-office.schema.json) |
| Review handoff | `--print-request-schema` | [Request](plan-studio-request.schema.json) |

The schema for a site describes the schedule and allowed floor types. Validate its individual briefs against their own schemas. A survey may have an empty mix until the designer confirms the programme. Generation checks relationships, coverage, connectivity and project limits. Keep saved projects intact for `--request`, which matches the exact text of the original project.

## Engine and exchange artifacts

- `floor-plan-engine-input.schema.json`: accepted `EngineInput` contract.
- `floor-plan-engine-output.schema.json`: emitted `EngineOutput` contract, including each variant's simple topology graph and portable hypergraph (`DataNode` tree, nodes, hyperedges, incidence, and matrices).
- `building-model.schema.json` describes `--export model`. Its independent `schemaVersion` is `1.0`.
- `studio-edited-plan.schema.json` describes the manual geometry report and its validation state. Use Save in the studio to get a reopenable project.

The current contract version is `1.3`. The stable file names above point at the current supported contract; each schema also carries a versioned `$id` under `/schemas/1.3/`, and engine output reports the same version in `metadata.schemaVersion`.

The [Plan Studio by EBA Pages workflow](https://github.com/BhaveshY/plan-studio-by-eba/actions/workflows/pages.yml) publishes the interactive example and the schemas. Use the base URL `https://bhaveshy.github.io/plan-studio-by-eba` for current downloads. The archived 1.2 files keep their original identifiers.

- `/schemas/floor-plan-engine-input.schema.json`
- `/schemas/floor-plan-engine-output.schema.json`
- `/schemas/1.3/floor-plan-engine-input.schema.json`
- `/schemas/1.3/floor-plan-engine-output.schema.json`
- `/schemas/building-model.schema.json` and `/schemas/1.3/building-model.schema.json`
- `/schemas/studio-edited-plan.schema.json` and `/schemas/1.3/studio-edited-plan.schema.json`

The previous contract remains available under `schemas/1.2/`. Keep its snapshots unchanged when adding schemas.

If this is the first Pages deployment for the repository, configure Pages to use GitHub Actions as the source, then run the workflow once.

## CLI

Print the current schemas without reading engine input:

```sh
dotnet run --project FloorPlanGeneration.Cli -- --print-input-schema
dotnet run --project FloorPlanGeneration.Cli -- --print-output-schema
dotnet run --project FloorPlanGeneration.Cli -- --print-model-schema
```

Write a schema artifact to a file:

```sh
dotnet run --project FloorPlanGeneration.Cli -- --print-input-schema --output /tmp/floor-plan-engine-input.schema.json
```

## Version Policy

- Patch releases may clarify descriptions or tighten tests without changing accepted or emitted JSON.
- Minor releases may add optional input fields or additive output fields. Consumers should ignore unknown output fields unless pinned to an exact schema.
- Breaking changes require a major version, a new `$id`, and migration notes before replacing the stable schema file names.
- The CLI remains strict for input JSON: unknown input properties are rejected so misspelled contract fields do not silently fall back to defaults.
