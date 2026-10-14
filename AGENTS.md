# Agent guide

For AI coding agents working in this repository. Read `README.md` first for what the product does.

## Layout

| Path | Contents |
|---|---|
| `src/FloorPlan.Engine` | The engine. `Geometry` (integer-mm Rect/Region kernel), `Input` (contract DTOs, reader, brief parser, samples), `Generation` (corridor networks, bays, unit layouts, openings), `Validation` (validator, scorer), `Output` (v3 DTOs, writer), `Editing` (stateless edits). |
| `src/FloorPlan.Studio` | ASP.NET Core minimal API (`Program.cs`) and the no-build front end in `wwwroot` (`plan-render.js` drawing, `edit.js` canvas interaction, `app.js` app state/UI, `viewer3d.js` lazy three.js viewer). |
| `src/FloorPlan.Cli` | `floorplan` command line. |
| `tests/FloorPlan.Engine.Tests` | Fuzz, determinism, editing, geometry, reader, parser, schema tests. |
| `tests/FloorPlan.Studio.Tests` | HTTP API tests (`WebApplicationFactory`). |
| `adapters/grasshopper` | `fp_generate.py` component and its tests. |
| `hosts/FloorPlan.AutoCad` | AutoCAD 2019 plug-in (net472, not in `FloorPlan.sln`). |
| `samples/`, `schemas/` | Embedded into the engine; served by the studio. |

## Commands

```bash
dotnet build FloorPlan.sln -c Release
dotnet test FloorPlan.sln -c Release      # all tests must pass before a commit
FP_FUZZ=200 dotnet test tests/FloorPlan.Engine.Tests -c Release   # longer fuzz run
dotnet run --project src/FloorPlan.Studio -c Release -- --urls http://127.0.0.1:5127
```

Stop a running studio before rebuilding it (it locks its DLLs).

## Rules

1. **Determinism.** Same input and seed give byte-identical output. No clock, no unseeded randomness, no
   order-dependent hashing in the engine. Parallel loops must write to indexed slots, never race on shared lists.
2. **Integer millimetres inside, metres outside.** Geometry is `long` mm; conversion happens only in
   `BriefReader` (in) and `PlanWriter` (out).
3. **The validator is independent.** `PlanValidator` must not trust the generator: every check recomputes from
   the plan. A generator fix never weakens a check.
4. **Edits never break a valid plan.** `PlanEditor` rejects an edit that adds a new error unless `force` is set.
   Add a test in `EditingTests` for every new edit op.
5. **Contract changes** go through `Output/OutputDtos.cs`, `schemas/*.schema.json` and `SchemaTests` together
   (the tests compare schema properties with the DTOs).
6. **Front end.** No build step and no framework. Drawing styles live once in `planDrawingCss()`
   (`plan-render.js`) and are shared by the canvas and SVG export. Scripts are served no-cache. The CSP allows only
   same-origin scripts, so no inline scripts or CDNs.
7. **Quality before features.** After changing generation, run the fuzz tests and look at real plans
   (`floorplan generate <sample>` and the studio), not just the scores.
8. C#: explicit types (no `var`), file-scoped namespaces, warnings are errors.

## Gotchas

- SVG lengths are metres: CSS effects with pixel-sized blurs or shadows on plan elements become metre-sized.
- Output polygons are closed rings (the last point repeats the first).
- The AutoCAD plug-in only references `accoremgd`/`acdbmgd`, so it also runs in `accoreconsole`. Script paths
  must not contain spaces; on a German AutoCAD prefix built-in commands with `_`.
