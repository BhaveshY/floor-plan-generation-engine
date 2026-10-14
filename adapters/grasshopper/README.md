# Grasshopper component

Generates floor plans inside Grasshopper (Rhino 7 and 8) through the local studio server. No plug-ins or packages.

## Setup

1. Start the server: `scripts\run-web.ps1` (Windows) or `./scripts/run-web.sh`. It serves `http://127.0.0.1:5127`.
2. Drop a Python script component on the canvas (Rhino 7: *GhPython Script*; Rhino 8: *Python 3 Script* or
   *GhPython*).
3. Add the inputs and outputs below, then paste the contents of [`fp_generate.py`](fp_generate.py).

### Inputs

| Name | Type hint | Access | Use |
|---|---|---|---|
| `brief` | str | item | `2 BHK apartment with a study`, `40 x 22 m floor, mostly one-beds` |
| `plate` | Curve | item | optional closed polyline: the floor plate (replaces the brief's plate) |
| `cores` | Curve | list | optional closed polylines: stair/lift cores |
| `entry` | Point3d | item | optional main entrance on the plate edge |
| `input` | str | item | optional engine input document, as JSON text or a `.json` path (a studio plan export works too); wins over `brief` |
| `run` | bool | item | generate when True |
| `bake` | bool | item | bake the shown variant |
| `variant` | int | item | ranked variant, 0 = best |
| `seed` | int | item | optional layout seed |
| `variants` | int | item | optional number of variants (1 to 12) |
| `base_url` | str | item | optional server URL |

### Outputs

`status`, `rooms`, `room_names`, `room_areas`, `units`, `unit_names`, `walls`, `wall_widths`, `doors`, `windows`,
`corridors`, `labels_text`, `labels_pts`. Rooms, units and corridors are closed polylines; walls are centrelines with
their thickness in `wall_widths`; doors and windows are lines across their opening.

Geometry is in metres in world XY: draw plates in a metre document. Baking writes to `FP::Units`, `FP::Rooms`,
`FP::Circulation`, `FP::Walls`, `FP::Doors`, `FP::Windows` and `FP::Labels`, with the engine id in the `fp.id` user
string.

## Tests

```bash
python test_fp_generate.py                                   # offline, with a Rhino geometry shim
FP_URL=http://127.0.0.1:5127 python test_fp_generate.py      # plus live tests against the server
```
