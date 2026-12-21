# Plan Studio

Tell your agent what you want to draw. It prepares the layout, checks the geometry, and returns a drawing you can open offline. For example, try this in a fresh Codex or Claude Code chat.

> Use Plan Studio. Draw a 12 m × 10 m apartment with three bedrooms, two bathrooms, a west entrance, an open kitchen and south-facing living. Compare three options. Show me the best sketch, explain what I give up, and keep it editable.

For a larger example, ask it to open the Courtyard sample. Then try “In Building B, level 03, apartment North 08, move the bedroom wall 30 cm to the left. Keep every other apartment and storey fixed. Show me before and after.”

## Start once

- **Portable Windows folder** — extract the whole ZIP. Open the inner **Plan Studio** folder in a local Windows Codex session. Try `$plan-studio Show me the Courtyard sample.` Open **Example\index.html** to explore the sample immediately. [Windows instructions](windows.txt)
- **Portable Mac folder** — extract the whole folder to a permanent location. Open **Install skill.command** once, then start a new chat. It links the bundled skill into the user’s Codex and Claude Code skill folders. It leaves existing skills and credentials alone. Use **Start Studio.command** only for the optional editor. This build includes a .NET runtime and is unsigned.
- **Source checkout** — use the .NET 8 SDK. Open the source folder in Codex or point your agent at `.agents/skills/plan-studio/SKILL.md`. The adjacent `plan` launcher (`plan.cmd` on Windows) finds the local or system SDK. On macOS or Linux, run `./scripts/install-skill.command` to prepare a Release build and link the skill for other projects. Run it again after changing the engine. A read-only installation uses its last build.
- **Existing agent** — use `$plan-studio` in Codex or `/plan-studio` in Claude Code. The agent interprets the request. The drawing tool runs locally without a service, API key, browser or CAD application. Your chat provider still handles what you send it.

## Review and revise

Open **index.html** directly. On a site, choose a building in the drawing, select a level, then choose an apartment or click a room. Dimensions and areas follow wall axes in metres. Zoom in and drag to pan. **Fit** restores the whole drawing. **Before** appears on a requested move. Green marks the changed rooms or doors.

Select a room, type a change, and choose **Copy request**. Paste it into the same chat. The request names the building, storey and room. If the clipboard is unavailable, the page displays the text to copy. No message is sent by the review page. Keep **design.plan.json** for the next revision. A new chat needs that file or its location.

The following commands reproduce the examples in the portable Mac folder. Use `.\.agents\skills\plan-studio\plan.cmd` in Windows PowerShell for the ZIP or the source checkout. In a macOS or Linux source checkout, replace `./floorplan-gen` with `./.agents/skills/plan-studio/plan`. Choose a fresh directory for each result.

```sh
./floorplan-gen --sample apartment-120 --bundle home
./floorplan-gen --input home/design.plan.json --move "Bedroom 1.east=0.30" --bundle home-v2
./floorplan-gen --sample courtyard --bundle first
./floorplan-gen --input first/design.plan.json --level B/03 --move unit-north-08-bedroom-3.west=0.30 --bundle revised
```

The example keeps 400 homes across four buildings and 25 storeys. B/03 acquires its own floor definition. The 30 cm move increases the bedroom from 14.56 to 16.12 m² and reduces the living room from 22.10 to 20.54 m². Its door follows the partition. Directions are local to the floor, so left means west in the drawing even for a rotated building.

For a larger study, try `./floorplan-gen --sample garden-district --bundle district`. This synthetic example has 12 buildings, 117 storeys in total, 1,856 apartments and six distinct floor plans. Select **B02 → L01 → North 11** for a four-bedroom home. Switch to **North 09** for three bedrooms. Each has two bathrooms at the entrance, a hall to every bedroom and a wide opening from the kitchen to the living room.

## Work from a real brief

1. Run `./floorplan-gen --write-sample courtyard --output site.json` or use `apartment-120` for one home. Replace the sample constraints and title with the actual requirements. Use `--print-input-schema` for the individual floor contract.
2. Run `./floorplan-gen --input site.json --bundle project-01`. Standard input also works. The JSON report gives counts, gross area, a file list or drawing names, and diagnostics. On a revision, `delta.rooms` and `delta.doors` describe the changes. Inspect the sketch and compare its program with the brief.
3. For one floor, choose a returned passing alternative with `--variant-id variant-02`. For a site, `--level B/03` addresses the third storey of building B. The first storey is 01. The name of its drawing directory appears in `floorType`.
4. Read room IDs and door IDs from `plan.model.json`. Use a unique room label or ID with `.north`, `.east`, `.south` or `.west`. Positive values expand that room, negative values shrink it. A door ID moves along the host wall toward positive X or Y. Repeat `--move` in one command for related changes. Reopen the last accepted project each time.
5. A failed run leaves earlier folders untouched. Inspect `diagnostics` and revise the input. A bounded search can miss a feasible design. Use `--fail-on-partial` if every requested alternative must pass. Avoid transferring edits between independently regenerated layouts.

### Site geometry

