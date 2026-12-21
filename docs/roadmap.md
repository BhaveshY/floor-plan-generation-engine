# Roadmap

Plan Studio generates and revises individual apartments, residential floors and multi-building sites through a local CLI. The agent can show a checked drawing after each revision. See the [handoff guide](plan-handoff.md) for examples and design limits.

## Available now

- Published Draft 2020-12 JSON Schema artifacts for input and output under `schemas/`.
- CLI schema tooling via `--print-input-schema`, `--print-output-schema` and `--print-model-schema`.
- Schema version `1.3` policy documented in `schemas/README.md`.
- Stable `externalId` values on generated variants, elements, topology nodes, and topology edges.
- Layer and external-id validation checks on generated variants.
- Door host-wall and connected-space validation checks on generated variants.
- GitHub Pages workflow for stable and versioned schema publication paths.
- Local web workbench with sample loading, JSON file import, autosaved drafts, JSON editing, validation, generation, SVG preview/export, diagnostics, and JSON export.
- AI-friendly CLI manifest via `--ai-manifest` / `--describe` for Codex, Claude Code, and other automation tools.
- Portable hypergraph output compatible with the `BhaveshY/hypergraph` `DataNode` JSON shape, including recursive tree, flattened nodes, multi-member hyperedges, incidence records, and subdivision/adjacency/area/angle/incidence matrices.
- Compact golden contract fixture coverage for rectangular, L-shaped, moderately irregular, and infeasible samples.
- Rhino/Grasshopper adapter contract documentation without adding RhinoCommon to the core.
- Connected apartment layouts with independent access, orientation and façade constraints, editable projects, and scaled print sheets.
- Shared building model and revalidated IFC2X3 and DXF exports through the local API and CLI.
- Site projects with repeated storeys, fixed cores, placed IFC buildings and independent drawings for each type.
- Isolated changes to a shared floor, offline before-and-after review and agent-readable change summaries.
- Codex and Claude Code skill discovery, an optional local editor and a portable Mac build.

## Remaining work

1. Replace the interval-based candidate splitter with a stronger polygon partitioning/optimization layer for highly concave plans and competing corridor networks.
2. Expand validation to egress distance, travel paths, accessible clearances, shaft/fire separation, facade/window ratios, and local code profiles.
3. Add explicit Rhino/Grasshopper adapter projects for `FP Boundary`, `FP Fixed Elements`, `FP Generate`, `FP Diagnostics`, `FP Variant Picker`, `FP Hypergraph`, and `FP Bake Variant`.
4. Verify the IFC reference workflow inside supported Revit and Vectorworks releases. Record mapping, placement and reload behaviour.
5. Broaden golden contract fixtures as new geometry strategies and validation profiles become externally stable.
6. Add signed desktop installers or published binaries around the web app once the UX stabilizes.
