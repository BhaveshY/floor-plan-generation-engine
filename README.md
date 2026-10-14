# EBA Floor Plan Engine

Generates residential floor plans from a floor plate and a brief: corridor floors with a unit mix, or a single
apartment with a room programme. Every plan is validated independently, scored, and can be edited in the browser
studio, where walls, doors, windows and rooms are re-validated on every change.

- **Engine** (`src/FloorPlan.Engine`): deterministic .NET 8 library. JSON in, ranked variants out.
- **Studio** (`src/FloorPlan.Studio`): local web app for briefing, generating, editing, 3D and export.
- **CLI** (`src/FloorPlan.Cli`): headless `floorplan generate | brief | validate | samples | schema`.
- **Grasshopper** (`adapters/grasshopper`): paste-in component for Rhino 7/8.
- **AutoCAD 2019** (`hosts/FloorPlan.AutoCad`): `FPGENERATE`, `FPIMPORT` and `FPSTUDIO` commands.

## Quick start

```powershell
./scripts/run-web.ps1          # Windows
```

```bash
./scripts/run-web.sh           # macOS / Linux
```

The script uses a global .NET 8 SDK, or installs one into `./.dotnet` (no admin rights), then serves the studio at
**http://127.0.0.1:5127**. Type a brief (`2 BHK apartment with a study and a balcony`,
`42 x 22 m floor, mostly one-beds, 1.8 m corridor`) or set the plate, core and unit mix on the left.

## Studio

| Area | What it does |
|---|---|
| Top bar | Plan / 3D, undo / redo, Export (plan JSON, SVG, GLB, all variants, input JSON, API request) |
| Left | Brief, plate size and core, unit mix or room programme, rules. Changes regenerate after a short pause. |
| Canvas | Select (V), add door (D), add window (W), split room (S). Drag walls, doors and windows; scroll to zoom, drag to pan. Overlays: furniture, labels, dimensions, circulation, room connections, unit outlines, grid. |
| Bottom | Ranked variants with unit mix, efficiency and validity. |
| Right | Overview (verdict, KPIs, mix against target), Schedule (rooms and units), Checks (every validation finding), and the inspector for the selected element. |

Edits are sent to the engine (`POST /api/edit`). An edit that would introduce a new validation error is rejected
with the reason, so a valid plan stays valid. Drafts are kept in the browser's local storage.

## CLI

```bash
dotnet run --project src/FloorPlan.Cli -c Release -- generate samples/l-shaped-core.json -o out.json
dotnet run --project src/FloorPlan.Cli -c Release -- generate rectangular-core --best -o plan.json
dotnet run --project src/FloorPlan.Cli -c Release -- brief "2 BHK apartment with a study" --generate --best -o plan.json
dotnet run --project src/FloorPlan.Cli -c Release -- validate plan.json
dotnet run --project src/FloorPlan.Cli -c Release -- samples
dotnet run --project src/FloorPlan.Cli -c Release -- schema input
```

JSON goes to stdout (or `-o`), a one-line summary to stderr. Exit codes: `0` success or partial, `1` usage or
invalid input, `2` no valid plan. `--best` writes a *plan document* (`{kind, site, input, variant}`): the format the
studio exports and imports, and AutoCAD `FPIMPORT` reads.

## HTTP API

The studio binds to loopback only and accepts `localhost` / `127.0.0.1` host headers.

| Method | Path | Body | Returns |
|---|---|---|---|
| GET | `/api/health` | | engine version |
| GET | `/api/samples`, `/api/samples/{name}` | | sample list / input document |
| GET | `/api/schemas/{input\|output}` | | JSON schema |
| POST | `/api/brief` | `{text}` | `{understood, dwelling, seed, input}` |
| POST | `/api/generate` | `{input}` or `{brief}` or `{sampleName}`, optional `seed`, `variants` | `{status, bestVariantId, understood, input, output}` |
| POST | `/api/edit` | `{input, variant, command}` | `{accepted, message, variant, newErrors, range}` |
| POST | `/api/validate` | `{input, variant}` | as `/api/edit` |

Edit commands (`command.op`): `move_wall`, `move_room_edge`, `wall_range`, `split_room`, `merge_rooms`,
`set_room_type`, `add_door`, `move_door`, `resize_door`, `flip_door`, `set_door_kind`, `remove_door`, `add_window`,
`move_window`, `resize_window`, `remove_window`, `set_unit_type`, `revalidate`.

Input and output are described by `schemas/floor-plan-engine-{input,output}.schema.json` (schema 3.0, metres).
The input format is the v1.2 one; fields v3 no longer uses are still accepted.

## Grasshopper and AutoCAD

- **Grasshopper**: see [`adapters/grasshopper/README.md`](adapters/grasshopper/README.md). Brief, input file, or a
  plate and cores drawn in Rhino; outputs rooms, units, walls, doors, windows and labels; optional bake to `FP::*`
  layers.
- **AutoCAD 2019**: see [`hosts/FloorPlan.AutoCad/README.md`](hosts/FloorPlan.AutoCad/README.md). `FPGENERATE` turns
  a closed polyline (and core polylines) into a drawn plan; `FPIMPORT` draws any plan JSON on `FP-*` layers.

Both talk to the running studio server, so start it first.

## How generation works

See [`docs/how-it-works.md`](docs/how-it-works.md). In short: an integer-millimetre rectilinear kernel; a search
over corridor networks that leaves bays of habitable depth (5 to 12.5 m); bays split into units by dynamic
programming against the target mix; each unit laid out from zoned templates (living zone on the facade, private
zone behind a hall, wet rooms grouped) and scored; walls, doors and windows derived from the room tiling; then an
independent validator and scorer.

## Development

```bash
dotnet build FloorPlan.sln -c Release
dotnet test FloorPlan.sln -c Release            # FP_FUZZ=200 for a longer fuzz run
python adapters/grasshopper/test_fp_generate.py # FP_URL=http://127.0.0.1:5127 adds live tests
dotnet build hosts/FloorPlan.AutoCad -c Release # needs AutoCAD 2019 installed
```

Agents: read [`AGENTS.md`](AGENTS.md).
