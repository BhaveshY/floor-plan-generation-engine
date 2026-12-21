# Contributing

Thanks for improving Plan Studio by EBA.

## Development

Build from the checkout, then run the [end-to-end workflows](README.md#checking-the-studio-and-exports) that exercise your change.

```bash
dotnet restore FloorPlanGeneration.sln
dotnet build FloorPlanGeneration.sln --configuration Release --no-restore
dotnet pack FloorPlanGeneration.sln --configuration Release --no-build
```

## Contract Changes

- Keep `schemas/*.schema.json`, DTOs, sample inputs, and golden contract fixtures in sync.
- Exercise new diagnostics, checks and schema changes through real project generation, revision and export.
- Breaking JSON changes require a major schema version, migration notes, and new versioned schema URLs.

## Scope

Keep RhinoCommon, Grasshopper SDK, IFC, and other adapter dependencies outside the core engine and CLI unless a dedicated adapter project is added.
