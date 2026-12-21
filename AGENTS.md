# Plan Studio by EBA · Agent guide

**If the user asks to install Plan Studio from the repository URL**, follow [INSTALL.md](INSTALL.md) on the user's local machine. Install the user skill with its runtime, generate the sample outside the skill, and return the drawing and editable project. The full source checkout and SDK are optional.

For a design request, follow the [Plan Studio skill](.agents/skills/plan-studio/SKILL.md).
Use the adjacent `plan` launcher (`plan.cmd` on Windows) with `--bundle` and a fresh output directory.
Read the report, inspect the drawing, and show `index.html`. Keep `design.plan.json`
to revise exactly the requested floor. The browser server is optional.

## What this is

A .NET 8 solution that generates residential floor plans from JSON constraints
or agent-interpreted briefs. Use the command line for generation. The browser is optional.

- `FloorPlanGeneration/` — the core engine (no external dependencies). Corridor +
  unit-band layouts for building floors (`layoutMode: "multi_unit"`, default) and
  whole-apartment room layouts (`layoutMode: "single_dwelling"`).
- `FloorPlanGeneration.Web/` — ASP.NET Core host + the vanilla-JS studio
  (`wwwroot/app.js`, `styles.css`, `index.html`). Stateless JSON API.
- `FloorPlanGeneration.Cli/` — headless solver, survey readers, site coordinator, shared review, export and `--ai-manifest`.
- `FloorPlanGeneration.Exchange/` — geometry, room measurements, routes, building model and file writers.
  See [the handoff guide](docs/plan-handoff.md) and [verification commands](README.md#checking-the-studio-and-exports).
- `FloorPlanGeneration.Tests/` — xUnit suite (engine + frontend contract tests).
- `schemas/` — published input/output JSON Schemas. `samples/` — runnable inputs.
- `adapters/grasshopper/` — paste-in Rhino/Grasshopper component (`fp_generate.py`)
  that generates from briefs via the local server and bakes to contract layers;
  `test_fp_generate.py` exercises its full pipeline without Rhino
  (`python test_fp_generate.py` with the server running).

The primary UI is the shared `FloorPlanGeneration.Cli/review.html`, `review.css` and `review.js`, served at the root and embedded offline. Bump the asset versions in `Review.cs` when changing them. The previous single-floor editor is at `/index.html`. Use the end-to-end workflows under [checking the studio and exports](README.md#checking-the-studio-and-exports) for the installed tools and the real browser.

## Running the optional editor

The run scripts check for a .NET 8 SDK and, if missing, download one into
`./.dotnet` (no admin rights, no global install, nothing outside the repo).

Windows (PowerShell):

```powershell
./scripts/run-web.ps1
```

macOS / Linux:

```bash
./scripts/run-web.sh
```

The app starts at **http://localhost:5127**. Smoke-test it:

```bash
curl http://localhost:5127/api/health
# -> {"ok":true,...}
curl -X POST http://localhost:5127/api/generate -H "Content-Type: application/json" \
  -d '{"sampleName":"rectangular-core","seed":7,"variants":4}'
# -> "validVariantCount":4
```

With .NET 8, run `./.agents/skills/plan-studio/plan --sample courtyard --bundle outputs/site` from source.

## Build and verify end to end

```bash
./.dotnet/dotnet build FloorPlanGeneration.sln -c Debug   # or plain `dotnet` if SDK 8 is global
```

Use the [end-to-end workflows](README.md#checking-the-studio-and-exports) for the feature you changed. For installation, run the published installer in an isolated profile, verify discovery from an unrelated project, then inspect the resulting plan and revision. Leave existing projects and skill links intact.

## Optional AI brief parsing

The local reader is the default. `GET /api/prompt/status` checks the installed
Codex and Claude CLI sign-in states. An explicit provider selection sends the
brief through that provider with `POST /api/prompt/parse` and `{brief, provider}`.
A failed reader preserves the previous drawing. These routes require loopback.
Set `FLOORPLAN_AI_PROVIDER` to `auto`, `codex`, `claude` or `off`. For one provider,
`FLOORPLAN_AI_CLI` accepts its absolute executable path and `FLOORPLAN_AI_MODEL`
selects a model. No browser provider is needed for the headless workflow.

## Rules that keep changes safe

1. **Cache buster**: bump the `?v=` query on `app.js`/`styles.css` in
   `index.html` on every frontend change — the served files are no-store but
   open browser tabs are not.
2. **Golden fixtures**: any change to generation output requires regenerating
   `FloorPlanGeneration.Tests/Fixtures/golden-contracts.json` by running the
   CLI over the three core samples and re-extracting variant ids/seeds/scores/
   counts (see `ContractSchemaTests`). Never hand-edit the numbers.
3. **Determinism**: same input + seed must reproduce byte-identical variants.
   `Date.now()`-style entropy is forbidden in the engine; all randomness flows
   from the seeded `SeededRandom`.
4. **Editor invariants** (assert after touching `app.js` geometry code):
   every unit area equals the sum of its rooms' areas; every wall is
   axis-aligned; doors stay within 0.35 m of their host wall; nothing overlaps
   the core. Boundary-plane span absorption must use `absorbSpanOnLine`
   (transitive closure over all polygon edges on the line) — never grow spans
   only through already-admitted followers.
5. **Frontend contracts**: `WebFrontendRegressionTests` pins source-level
   contracts (function shapes, index.html structure). When you intentionally
   change a behavior, update the matching contract in the same commit.
6. **Source style**: max line length 160 chars across `.cs/.js/.css/.html`
   (enforced by a test); explicit types and no `var` in C#.
7. **Städtebau v2**: the `staedtebau_v2` path is deterministic and must not use
   `SeededRandom`. Preserve explicit inner remainder geometry, structured
   `staedtebau.*` diagnostics, and floor-area reconciliation.

## Gotchas

- The brief textarea must never trigger auto-generation (it races the AI
  parse); the Generate-from-prompt button is its only trigger.
- `layoutMode` must never leak between briefs: a building brief on a dwelling
  document reloads a sample plate first.
- SVG filter lengths resolve in user units (meters here): a CSS
  `drop-shadow(0 8px 26px …)` on plan elements means a 26-meter blur that can
  freeze the rasterizer. Use stacked low-alpha rects for shadows.
- Engine polygons are closed rings (last point repeats the first); when moving
  vertices, mirror the closing vertex.
