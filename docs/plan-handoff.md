# Plan Studio by EBA

Describe the site and the decisions that matter to your agent. The agent turns that brief into geometry, checks alternatives and returns a drawing. All layout, measurement and export commands run locally. Your agent provider handles what you send in chat.

> Use Plan Studio. Open the Waterside campus example. Keep the cores and grid fixed. Show me what option 2 changes in Building B on levels 3 through 7. Check that the other floors stay the same and show me the revised floor and the changes.

## Start once

- **Codex from a URL** — ask local Codex to install Plan Studio by EBA from https://github.com/BhaveshY/plan-studio-by-eba following INSTALL.md. It installs the skill and engine for this user and returns an offline drawing.
- **Windows ZIP** — extract the entire folder and open the inner **Plan Studio** folder containing **AGENTS.md** as a local Windows Codex project. Use native Windows PowerShell. The runtime is included. The starter drawing is in **Example\index.html**.
- **Mac ZIP** — extract to a permanent location and open **Install skill.command** once. It links the bundled skill for Codex and Claude Code and preserves existing installations. The portable Mac build includes its runtime and is unsigned.
- **Source checkout** — use the .NET 8 SDK. Open the checkout in Codex, or point an agent to `.agents/skills/plan-studio/SKILL.md`. On macOS or Linux, `./scripts/install-skill.command` builds and links the skill for other projects. Run it again after changing the source. Read-only installations use the last build.

Start a new chat. Use `$plan-studio` in Codex or `/plan-studio` in Claude Code where the skill is installed. No browser server, second AI connection, design application or API key is required by the toolkit.

## Review and revise

Open **index.html** offline. Choose a building, level and unit, then select a room. **Walks** shows routes from apartment doors to the nearest core door. A dashed rectangle shows a measured clear area in the selected room. Look for flagged rooms and small labels. Use **Measure** for an approximate two-point distance. Zoom in and drag to pan.

Select a room, home or shared zone and use **Keep fixed**. To adjust a room, choose a wall or opening, check the arrow and enter centimetres. **Apply to** shows the affected storeys. **Save request** downloads a request tied to the exact saved project. Give the agent this request with its **design.plan.json** or paste **Copy request** into chat. An offline review never sends messages. It needs the rest of the folder for file downloads.

Moving a partition in a polygon apartment keeps each door and passage connected to the same rooms at the same width. If a move would remove that connection, `move.access` reports the opening, how much shared wall it needs and how much remains. Keep the saved original. A smaller move may fit. Only move a second partition when the design brief permits it.

Exterior windows keep their positions and widths. If the partition would run into a window, `move.window` identifies that opening. Reduce the move or include an explicit, agreed window shift in the same revision. Use `--keep facade` to lock the entire elevation. Earlier projects reopen with their original glazing. Use version 0.4.0 or later to open new revisions containing window records.

