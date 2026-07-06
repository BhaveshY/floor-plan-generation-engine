# P6 — Grid-Driven Layout Mode (design)

Date: 2026-06-30
Track: architectural-finetuning (deterministic, rule-based). Phases 0–5 done.
Status: **draft for review — NOT yet approved.**

## Goal

Add a new, opt-in layout mode that **builds the plan on a structural grid from
the start** (Finch-style) instead of the current "generate free geometry, then
round it to a module" approach. This closes the four gaps found in the
2026-06-30 grid audit:

1. **Grid as generator** — units and rooms are laid out as integer spans of grid
   cells, not free fractions snapped afterward.
2. **Commensurability** — the floorplate is a whole number of modules, so the
   whole plan tiles the grid with no stretched remainder band.
3. **Corridor on the grid** — circulation is a first-class band placed along grid
   lines, width expressed in modules.
4. **Fixed / furniture-driven rooms** — bathrooms are a fixed congruent cell
   footprint repeated across the plan; bedrooms are sized from a bed cell-block.

## Why now (the gap this fixes)

The current engine is **free-first, then nudge**. `RoomTemplateGenerator` /
`DwellingTemplateGenerator` / `CandidateGenerator` build partitions from
fractions, area targets and seeded rhythm, then `Geometry/Grid.cs` rounds
*interior* boundaries to `GridModule` best-effort — discarding any snap that
breaks a minimum (`Grid.SnapWithin` returns the original value) and **freezing
the plate edges** (`Grid.SnapBoundaries` never moves the first/last boundary;
the last segment absorbs the remainder). Consequences confirmed in the audit:

- The visible grid (`renderPlanGrid`, `app.js`) is a hardcoded 1 m / 5 m
  *reference* overlay, decoupled from the 0.6 m engine module — it draws lines,
  drives no geometry.
- The plate is never sized to the module. Example: a 42 × 22 m plate at 0.6 m →
  width = 70 modules (exact), **depth = 36.67 modules** (a 0.4 m off-grid
  remainder the engine silently absorbs into one band).
- The corridor rectangle is placed by free scoring and **never** passed through
  `Grid.Snap`.
- Bathrooms get a *minimum* (1.6 × 2.1 m) then stretch to fill the band — they
  are not congruent; bedrooms get a min width (3.0 m) but no bed drives them.

Grid mode inverts the order: **grid → corridor → units → rooms**, each step
constrained to whole cells.

## Non-negotiable constraints (from AGENTS.md)

- **Existing modes stay byte-identical.** Grid mode is a *separate* code path
  gated by `layoutMode = "grid"`. `multi_unit` and `single_dwelling` are
  untouched, so the frozen `MultiUnitMode_FurnitureMinimumsOff_…` hash and
  `golden-contracts.json` must pass **unchanged** (grid mode adds its own
  fixtures).
- **Determinism.** Same input + seed → byte-identical variant. All entropy from
  the seeded `SeededRandom`; grid mode varies unit packing / corridor side /
  room arrangement by seed within the cell constraints.
- **Source style.** ≤160-col lines on `.cs`/`.js`/`.css`/`.html`; explicit
  types, no `var`.
- **German standards, not US/IBC** (see next section).

## German-standards basis

| Quantity | Standard | Value used |
|---|---|---|
| Base module **M** | DIN 18000 *Modulordnung im Bauwesen* | 100 mm |
| Preferred planning multimodules | DIN 18000 | 3M / 6M / 12M = 0.3 / 0.6 / 1.2 m |
| Default grid module | — | **0.6 m = 6M** (the current value *is* DIN-valid; keep it) |
| Masonry coursing sub-grid (optional) | DIN 4172 octametric (⅛ m) | 0.125 m |
| Room / unit areas | DIN 277 (BGF / NUF) | reuse existing area metrics |
| Living-area accounting | Wohnflächenverordnung | reuse |
| Movement / clearance, accessible | DIN 18040-2 | corridor ≥1.20 m, 1.50 m turning |
| Furniture footprints | Neufert | bed 1.4×2.0, etc. (extend `FurnitureDefaults`) |

