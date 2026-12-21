# <img src=".agents/skills/plan-studio/assets/mark.svg" width="36" alt=""> Plan Studio by EBA

Design residential floor plans with your agent. Describe the brief, inspect a dimensioned drawing and ask for changes to a room, a floor or several buildings. The engine runs locally and hands back an editable project, SVG sheets, IFC and DXF.

**[Explore a drawing](https://bhaveshy.github.io/plan-studio-by-eba/)** · [Install with Codex](INSTALL.md) · [Download a portable build](https://github.com/BhaveshY/plan-studio-by-eba/releases/latest) · [Design workflow](docs/plan-handoff.md)

[![Plan Studio by EBA showing a selected bedroom, its dimensions, bed clearance and a revision request](docs/plan-studio.png)](https://bhaveshy.github.io/plan-studio-by-eba/)

## Install with Codex

Open a writable project in **local Codex** and paste this message.

> Install Plan Studio by EBA from https://github.com/BhaveshY/plan-studio-by-eba for my user. Follow INSTALL.md, generate a sample and show me the interactive drawing.

Use native Windows, macOS or Linux where you run Codex. WSL has its own skill directory. The portable builds include the runtime. You can draw and revise without Revit, Vectorworks or another model connection.

In a new chat, try a multi-building project.

> $plan-studio Show me the Waterside campus. In Building B, compare option 2 on levels 3–7. Keep the cores and grid fixed. Show the difference and confirm the other floors stayed unchanged.

## Revise an existing plan

Open `index.html` in the drawing folder and select a room. Use **Keep fixed** for geometry that must stay put. **Save request** records the edits against that exact `design.plan.json`. Give the agent both files or use **Copy request** in chat.

For example, in the sample apartment 02, moving the bedroom wall 30 cm east would block the direct passage from the foyer to the living room. The engine reports how much shared wall is missing. A 10 cm move fits. The full 30 cm fits if you also move the foyer wall 30 cm east. Both edits keep the windows in place.

## Run from a checkout

Open this checkout with the .NET 8 SDK. The [skill](.agents/skills/plan-studio/SKILL.md) runs `plan.cmd` on Windows and `plan` on macOS and Linux. [Windows ZIP instructions](docs/windows.txt) cover using the self-contained folder directly.

```sh
plan=./.agents/skills/plan-studio/plan
"$plan" --sample campus --bundle outputs/first
"$plan" --input outputs/first/design.plan.json --level B/03-07 --keep cores --keep grid --variant-id variant-02 --preview
"$plan" --input outputs/first/design.plan.json --level B/03-07 --keep cores --keep grid --variant-id variant-02 --bundle outputs/revised
```

Open `outputs/revised/index.html`. Use **Before** or **Changes**. Select **Site** for the whole development. Keep `design.plan.json` for the next change. **Save request** ties your instructions to this exact project.

## Choose a starting point

| Task | Starting point |
| --- | --- |
| One connected apartment | [Apartment 120](samples/floor-plan-generation/apartment-120-input.json) |
| Homes around a stair, lift and shaft | [Landing](samples/floor-plan-generation/landing-floor.json) |
| Irregular plate, angled façade, turns or void | [Gallery](samples/floor-plan-generation/gallery-floor.json), [Bent hall](samples/floor-plan-generation/bent-floor.json), [Courtyard loop](samples/floor-plan-generation/court-floor.json) |
| Compare walks for larger homes and all homes | [Terrace](samples/floor-plan-generation/terrace-floor.json) with `--priority family-access` or `--priority access` |
| Several buildings and a split wing | [Campus](samples/floor-plan-generation/campus-site.json) |
| 1,856 homes across 117 storeys, six floor types and aligned services | [Riverside](samples/floor-plan-generation/riverside-site.json) |
| Earlier corridor design with the same site, for comparison | [Garden district](samples/floor-plan-generation/garden-district-site.json) |
| Existing drawing | `--survey existing.ifc --storey "Level 1" --bundle survey` or `--survey existing.dxf --bundle survey` |
| Print conventions and mandatory limits | [Practice standard](samples/floor-plan-generation/practice-office.json) with `--office` |

Read [the handoff guide](docs/plan-handoff.md) for measured geometry, office templates, approved apartment libraries, site revisions, commands and BIM import. Use `--ai-manifest` for machine-readable options. See [third-party notices](THIRD-PARTY-NOTICES.md) for dependencies.

## Optional browser studio

Run `./scripts/run-web.sh` or `.\scripts\run-web.ps1`. The scripts can prepare a local .NET SDK. The Mac and Windows ZIPs include a **Start Studio** launcher. Open [Plan Studio](http://127.0.0.1:5127), drop in a saved project and select a room. Adjust a highlighted partition or opening, keep selected objects fixed and choose the scope. Apply queued changes, undo or redo, and save the complete ZIP. Text notes stay with you until you give them to the agent.

The [previous single-floor editor](http://127.0.0.1:5127/index.html) is still available for older projects, freehand adjustments and its optional 3D view. Its optional signed-in CLI readers are separate from the headless workflow.

## Developer reference

[CLI and local API](docs/cli.md) · [Schemas](schemas/README.md) · [Engine](docs/engine.md) · [Grasshopper](adapters/grasshopper/README.md) · [Release notes](CHANGELOG.md)

## Checking the studio and exports

The [end-to-end guide](docs/verification.md) covers generation, protected edits, browser review and independent IFC and DXF checks. It includes a 12-building example with 117 storeys and 1,856 homes.

## Scope

These are residential design studies. Connected single dwellings use a rectangular envelope. The polygon solver supports explicit bays, irregular outlines, voids, fixed zones and piecewise-linear access. The search is bounded and may miss a feasible subdivision. Stairs and lifts reserve space. Professional design and review are needed for stairs, egress, accessibility, structure, glazing performance and services. The handoff is IFC2X3 and layered DXF. Native application import and reload require separate checks. See [the roadmap](docs/roadmap.md).
