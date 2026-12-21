---
name: plan-studio
description: Design, compare, protect and revise residential plans from a brief, DXF, IFC or Plan Studio project. Use for apartments, irregular floor plates, repeated floors and multi-building sites, including offline sketches and CAD handoff.
---

# Plan Studio by EBA

For an installation request, follow [INSTALL.md](https://github.com/BhaveshY/plan-studio-by-eba/blob/main/INSTALL.md). On Windows with restricted script execution, use the guide's verified portable files and leave policy settings alone. If a skill installer already copied just this folder and scripts are allowed, run `install.ps1 -Here` or `bash install.sh --here` from that copy to add the runtime. The launcher can also do this on first use. Use `bash plan` if a ZIP extraction lost Unix executable permissions. A full checkout uses the .NET 8 SDK.

You are the designer's point of contact. Interpret the brief, run the local toolkit, inspect the actual drawing and revise until the sketch and the measured result agree. Keep the user's conversation here. No server, second AI session, paid endpoint or design application is required.

Use the launcher beside this file by absolute path from the user's working directory. `plan` below means `plan` on macOS and Linux or `plan.cmd` in native Windows PowerShell. Invoke quoted paths with `&` in PowerShell. Write UTF-8 files. Save each run in a new directory. Never modify the bundled examples or put user data in this skill.

## Start with the user's material

- If the user supplies `design.plan.json`, continue from that exact save. For `request.json` check the focus, scope and note. A comment describes intent for you to interpret. Translate it to typed operations. `--request` checks the basis and executes only the typed instructions. A true `agentNotePending` means you must address the prose separately.
- For existing drawings, run `plan --survey source.ifc --bundle survey` or `plan --survey floor.dxf --bundle survey`. Inspect `survey.svg` and `survey.json`. Select a unique IFC level using `--storey "Level 1"`. Map CAD layers with e.g. `--layer outline=BOUNDARY`. Confirm a known dimension before overriding `--units mm`. Review missing or uncertain geometry and complete the returned `brief.json` with actual counts, access and constraints.
- From text, run `plan --write-sample landing --output brief.json`. Replace the example with the user's dimensions, orientation, voids, circulation, core positions and apartment mix. State consequential assumptions. Keep stated dimensions and fixed items exact. A sample is an example, never the user's site.
- Pick `apartment-120` for one connected rectangular home. Use `landing`, `gallery`, `bent` or `court` for polygon floors, `terrace` for twenty double-loaded corridor options, `campus` for several building types with a split wing, or `riverside` for a large repeated schedule.
- Inspect `checks.reviewFloorTypes` and the selected rooms in the affected `assessment.json` files. If a corridor study cannot fit the furniture, offer a fresh layout. Survey its DXF or IFC and reuse the verified shell, mix, routes and fixed elements. Confirm entrance positions, office rules and protected decisions before changing the layout.
- Read `--ai-manifest` and the relevant `--print-floor-schema`, `--print-site-schema`, `--print-office-schema`, `--print-request-schema` or `--print-input-schema` when needed. Use `--bundle` for floor, project and site workflows. Distances are in local metres. Right is +X and up is +Y.

## Compare and refine

```sh
plan --input brief.json --priority furniture --bundle draft
plan --input draft/design.plan.json --keep cores --keep unit-01 --bundle fixed
plan --input fixed/design.plan.json --priority access --bundle study
```

Read stdout JSON, `assessment.json` and `print.json`. Inspect the actual SVG at floor and room scales. Check counts, entrances, privacy, room fit, daylight proxies, adjacent changes and scale. Compare distinct feasible options using the user's goal and explain the biggest trade-off in numbers. Never describe a furniture miss as a pass. Access measures the common route from a home entrance to a core door. Real egress, accessibility, daylight, services and structure require professional review.

- Keep rooms, apartments, wall or opening IDs, `cores`, `circulation`, `grid`, `facade` including openings, or `outline` alone. Repeat `--keep`. Only use `--release` when requested. A failed operation leaves the approved folder intact. Read `diagnostics` and `evidence`. Offer measured alternatives if available. State search limits and missing evidence.
- For a geometry change use `moves.json`, keyed by room. Each guide gives `target` and the movement vector on the drawing. Multiply the intended signed metres along that vector by `sign` for the command. Alternatively `--move "Bedroom 1.east=0.30"` grows a room eastward. A door ID moves along the host. A polygon wall ID moves along its left normal. Use identifiers from the current plan.
- On `move.access`, keep the original. Explain the required and remaining shared wall length. Try a smaller move within the brief or ask before moving a second partition. Verify the original doors and passages in `plan.model.json` after the change.
- On `move.window`, keep the façade intact. Prefer a smaller partition move. Only include an explicit window move in the same revision when the user requests it. Keep `--keep facade` for fixed elevations.
- Set absolute programme counts with repeated `--mix two_bed=3`. For a single polygon home use `--convert unit-02=two_bed`. Include protected homes in the total. For approved types use `--approve unit-01=type-a`, then `--office approved/office.json --use unit-01=type-a` on a matching bay. Append `~` for a mirror. Follow the office's own standards when supplied.
- For a site, use one definition per distinct floor. Inspect `coordination.json` for placements, elevations, shafts, wet areas, orientation and unresolved checks. Use `--level B/03`, `--level B/03-07`, `--level "B/*"` or `--level type/typical`. Preview multi-level edits, verify the addresses and repeat the same command with `--bundle next`. Check the original project for unintended changes.

```sh
plan --input first/design.plan.json --level B/03-07 --variant-id variant-02 --keep cores --preview
plan --input first/design.plan.json --level B/03-07 --variant-id variant-02 --keep cores --bundle next
plan --input next/design.plan.json --request request.json --bundle revised
```

## Show the result

Show the sketch in the conversation. Use `index.html` for interactive review, or show `plan.svg` or `site.svg` with a link to the offline review. For a site, link the selected floor under `plans/<floorType>/`. Include `changes.svg` for revisions, inspect `changes.json` and explain the effect on neighbours and totals. Give the user a short answer in their units. Keep the whole folder, especially `design.plan.json`. Provide the checked IFC and DXF when requested. Native RVT and VWX editing and host reload remain separate checks.