Module note: a 0.6 m grid hits residential dimensions cleanly (corridor 1.2 m =
2 cells; bedroom 3.0×3.6 = 5×6 cells; bath 1.8×2.4 = 3×4 cells). DIN 18040-2's
1.50 m accessible width is **not** a whole multiple of 0.6 (→ 1.8 m = 3 cells) —
this tension is the main argument for optionally supporting a finer wet/circulation
sub-grid (3M = 0.3 m); see open questions.

## Design

### P6.0 — `GridFrame` primitive (the lattice + commensurability)

New pure, stateless `FloorPlanGeneration/Geometry/GridFrame.cs`:

- Inputs: plate bounds, `module` (room grid, default 0.6), optional
  `structuralModule` (default = module).
- **Commensurability policy** (`rules.gridPlatePolicy`):
  - `"snap"` (default): round plate width/depth to the nearest whole module,
    anchored at the plate origin; emit diagnostic `grid.plate_resized`
    (old → new dims). May change requested area — surfaced in the diagnostic.
  - `"strict"`: if the plate is not already a whole number of modules, do not
    generate; emit `grid.plate_incommensurate` and fall back (see routing).
- Build a cell lattice: `cols = round(W/module)`, `rows = round(D/module)`,
  cell `[i,j]` at exact coordinates `origin + (i·module, j·module)`. Expose
  cell→coordinate and coordinate→cell helpers and `grid.cells {cols, rows,
  module}` as an output diagnostic.
- Rectangular plate only in P6; non-rectangular emits `grid.plate_unsupported`
  and falls back.

### P6.1 — Grid corridor (first-class, on grid lines)

- A double-loaded corridor band whose centerline lies on a grid line and whose
  width is a whole number of modules: `corridorCells = ceil(MinCorridorWidth /
  module)` (1.2 m → 2 cells; accessible 1.8 m → 3). The band consumes whole cell
  rows/columns and splits the lattice into two unit bands of whole cells.
