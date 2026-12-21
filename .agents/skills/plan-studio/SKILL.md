---
name: plan-studio
description: Use Plan Studio to generate, check, compare or revise residential floor plans, apartment blocks and multi-building sites, and to produce dimensioned sketches, DXF and IFC from a brief or an existing Plan Studio project.
---

# Plan Studio

Run the launcher beside this file by absolute path from the user's project folder. Use `plan.cmd` on native Windows and `plan` on macOS or Linux. In the examples below, `plan` stands for that launcher. It reads JSON and runs locally without a browser, a model service or a CAD application. You interpret the brief and decide which design to show.

In Windows PowerShell, invoke the quoted path with `&`. For example, from the extracted Plan Studio folder use `& ".\.agents\skills\plan-studio\plan.cmd" --sample courtyard --bundle design-01`. Use `--output brief.json` when saving a sample and write JSON as UTF-8. Leave the packaged runtime and samples unchanged.

## From brief to sketch

- For an apartment, start from `plan --write-sample apartment-120`. Replace the sample's name, footprint, room counts, exposure, unit type, area bounds, minimum room sizes and optional requests with the actual brief. Dimensions are wall axes in metres. The plate is a closed ring, +Y is local north. Keep `connectedPlan` true. Single apartments currently use rectangles and support studios through four bedrooms.
- For a multi-unit floor with a given mix, use a floor from `plan --write-sample courtyard`. For a study without fixed counts, `rectangular-core`, `l-shaped-core` and `moderately-irregular-core` are available. See `plan --print-input-schema` for field names.
- For multiple storeys or buildings, use the whole `courtyard` example. Define one plan per distinct floor in `plans`. Each building lists its levels from ground up, with x, y, optional baseElevation, floorHeight and counterclockwise rotation in quarter turns (0/90/180/270 degrees). Use strict multi-unit plates with exact counts of studios through four-bedroom homes, one straight hall per floor, aligned blocking cores and explicit doors to them. Exterior corridor doors belong on the ground floor. A repeated type is solved once. Directions in room edits are local to the floor.
- For a larger example, use `plan --write-sample garden-district`. The terrace floors mix `studio`, `one_bed`, `two_bed`, `three_bed` and `four_bed`. Three- and four-bedroom bays include two bathrooms, a private hall and an open kitchen. Specify a hall room rule for a different width from the general room minimum. Check these assumptions against the brief.
- Keep fixed dimensions, cores and mandatory counts. State material assumptions. If a request cannot be represented or fitted, explain the conflict and offer a concrete adjustment. Do not silently relax requirements or use a demonstration plate as the user's site.

Write a small input JSON file or pipe it to the tool. Use a fresh destination every time.

```sh
plan --input brief.json --bundle design-01
plan --input design-01/design.plan.json --variant-id variant-02 --bundle option-02
```

Read the JSON report and diagnostics. Check counts, areas, access, room proportions, orientation, conflicts and the actual drawing against the request. Inspect alternatives when they matter. The score is a heuristic. Report any unmet constraint. A failed run leaves the previous design intact.

Show the drawing in chat. Prefer the self-contained `index.html` where interactive HTML is supported. Otherwise show `plan.svg` or `site.svg` (rasterize a copy for a PNG-only client) and link the review. The user can select a building, floor, apartment or room and copy a focused request. Keep `design.plan.json` for further work. CAD handoff files are `plan.ifc` and `plan.dxf`, or `site.ifc` plus `plans/<type>/plan.dxf`. Drawings and floor models use local axes, site IFC applies the placements.

## Follow-up edits

Start with the latest saved project. Use the room ID from the selected floor's `plan.model.json` or a unique room label. Only use IDs present in that plan. A positive offset grows a room outward through its chosen side. A negative offset shrinks it. A door ID moves along the host toward +X or +Y. Repeat `--move` in one command for related changes.

```sh
plan --input design-01/design.plan.json --move "Bedroom 1.east=0.30" --bundle design-02
plan --input site-01/design.plan.json --level B/03 --move unit-north-08-bedroom-3.west=0.30 --bundle site-02
```

A site edit changes just the named storey. Check `delta.rooms` and `delta.doors` in the report. Explain the effect on adjacent rooms and show the revised sketch. If the user edited the latest individual floor in Studio, reattach that checked save with `plan --input site-02/design.plan.json --level B/03 --apply-floor edited.plan.json --bundle site-03`. This replaces the floor's edits. Confirm that the save includes the work to keep.

For new program requirements, revise the underlying input and solve a fresh alternative. Never reapply stale coordinates to a regenerated layout. Preserve unaffected work.

The output is a residential design study. Furniture is indicative. Cores reserve space for stairs and lifts. Geometry checks do not certify egress, accessibility, structure or local approvals.
