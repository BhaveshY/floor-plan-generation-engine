# Contributing

```bash
dotnet build FloorPlan.sln -c Release
dotnet test FloorPlan.sln -c Release
python adapters/grasshopper/test_fp_generate.py
```

All of these must pass before a pull request. See `AGENTS.md` for the rules that keep generation deterministic,
validation independent and edits safe.

## Contract changes

Keep `src/FloorPlan.Engine/Output/OutputDtos.cs`, `schemas/*.schema.json` and `SchemaTests` in sync. Breaking
changes need a new schema version and a note in `CHANGELOG.md`.

## Scope

RhinoCommon, AutoCAD and other host dependencies stay in `adapters/` and `hosts/`, never in the engine.