The site object carries `schemaVersion` set to `plan-studio-site-1.0`, a short `id`, a `name`, a `plans` dictionary and a `buildings` list. Each plan is a floor input or saved floor project. Use one key per distinct type. Each building gives its own ID, placement `x` and `y`, optional `baseElevation`, counterclockwise `rotation` of 0, 90, 180 or 270 degrees, `floorHeight` and ordered `levels` containing the keys. The type is solved once. Repeating it on another storey reuses the same physical layout. Use different keys for different exposures, mixes or plans.

For these sites use strict multi-unit plates with one straight corridor, rectangular bays and exact counts of studios through four-bedroom homes. Cores must share an edge with the hall. Preserve the same core IDs and footprints up the stack. Provide `verticalCoreAccess` on those edges and exterior hall `entryPoints` on the ground level only. All floor area must be accounted for. Building footprints must be separate. This does not model shared podiums, sloping levels, linked towers or arbitrary curved networks.

Choose from `studio`, `one_bed`, `two_bed`, `three_bed` and `four_bed`. The two larger types use the family layout described above. Include a room rule for `hall` if its minimum width differs from the general room minimum. The example uses 1.35 m on wall axes for the private hall and 2.00 m for the common corridor. Set project-specific limits with the design team.

The tool checks up to 128 buildings, 128 distinct plans, 256 storeys per building, 2,000 storeys and 100,000 rooms per site. Per-floor export limits are 512 homes, 1,024 rooms, 4,096 wall segments and 2,048 doors or passages. These are rejection limits. Complexity and memory use depend on the input. Full graph requests have a separate matrix budget. Use `--bundle` for drawings.

### One apartment

Use `generationSettings.layoutMode` of `single_dwelling` and set `program.dwelling.connectedPlan` to true. Use one rectangular plate without holes or blocking cores, zero to four bedrooms, one to four bathrooms, a living area and a kitchen. Studios combine living and sleeping. An open kitchen uses a wide passage. Recessed balconies take space within the envelope.

Use `entrySide` and `livingSide` with a local cardinal direction or `auto`. An optional `access.entryPoints` point pins the entrance. Named façade exclusions override allowed glazing spans. An en suite makes one bathroom private. A guest WC is additional. Furniture and fittings illustrate scale.

## Drawing and BIM handoff

| File | Use |
| --- | --- |
| `index.html` | Self-contained review. No installation, server or network access required. |
| `design.plan.json` | Editable source. Keep a copy with its matching tool version. It can contain the original brief. |
| `plan.svg` and `plan.dxf` | Dimensioned sketch and layered 2D CAD coordinates in local metres. |
| `plan.model.json` | Checked spaces, walls, openings, physical hosts, stable IDs and wall end extensions. |
| `plan.ifc` | IFC2X3 for a standalone floor. |
| `site.svg` and `site.ifc` | Site overview and one placed IFC model with buildings and storeys. Local drawings live under `plans/<type>/`. |

For a site, check a ground entrance, an upper core, an apartment and a window after import. Confirm rotation, storey elevations, units, origin and sample dimensions. In Courtyard each building footprint is 60 × 18 m. B/03 is at +6.10 m. The floor drawings use local axes. The combined IFC applies the placements.

- **Revit** — in a test model use **Insert → Link IFC**. For a common local origin use origin-to-origin placement. See [Autodesk’s IFC link guide](https://help.autodesk.com/cloudhelp/2026/ENU/Revit-Model/files/GUID-DE8B322A-A507-4E03-93EC-AA21F354E43B.htm).
- **Vectorworks** — in a test document use **File → Import → Import IFC**. Check destination units, story mapping and the import report. See [Vectorworks’ IFC import guide](https://app-help.vectorworks.net/2026/eng/VW2026_Guide/IFC/Importing_IFC_files.htm).
- **DXF** — use metres. The layers are `A-SLAB`, `A-WALL`, `A-DOOR`, `A-GLAZ`, `A-SPACE`, `A-ZONE`, `A-LABEL` and `A-DIMS`. Turn on the space, zone or slab layers to select closed boundaries.

The files support coordination. Native RVT and VWX objects, detailed stairs and lifts, structural design, services and formal code compliance are outside this model. Cores reserve space and connect to the hall. Check egress, accessibility, actual daylight, finished dimensions and host-specific import behaviour before relying on a drawing for construction.

## Optional Studio

Use **Start Studio.command** on a Mac or `scripts/run-web.sh` / `scripts/run-web.ps1` from source. Open [local Studio](http://127.0.0.1:5127). Use **Open** on an individual `design.plan.json`, including a floor under `plans/<type>/`. The top-level site project stays with the agent. Use **Save** for the revised floor and ask the agent to attach it to the intended storey. Keep a unique floor key for a one-off revision.

The agent can attach the edited floor directly. Start from the latest floor save. This replaces the edits on that one level and requires the same original input and selected alternative. The command checks the geometry and the stack again.

```sh
./floorplan-gen --input revised/design.plan.json --level B/03 --apply-floor edited.plan.json --bundle next
```

The default brief reader is local. Choosing Codex or Claude sends the brief through the corresponding signed-in CLI when you generate. A failed reader leaves the previous design intact. For a precise manual adjustment, choose **Edit**, select a room, check the shared wall after changing it and run checks. **Export** also offers an A3 print sheet.
