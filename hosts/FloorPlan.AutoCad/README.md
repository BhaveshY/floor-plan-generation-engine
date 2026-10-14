# AutoCAD 2019 plug-in

Three commands that use the local studio server:

| Command | Does |
|---|---|
| `FPGENERATE` | Select a closed polyline (the floor plate), optionally core polylines, pick the entrance, type a brief. The best plan is drawn in place and saved as a plan JSON next to the drawing (or in `%TEMP%` for an unsaved one). |
| `FPIMPORT` | Draws a plan JSON: a studio *Plan JSON* export, `floorplan generate --best` output, or a full engine output (best variant). Asks for the insertion point. |
| `FPSTUDIO` | Opens the studio in the browser. |

Drawings follow `INSUNITS` (millimetres when unset; metres, centimetres, inches and feet also work). Layers:
`FP-WALL` (solid walls cut at openings), `FP-DOOR` (leaf and swing), `FP-WINDOW`, `FP-ROOM`, `FP-UNIT`,
`FP-CIRCULATION`, `FP-CORE`, `FP-TEXT` (room name and area).

## Build and load

```powershell
dotnet build hosts/FloorPlan.AutoCad -c Release
```

Needs AutoCAD 2019 at `C:\Program Files\Autodesk\AutoCAD 2019` (or `-p:AutoCad2019Dir=...`). Load
`bin\Release\net472\FloorPlan.AutoCad.dll` with `NETLOAD`, from a folder in AutoCAD's trusted paths. Start the server
first (`scripts\run-web.ps1`); set the `FP_URL` environment variable if it runs on another port.

## End-to-end test

```powershell
./hosts/FloorPlan.AutoCad/test/run-e2e.ps1
```

Runs both commands in `accoreconsole` with an isolated, throw-away AutoCAD profile (the trusted path is set only
there), checks the entity counts per layer, and writes `import.dxf` and `generate.dxf` to the output folder.
`FPGENERATE` needs the studio running (`-Url`, default `http://127.0.0.1:5127`).
