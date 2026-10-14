# Changelog

## 3.0.0

A rebuild of the engine, studio and integrations.

- **Engine**: new integer-millimetre geometry kernel; corridor-network search that keeps unit bays within habitable
  depths; mix-balanced unit splitting; zoned unit layouts (living on the facade, bedrooms behind a hall, grouped wet
  rooms); leftover floor becomes tenant storage rows instead of voids; walls, doors and windows derived from the
  room tiling; an independent validator (geometry, coverage, room sizes and proportions, doors, windows,
  reachability, daylight, unit areas) and scorer.
- **Editing**: stateless, validated edits for walls, room edges, doors (add, move, resize, flip, kind, remove, with
  automatic sliding to a free spot), windows, room split/merge/retype and unit type. Edits that would break a valid
  plan are rejected with the reason.
- **Studio**: new canvas-first interface: brief panel, plan canvas with tool pill and overlays, variant strip,
  inspector with overview, schedule and checks; 3D view; SVG, GLB and JSON export; plan import.
- **CLI**: `generate`, `brief`, `validate`, `samples`, `schema`.
- **Grasshopper**: rewritten for the v3 API; plate, cores and entrance can come from Rhino geometry; doors and
  windows as opening spans; bake to `FP::*` layers.
- **AutoCAD 2019**: new plug-in with `FPGENERATE`, `FPIMPORT` and `FPSTUDIO`.
- **Contract**: output schema 3.0 in metres (the v1.2 input format is still accepted). Removed: Städtebau mode,
  hypergraph output, AI provider brief parsing (replaced by a deterministic parser).
- Samples renamed (`rectangular-core`, `l-shaped-core`, `moderately-irregular-core`, `narrow-strip`).

## 0.1.0

- First JSON-in/JSON-out engine, CLI, schema 1.2 and web workbench.
