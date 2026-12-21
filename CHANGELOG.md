# Changelog

## 0.4.0

- Moving an interior partition in a polygon apartment keeps exterior windows in place at their existing widths. A partition that would run into a window returns `move.window` before writing any files. Windows can still be moved explicitly.
- Saved apartment opening records can now include windows. Older projects reopen with their original glazing. Use 0.4.0 or newer for revisions saved with window records.

## 0.3.0

- Renamed the repository, skill display, drawing viewer and release packages to Plan Studio by EBA. The `$plan-studio` skill and existing launchers still work.
- Wall moves in polygon apartments keep the original doors, passages and opening widths. An impossible move returns `move.access` with the required and remaining wall lengths before writing a revision.
- Kept the offline viewer open when browsers open project and CAD files in a tab.
- Added an interactive example generated from the same landing sample as the installed command.

## 0.2.0

- Released the local agent skill with a bundled runtime, offline drawing review, project revisions and IFC and DXF handoff.
- Added polygon floor briefs and multi-building projects with shared floor types, protected geometry and explicit level selection.

- Added the opt-in deterministic `staedtebau_v2` apartment-divider mode.
- Added depth-aware 1Z/2Z/3Z module bounds, automatic and user-supplied mixes, capped allocation, and visible inner remainders.
- Added corridor-end and core-back extras, area-effective walls, clear-area regions, back-to-back bathrooms, room zoning, and kitchen zones.
- Added structured Städtebau Review Notes and a reconciled floor-area summary.
- Added a Städtebau sample, published schema fields, studio controls, unoccupied-area rendering, and a Finch-inspired topology overlay.

## 0.1.0

- Added deterministic JSON-in/JSON-out floor plan generation engine and CLI.
- Added strict input parsing, validation dry-run mode, and machine-readable diagnostics.
- Added published input/output JSON Schema artifacts with schema version `1.2`.
- Added stable adapter-facing `externalId` values and Rhino/Grasshopper layer names.
- Added a local web workbench for sample loading, JSON editing, validation, generation, SVG preview/export, and output export.
- Added portable hypergraph output with `DataNode`-compatible JSON, explicit nodes, multi-member hyperedges, incidence records, and matrices.
- Added representative samples and golden contract tests for rectangular, L-shaped, moderately irregular, and infeasible floorplates.