- Position is deterministic: centered (rows balanced) by default, with an
  optional entrance-anchored variant; seed selects among the on-grid candidate
  lines (every candidate is already a grid line, unlike today's free placement).

### P6.2 — Units as integer cell spans

- Each band is partitioned into units by whole-column spans. Each unit type has
  a **cell budget** derived from its DIN 277 target area rounded to whole cells
  (studio / 1BR / 2BR …). Mix-driven, same `Program` mix the existing modes use.
- The remainder (if the band isn't perfectly divisible) is absorbed by widening
  the largest unit by whole cells — never a sub-minimum sliver.

### P6.3 — Rooms as cell blocks; fixed bath + bed-driven bedroom

- Within a unit, rooms are rectangular **cell blocks**, not stretched fractions.
- **Bathroom**: a *fixed* congruent footprint reused everywhere — e.g.
  1.8 × 2.4 m = 3 × 4 cells (≥ DIN/Neufert 1.6 × 2.1) — placed identically in
  every unit of a type. (This is the "all bathrooms the same" property.)
- **Bedroom**: footprint derived from a placed bed cell-block — Neufert bed
  1.4 × 2.0 + DIN 18040-2 movement zone → rounded up to whole cells (e.g.
  3.0 × 3.6 = 5 × 6 cells). Grows by whole cells only.
- Kitchen / living: remaining cells of the unit; living absorbs the final
  leftover cells so no sliver forms.
- `FurnitureDefaults` is extended from "minimum widths" to **fixed cell
  footprints** per type for grid mode (the free modes keep using the minima).

### P6.4 — Wiring + UI

- New enum value `"grid"` for `GenerationSettings.LayoutMode`. `GenerateCore`
  routing (today: `single_dwelling` → `BuildDwellingVariant`, else multi-unit at
  `FloorPlanEngine.cs:379/1095`) gains a `"grid"` → `GridLayoutGenerator` branch.
  Existing branches unchanged ⇒ byte-identical.
- The generator emits the same `LayoutVariant` shape, so validation, topology,
  scoring, recommender (P4) and critic (P5) all apply unchanged.
- Frontend: a `layoutMode = "grid"` control, and — only in grid mode — render the
  **actual** lattice from `grid.cells` as the visible grid (replacing the
  decoupled 1 m reference overlay), so the blue grid finally *is* the geometry.

## Schema additions

- `generationSettings.layoutMode`: add `"grid"` to the enum.
- `rules.structuralModule` (number, optional, default 0 ⇒ derive from
  `gridModule`).
- `rules.gridPlatePolicy` (string enum `"snap"` | `"strict"`, default `"snap"`).
- Output diagnostics: `grid.cells`, `grid.plate_resized`,
  `grid.plate_incommensurate`, `grid.plate_unsupported`.
- These are additive; the enum value + optional properties do not break existing
  consumers, but because `layoutMode` is a constrained enum a **contract version
  bump (1.2 → 1.3)** is the clean call (unlike the P2–P5 additive booleans).
  Confirm during P6.0.

## Phasing (each = own commit + TDD; flag-gated; existing modes byte-identical)

- **P6.0** `GridFrame` lattice + commensurability snap/validate (pure unit tests).
- **P6.1** Grid corridor on grid lines.
- **P6.2** Units as integer cell spans (mix-driven cell budgets).
- **P6.3** Rooms as cell blocks; fixed bath + bed-driven bedroom.
- **P6.4** Wire `layoutMode "grid"` into `GenerateCore` + frontend toggle + real
  lattice overlay.
- **P6.5** Verify — full suite, existing-mode byte-identity, grid-mode
  determinism + on-grid invariants, seed sweeps, adversarial review.

## On-grid invariants (acceptance tests for grid mode)

1. Plate width and depth are integer multiples of the module (after policy).
2. Every interior partition coordinate ≡ 0 (mod module).
3. Corridor centerline and edges lie on grid lines; width = whole modules.
4. Every bathroom of a given unit type is **congruent** (identical footprint).
5. Every bedroom footprint ≥ bed cell-block + clearance, in whole cells.
6. Watertight tiling; unit area = Σ room areas; daylight/egress still validate.
7. Deterministic per seed.

## Risks / open questions

- **Commensurability changes requested dimensions.** A 42 × 22 m brief snaps to
  42 × 22.2 m (37 cells) or 42 × 21.6 m (36 cells). Default = nearest, with a
  `grid.plate_resized` diagnostic. Acceptable? Or should the brief parser round
  to modules up front so the user sees grid-true dimensions in the form?
- **Sub-grid granularity.** 0.6 m can't express 1.5 m accessible widths or
  1.6 × 2.1 m baths exactly. Decide: keep 0.6 m everywhere (bath → 1.8 × 2.4),
  or add a 0.3 m (3M) wet/circulation sub-grid.
- **Variety.** Grid mode is more rigid → fewer distinct variants. Mitigate via
  seeded unit packing, corridor side, and room arrangement within cell budgets.
- **Non-rectangular plates** (L-shaped, cores) — deferred; grid mode is
  rectangular-only first and falls back with a diagnostic otherwise.
- **Scope.** This is a multi-week, five-sub-phase build, not a tweak. Each
  sub-phase is its own reviewable commit; nothing ships until P6.5 verifies.

## Files (anticipated)

- New: `FloorPlanGeneration/Geometry/GridFrame.cs`,
  `FloorPlanGeneration/Generation/GridLayoutGenerator.cs`.
- `FloorPlanGeneration/Schema/EngineSchema.cs` (layoutMode enum,
  `structuralModule`, `gridPlatePolicy`).
- `FloorPlanGeneration/FloorPlanEngine.cs` (`GenerateCore` routing).
- `FloorPlanGeneration/Generation/FurnitureDefaults.cs` (fixed cell footprints).
- `schemas/floor-plan-engine-input.schema.json`,
  `schemas/floor-plan-engine-output.schema.json`, `ContractSchemaTests.cs`
  (+ version bump decision).
- `FloorPlanGeneration.Web/wwwroot/{app.js,index.html,styles.css}` (grid mode
  toggle + real lattice overlay).
- New tests: `GridFrameTests.cs`, `GridLayoutEngineTests.cs`.