For immediate changes, start **Start Studio.command** on Mac or **Start Studio.cmd** on Windows. From source run `scripts/run-web.sh` or `scripts/run-web.ps1`. Open [local Studio](http://127.0.0.1:5127). Drop in a whole site, a floor or a JSON brief. **Apply changes** checks the queued geometry. Notes in **For your agent** remain for the agent to read. A failed operation keeps the current drawing. **Undo** and **Redo** move through this session. Use **Save → All files** to keep a complete revision before closing. The older single-floor editor remains at [index.html](http://127.0.0.1:5127/index.html).

## Reproduce the workflow

Below, `plan` stands for `./floorplan-gen` in the Mac ZIP, `./.agents/skills/plan-studio/plan` in a Unix checkout, or `& ".\.agents\skills\plan-studio\plan.cmd"` in Windows PowerShell. Choose a new output directory every time. All inputs are UTF-8. Commands also accept JSON on stdin.

```sh
plan --sample campus --bundle first
plan --input first/design.plan.json --level B/03-07 --variant-id variant-02 --keep cores --keep grid --preview
plan --input first/design.plan.json --level B/03-07 --variant-id variant-02 --keep cores --keep grid --bundle revised
```

Read `scope` before applying a change. `B/03` means the third storey from the bottom. `B/03-07` is inclusive. `"B/*"` selects the whole building. `type/gallery` selects every instance of that floor type in the site. Subsets detach from the repeated type. Reusing an old request against another save fails.

```sh
plan --input revised/design.plan.json --request request.json --bundle next
plan --sample apartment-120 --bundle home
plan --input home/design.plan.json --move "Bedroom 1.east=0.30" --bundle home-v2
```

Read `moves.json` for eligible objects by room. Each entry describes a segment, a direction and a command target. Multiply metres along the displayed direction by `sign`. A positive room-side edit grows that room. A positive opening edit follows its host, and a positive polygon wall edit moves to its left. Local directions stay fixed when the building rotates. An edit can move adjacent rooms and attached openings. Inspect `changes.json`. Movement limits and locked objects are checked on application.

## Start with an existing drawing

```sh
plan --survey existing.ifc --bundle levels
plan --survey existing.ifc --storey "Level 1" --bundle survey
plan --survey existing.dxf --units mm --layer outline=BOUNDARY --layer core=STAIR --layer route=HALL --bundle traced
```

Review `survey.svg`, `survey.json` and the warnings first. Use a unique storey name or IFC GlobalId. Match source units against a known dimension. Only set an override when confirmed. A survey is a measured reference. It can recover a connected slab, holes, axes and fixed geometry. It leaves the apartment programme to the designer. Disjoint outlines require a decision about the intended plate.

DXF reads lines and polylines, including connected edge networks. Use repeated `--layer role=source-name` for outline, void, grid, core, stair, lift, shaft, column, service, route, wall, space, door, window or ignore. Expand blocks and resolve curves in the source drawing. IFC reads horizontal storey placements, supported swept profiles and opening relationships. Complex solids, uncertain axes, curved profiles and unresolved geometry need review. The survey stores the placement separately so work can continue in local metres. Supply missing routes and confirm their widths before solving the returned `brief.json`.

## Build a brief

Use `plan --write-sample landing --output brief.json`, then replace the example constraints. The templates and schemas travel with the executable. Coordinates use local metres with +X right and +Y up.

| Starting point | What it describes |
| --- | --- |
| `apartment-120` | Connected rectangular apartment with a pinned entrance, a kitchen and a living area. Edit `program.dwelling`. |
| `landing` | Three homes at a shared landing with a stair, lift and shaft. |
| `gallery` | Five homes along an external gallery with an angled façade. |
| `bent` | Six homes with a bent corridor between stairs. |
| `court` | Eight homes around a courtyard with a circulation loop. |
| `terrace` | Sixteen homes along a straight corridor, two cores and twenty alternatives. |
| `campus` | Four buildings, an offset wing, different floor heights, a setback and 31 storeys. |
| `riverside` | Twelve blocks with aligned grids, six polygon floor types and 1,856 homes across 117 storeys. |
| `courtyard` | Four buildings with 400 apartments on 25 storeys. |
| `garden-district` | Earlier corridor study on the same site as Riverside. Several kitchens need review. |

**Polygon floor** — `plan-studio-floor-2.0` takes `outline` and optional `voids` as rings of `{"x":0,"y":0}` points. Include `fixed` zones, `circulation` polylines with widths, entrance points, explicit grids and excluded façade spans as applicable. A route may have an exact outline as well as an axis. Use `mix` for total counts of `studio`, `one_bed`, `two_bed`, `three_bed` and `four_bed`. Include any assigned `bays` in those counts. Set gross apartment bounds with `areaM2`. Give the solver an explicit bay or room arrangement when a constrained subdivision defeats its bounded search. Provide `northDegrees` for a local north offset.

**Site** — `plan-studio-site-1.0` defines `plans` once and repeats their keys in each building's `levels` from the bottom upwards. A building has `id`, `x`, `y` and optionally `baseElevation`, `floorHeight` or an array of `heights`. Use `angleDegrees` for arbitrary counterclockwise placement or `rotation` for quarter turns. Use `wingOf` for an independently placed stack in the same building. Give each stack its own aligned cores and ground entrance. `requireSharedGrid` and `minimumWetOverlap` can reject incompatible adjacent floors. Check `coordination.json` for room overlaps, elevations, shaft gaps, rotated exposure and unresolved checks. The toolkit does not design connections between offset wings.

The upper limits include 128 stacks, 128 floor types, 256 storeys per stack, 2,000 storeys and 100,000 rooms per site. Polygon floors accept up to 256 homes and 1,024 rooms and common spaces combined. These are input limits. Working capacity depends on geometry, alternatives and available memory. Reuse typical definitions and issue large developments in coordinated groups.

## Revise an apartment stack

The following changes one home on each of five storeys. Preview the affected addresses, counts and wet-room alignment. A change to a typical plan creates a separate floor type for the affected levels.

```sh
plan --sample riverside --bundle district
plan --input district/design.plan.json --level B02/03-07 --convert unit-13=studio --keep cores --keep grid --preview
plan --input district/design.plan.json --level B02/03-07 --convert unit-13=studio --keep cores --keep grid --bundle district-v2
```

In the report, `checks.mix` counts all placed homes. `checks.reviewFloorTypes` links furniture, glazing and privacy flags to the corresponding `plans/<type>/assessment.json`. Counts include repeated levels. Read `coordination.json` for the wet-room footprints and the limits of these checks. A successful export can still have items to review.

Use `--keep` for any opening that must stay put. Converting a home or applying an office type can replace earlier opening moves inside it. The report names those openings. A conflicting lock blocks the revision. For longer design sessions, revise the floor under `plans/<type>/design.plan.json`, then attach it with `--apply-floor` and the target `--level`. Reattach periodically since each floor remembers the last 32 revisions. A stale copy cannot overwrite an intervening edit.

## Compare options without losing approved geometry

```sh
plan --sample terrace --priority family-access --bundle family
plan --input family/design.plan.json --priority access --bundle all-homes
plan --write-sample practice-office --output office.json
plan --sample landing --office office.json --approve unit-01=west --bundle approved
```

Use `--keep` repeatedly for room, home, wall or opening IDs, `cores`, `grid`, `circulation`, `outline` or `facade`. The façade includes openings. Release items explicitly with `--release`. When a requested option conflicts, inspect the diagnostic and any measured alternatives in `evidence`. The search does not relax constraints automatically.

- Rank with `balanced`, `family-access`, `access`, `daylight`, `usable-area`, `furniture`, `privacy`, `services`, `simplicity` or `circulation`. `assessment.json` records the candidates and selected measurements. The review surfaces up to three distinct trade-offs.
- Walks use shared circulation axes and entrance offsets. Family walks include homes with at least three bedrooms. Glazing ratio measures glass area divided by usable room area. Clear sizes describe a rectangle inside the wall faces.
- Furniture checks reserve one representative object and an approach clear of door zones. Select a room to see the reserved area around the measured symbol. The first edge of `fit.reserved` in `assessment.json` is the back of the object. Sketch and print use that placement. A failed fit leaves the object off the drawing and flags the room. Additional furniture and fixtures are illustrative.
- Set required minimum clear spans and usable areas by room use, maximum walks, maximum shaft gaps, minimum glazing, privacy and furniture fit in `office.json`. A profile can also control drawing scale, label size, room names, stamp content, door symbols and line weights. Inspect `print.json` for small labels. Print `print.svg` at 100% on a page large enough for the reported dimensions.
- Save a complete apartment with `--approve unit-id=type-name`. Use the resulting `--office approved/office.json` with `--use unit-id=type-name` on a matching shell. Append `~` for a mirror. Reuse preserves local dimensions and reruns the geometry checks. Set absolute counts with repeated `--mix type=count` or change one polygon home with `--convert unit-id=type`.
- For a separately edited floor use `plan --input first/design.plan.json --level B/03 --apply-floor edited.plan.json --bundle attached`. Use the latest save from that floor and review the before and after drawings. The site rechecks protections and connections.

## Drawing and BIM handoff

| File | Purpose |
| --- | --- |
| `index.html` | Offline drawing, measurement and change request |
| `design.plan.json` | Editable source, including the original brief where present |
| `plan.svg` and `plan.dxf` | Dimensioned sketch and layered 2D CAD coordinates in local metres |
| `plan.model.json` | Spaces, walls, openings, physical hosts, stable IDs and wall end profiles |
| `previous.svg` and `changes.svg` | Previous drawing and revision overlay with grey retained work, dashed removals and black additions |
| `plan.ifc` | IFC2X3 for a standalone floor |
| `site.svg` and `site.ifc` | Ground-level overview and the placed development with buildings and storeys. Distinct local drawings are under `plans/<type>/`. |

For a site check a ground entrance, an upper core, an apartment and a window after import. Confirm rotation, storey elevations, units, origin and sample dimensions. Courtyard has 60 × 18 m building footprints with B/03 at +6.10 m. Compare a representative unchanged object ID and a changed opening across reloads. Preserve the earlier export for comparison.

- In **Revit**, use **Insert → Link IFC** in a test model. For a common local origin use origin-to-origin placement. See [Autodesk’s IFC link guide](https://help.autodesk.com/cloudhelp/2026/ENU/Revit-Model/files/GUID-DE8B322A-A507-4E03-93EC-AA21F354E43B.htm).
- In **Vectorworks**, use **File → Import → Import IFC** in a test document. Check destination units, story mapping and the import report. See the [Vectorworks IFC guide](https://app-help.vectorworks.net/2026/eng/VW2026_Guide/IFC/Importing_IFC_files.htm).
- For **DXF**, use metres. Toggle the off-by-default space, zone, slab, grid and `PS-ROUTE-*` layers to inspect source geometry.

These are residential design studies. Core shapes reserve space. Native RVT and VWX objects, detailed stairs, structural calculations, regulated egress, accessibility, actual daylight, plumbing and construction approval need separate design and verification.
