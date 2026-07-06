# Production-Readiness Goal — EBA Floor Plan Generator

Date: 2026-07-03
Status: **adopted goal** (supersedes the open items in `docs/roadmap.md`; folds in the
2026-07-03 nine-area production audit, the P6 draft spec, and the deferred EBA-priors track).
Owner: Bhavesh (EBA). Repo: `C:\Users\Bhavesh\floor-plan-generation-engine`, `main` = `f128b73`.

## The goal

> **An EBA architect can use the tool daily, unsupervised: type a brief (German or
> English) or load a plate, get valid German-standard variants, edit them, and issue a
> deliverable (print sheet / SVG / DXF / Rhino) — with zero known blockers or majors,
> engine-verified geometry invariants, defaults that ship the engine's best quality,
> every failure diagnosable from a log, and the whole path pinned by executed tests.**

"Production" here means **local, single-user, on-machine** (no SaaS, auth, or cloud).
Quality bar: no bug an architect can hit in a normal day; no UI state that lies; no
silently ignored input; no untested code on the daily path; code efficient and idiomatic
per AGENTS.md.

## Where we are (verified 2026-07-03)

- Build: **0 errors / 0 warnings** (full rebuild, no suppression anywhere). Tests: **197/197
  green in 7 s**. CLI exit-code contract verified end-to-end; generation healthy
  (rectangular-core → 6/6 valid, best 0.9075).
- Architecture is genuinely strong: deterministic core (all entropy via `SeededRandom`),
  hardened `/api/generate` (typed errors, size caps, CSP, loopback-only), contained AI
  shell-out (no shell, sandboxed, single-flight), golden fixtures + frozen SHA-256
  byte-identity, honest zero-variant recovery UX, coherent export gating.
- P0–P5 fine-tuning phases are implemented, tested, and byte-identical off-path.
- The audit found **0 blockers**, **26 distinct majors** (5 adversarially verified, 21
  evidence-cited awaiting verification — the verifier fleet hit the session rate limit),
  ~25 minors, ~6 polish. Two audit areas never ran: **frontend-core** (app.js state
  machine + edit engine) and **code-quality** (duplication/dead code/hotspots) — they are
  debt items in WS-0 below.

## Definition of done (acceptance criteria)

The goal is met when ALL of the following hold:

1. **Geometry safety net**: the engine validates its own invariants — watertight tiling
   (unit area = Σ room areas), no unit/room overlaps (co-extent rectangles included),
   per-room min width/depth, door-on-wall geometry, corridor↔core connectivity. A
   generator regression in any of these fails validation, never ships as "valid".
2. **No silent input discards**: every field the schema accepts either changes behavior
   or emits a warning diagnostic (`nonDaylightEdges`, `roomTypes.*`, corridor
   centerlines, `wetRoomAdjacencyPreferred`, entry points, clamped values, unknown
   scoring-weight keys).
3. **Determinism absolute**: same input + seed → byte-identical output on any machine —
   the wall-clock variant cutoff is removed or opt-in; `SeededRandom` cannot emit
   `maxExclusive`.
4. **Observability**: every failure path (engine exception, CLI failure, API backstop)
   leaves a diagnosable trace (exception type/message diagnostic + `ILogger` line +
   correlation id); shipped samples produce **zero warning diagnostics**.
5. **UI truth**: no state where the UI asserts something false — stale-banner states,
   prompt-reset messaging, priors labeling, "Efficiency" naming, toggle feedback.
6. **Quality defaults ON**: a fresh studio document runs with grid + furniture minimums +
   corridor spine + drift-to-margin + recommender + critic active (P2–P5 out of
   "Experimental"); CLI/adapter parity documented; goldens pin the flags-on path.
7. **Test floor**: executed (not source-grep) tests for the boundary-move edit engine,
   the run/stale state machine, prompt parsing, and the AI bridge endpoints; flags-on +
   single-dwelling golden fixtures; cache-buster consistency test; adapter parity test
   runs in CI.
8. **German deliverables**: WoFlV-weighted living area + DIN 277 (BGF/NF) breakdown;
   German heuristic brief parsing; a printable 1:100 sheet (PDF) and DXF export; the
   IFC card honestly labeled until a real adapter exists.
9. **Capability**: P6 grid-driven layout (spec'd 2026-06-30) implemented through P6.5 —
   grid-first generation, commensurable plates, on-grid corridor, congruent bathrooms.
10. **Code quality**: frontend-core + code-quality audits completed and their majors
    fixed; O(N²) dense hypergraph matrices made sparse/opt-in; duplicate demising walls
    deduped; dead schema fields consumed or removed; `<Nullable>enable</Nullable>` on the
    net8.0 projects.

## Gap register (input to the workstreams)

**Verified majors (fix first):**

| # | Finding | Area | Effort |
|---|---------|------|--------|
| V1 | ~~CLI stdin write uncancellable; stalled CLI wedges `/api/prompt/parse` forever (leaked process, held semaphore); fast-exit CLI → unhandled IOException 500 (`BriefIntentService.cs:400-404`)~~ **Fixed in WS-2** | Web API | M |
| V2 | ~~Zero logging on every failure path — engine exceptions, CLI stderr, API backstops all traceless (`Program.cs:264-267`, `FloorPlanEngine.cs:18-65`)~~ **Fixed in WS-2** | Observability | S |
| V3 | 9.3k-line studio frontend has zero executed tests — 53 source-grep tests pin strings (some are comments); the two already-shipped frontend bug classes exist only as text pins | Tests | L |
| V4 | `/api/prompt/*` + BriefIntentService orchestration (ParseAsync, RunCliAsync, timeout-kill, envelope unwrap) never executed by any test | Tests | M |
| V5 | Golden fixtures pin only the all-flags-off legacy path; the studio's actual daily config (grid 0.6 + furniture minimums) and all P2–P5 compositions are unpinned | Tests | M |

**Verified majors from audit round 2** (2026-07-06, workflow `wf_26c1602e-256`;
all adversarially confirmed; raw JSON in the session scratchpad,
`audit-round2-frontendcore-codequality.json`):

| # | Finding | Home | Effort |
|---|---------|------|--------|
| V6 | Undo/redo covers only direct-canvas edits — form/stepper and inspector mutations push no snapshot, so Ctrl+Z after a form edit reverts the wrong (older canvas) state and redo replays stale input (`app.js:460`, `app.js:5529`) | WS-6 | M |
| V7 | Hypergraph builder and validator carry independently-maintained copies of the same constants (`IsAdjacencyMatrixKind`, angle sentinel, zero-weight default) — a one-sided edit fails `hypergraph_contract` on every variant (`TopologyGraph.cs:994`, `CandidateGenerator.cs:1715`) | WS-3 | S |
| V8 | `ToPolygon(PolygonInput)` copy-pasted into six files with drifted null-guards and a six-way-pinned 1e-9 ring-close tolerance (`DwellingTemplateGenerator.cs:1086` et al.) | WS-3 | S |
| V9 | CLI `TryReadSample` throws `FileNotFoundException` despite its Try-contract; `--write-sample` outside a repo checkout crashes unhandled with an exit code outside the documented 0/2/3/64 set (`Cli/Program.cs:201`) | WS-5 | S |
| V10 | `ValidateVariant` is a 223-line monolith with `Passed` computed only at its tail — a check appended after line 601 silently never affects the verdict (`FloorPlanEngine.cs:382`) | WS-3 | M |
| V11 | Five axis-mirrored generator function pairs (~500 lines); every golden sample is wider than tall, so the vertical halves are effectively untested and can silently diverge (`CandidateGenerator.cs:296`, `RoomTemplateGenerator.cs:230`) | WS-5 | M |

**Evidence-cited majors awaiting verification** (file:line in the audit JSONs under the
session scratchpad; re-verify then fix):

- Engine generation: forced-bathroom band overflow → rooms outside plate
  (`DwellingTemplateGenerator.cs:193-212`); sub-minimum rooms pass validation
  (`FloorPlanEngine.cs:512-539` has no dimension check); grid-snap undoes furniture
  minimums (SnapInterior lacks neighbor guard, `RoomTemplateGenerator.cs:406-416`);
  user corridor centerline silently discarded (`CandidateGenerator.cs:736-769`);
  wall-clock time limit breaks cross-machine determinism (`CandidateGenerator.cs:42-54`);
  duplicate/reserved element ids crash into the generic handler; blanket
  `catch (Exception)` discards all detail; `single_dwelling` ignores plate shape/holes
  (bounds rectangle, `DwellingTemplateGenerator.cs:54-73`); six+ schema fields accepted
  but never read; dense O(N²) hypergraph matrices built+validated+serialized per variant
  (`CandidateGenerator.cs:1604-1682`).
- Engine validation: overlap predicate blind to co-extent rectangles — exactly same-band
  bay geometry (`GeometryPredicates.cs:165-206`); no room-overlap/watertight-tiling
  validation (overlap even raises the coverage score,
  `RoomTemplateGenerator.cs:545-556`); docs claim "fixed-core access" is validated — no
  such check exists; no WoFlV weighting (balconies count 100% into net/sellable).
- Frontend UX: Check button / zero-valid runs → permanent false "Regenerating from
  edited inputs" banner (`app.js:1442`, `styles.css:1313-1331`); Generate-from-prompt
  silently resets tuned constraints while claiming it used them (`app.js:1107-1131`,
  `1161-1166`).
- Product: P2–P5 default-OFF and undiscoverable; Grasshopper adapter drifted (drops
  dwelling room program, grid, minimums — `fp_generate.py:166-223`); single_dwelling has
  zero samples/goldens/UI switch/doc section; no print/PDF/DXF and the "IFC / BIM Ready"
  card is a stub; P6 exists only as an uncommitted draft spec.

**Minors/polish (~31)** — struck items fixed by WS-1/WS-2: ~~sample rings unclosed →
`geometry.implicit_close` warnings on every shipped sample~~; ~~Akkurat @font-face 404s
×7 + orphaned InterVariable.woff2~~; ~~SeededRandom 1.0 edge~~; critic excludes
`living_sleeping`; ~~silent `EnsureDefaults` clamps~~; "Efficiency" = two formulas on
one screen (WS-1 relabeled the title block; engine metric naming remains); strict-mode
blanket failures; doorless-room silence; English-only core-type detection
(`Treppenhaus` missed); 1321–1364 px horizontal overflow (1366×768 laptops); 4 view
tabs in a 3-column mobile grid; dwelling stepper min=8 grows 7.2 m plates; 130 s
un-cancellable AI parse; a11y (status line not aria-live, title block aria-hidden, 3D
canvas focus invisible); no window drop guard; single localStorage draft slot; no
German heuristic vocabulary; ~~`/api/*` 404s answered with the SPA shell~~;
~~`no-store` re-downloads 1.27 MB three.js every load~~; ~~static `/api/health`~~;
~~per-request `JsonSerializerOptions`~~ (Web side shared; CLI + `ConfigureJson` copies
remain); codex temp-file leak; adapter contract test pins 3/5 presets;
ScriptRegressionTests silently green on Windows; CHANGELOG frozen at 0.1.0; roadmap
stale; `<Nullable>disable</Nullable>` everywhere.

**New minors from audit round 2 (all confirmed):** double `/api/generate` on every page
load (`app.js:166` un-awaited + queued rerun); `runEngine` has no fetch timeout — a hung
generate wedges the toolbar until reload (`app.js:1455`); invalid Advanced-editor JSON
is drafted verbatim and nukes the whole draft (geometry edits included) on reload
(`app.js:395`); dead `data-plan-action` handlers and dead `rhino` nav branch; double
`renderAll` after `setInput`; five committed `var` sites vs the AGENTS.md rule (nothing
enforces it); EnsureDefaults carries unreachable repair branches the validator
pre-empts (`input.default_tolerance` can never fire); misleading write-only `ref`
params + unused `UnitTypeTarget`; dead public `FloorPlanEngine.Run` and
`PortfolioPriors.UnitAreaMean`.

## Workstreams

Order minimizes risk: truth/diagnosability first (cheap, high trust), then the safety
net (needs golden regeneration ritual), then defaults/packaging, then deliverables and
P6. Every workstream lands as its own reviewed commit(s) with the full suite green;
anything touching generation output regenerates `golden-contracts.json` via
`scripts/regen-golden-contracts.ps1` in the same commit — never hand-edited.

### WS-0 — Finish the audit (gate for WS-2 scope)
**Status: done 2026-07-06.** Ran as a fresh workflow (`wf_26c1602e-256`) instead of a
resume: two auditors + adversarial verifiers over frontend-core and code-quality with
the known-issue exclusion list. Six majors confirmed (V6–V11 above, none refuted);
minors merged into the register.
- ~~Re-run the two failed audits (frontend-core, code-quality)~~ done; triage folded in.
- Exit met: every major in the register is verified-real or removed.

### WS-1 — Truth & trust (all S; immediate)
**Status: done 2026-07-06, commit `ea5fd4e`** (11 engine diagnostics tests, 5
frontend/endpoint tests; suite 213/213; browser-verified).
- Fix the false "Regenerating…" stale state (distinct badge states for Check /
  zero-valid / edits-pending; Check must not wipe the Checks panel).
- Prompt flow: apply only fields the intent set, or say exactly what was reset; never
  run `applyPromptToForm` on an empty brief.
- Warn when a corridor centerline is rejected/flattened; warn on every EnsureDefaults
  clamp + unknown scoring-weight key.
- Close the four sample rings; downgrade `geometry.implicit_close` to info; regenerate
  goldens → shipped samples run warning-free.
- Rename priors toggle to "German-norm priors (EBA data pending)"; fix "Efficiency"
  naming (title block ↔ engine metric); relabel the IFC card "BIM handoff (JSON)";
  rename the "Advanced / Experimental" fieldset to plain-language quality options.
- Font probe at boot (FontFace API) so missing Akkurat = zero console noise; wire or
  delete InterVariable.woff2.
- Exit: a fresh user's first hour contains no lie, no phantom warning, no dead-looking
  control.

### WS-2 — Diagnosability & robustness (S/M)
**Status: done 2026-07-06** (13 new tests in `RobustnessTests.cs` + extended pins;
suite 226/226). Two deliberate deviations from the plan below: (a) `gridModule` gets no
new contract error — WS-1's `input.default_grid_module` warn+reset already surfaces the
rewrite, and a hard error would reject inputs that generate fine today; (b) SeededRandom
is fixed by clamping `Next()`'s offset at the exclusive bound rather than changing the
divisor — the pathological 1.0 draw (LCG state = uint.MaxValue, seed 653637408 proves
it) no longer escapes, while every historic draw is byte-identical, so the frozen
geometry SHA and all goldens stand untouched. Bonus fix found during RED: a fixed
element legally named `corridor-1` crashed the hypergraph matrix builder (now a
first-wins dictionary, precedent `TopologyGraph.cs:877`).
- Engine: bind exceptions — `engine.exception_detail` diagnostic (type + first message
  line, deterministic); optional logging callback.
- Web: `ILogger` on every failure path (engine backstop, CLI exit code + first 1 KB of
  stderr, artifact-read failures) + correlation id in error JSON.
- Fix V1: start stdout/stderr readers before the stdin write; cancellable write; kill
  registered on the timeout token; catch IOException → existing `cli_failed` outcome.
- JSON 404 for unknown `/api/*` (stop serving the SPA shell); size-cap
  `/api/prompt/parse`; async file reads; broaden artifact catch filters; real
  `/api/health` (schema-version constant + sample probe); static
  `JsonSerializerOptions`; scope `no-store` (vendor immutable, ?v= does its job).
- Fix duplicate/reserved element-id crash (validate uniqueness, name the id);
  SeededRandom division fix; validate `gridModule` in the input contract.
- Exit: any failure reproducible from the log alone; no wedge-able endpoint.

### WS-3 — Geometry safety net (M; the correctness core)
- First, structural prep from audit round 2: split `ValidateVariant` into per-domain
  check methods with `Passed` computed in the caller (V10) — the new checks below land
  in the split, not the monolith; extract a shared `HypergraphConventions` for the
  builder/validator constant twins (V7) and a single shared `ToPolygon` (V8) while in
  these files.
- Replace the overlap predicate with real intersection-area (orthogonal clip) +
  regression tests for co-extent rectangles.
- New validation checks (error severity): room-vs-room overlap; watertight tiling
  |unit − Σ rooms| ≤ tol; per-room min width/depth (wet-room exemption, severity per
  strictness); door-on-host-wall geometry + width ≤ wall; room reachability (warning
  where the dwelling door chain gives up); corridor_connects_core (implement the
  documented claim; recognize German type strings).
- Fix the generators the net will catch: forced-bathroom budget; skip/retype
  sub-minimum bays; SnapBoundaries-style neighbor guard for multi-unit SnapInterior
  (grid × furniture flags stop fighting); `single_dwelling` feasibility gate for
  non-rectangular/holed plates (clear upfront error).
- Consume or reject the dead schema fields (`roomTypes.minArea/minDepth/requiresDaylight
  /isWet` → the new checks; `nonDaylightEdges` → FacadeAnalyzer; else
  `input.field_not_supported` warnings + remove from samples).
- Exit: AGENTS.md invariants are engine-enforced; scoring cannot reward overlap.

### WS-4 — Determinism & performance (S/M)
- Remove/opt-in the wall-clock variant cutoff (deterministic work budget); surface any
  truncation loudly in metadata.
- Sparse hypergraph matrices (triplets) or `emitMatrices` opt-in flag; validate against
  sparse expectations. Target: multi-MB responses gone; time-limit pressure gone.
- Dedupe coincident demising walls (variant-level SegmentKey).
- Exit: same input+seed byte-identical on a slow laptop; 20-variant responses sized
  sanely; goldens regenerated once, deliberately.

### WS-5 — Test floor (M/L; runs parallel to WS-2..4)
- Executed JS tests (Node subprocess from xUnit, mirroring ScriptRegressionTests): the
  boundary-move engine (sliver-plane drag → no overlap, watertight), the
  runSerial/inputRevision state machine (stale run discarded), parsePrompt, saveSvg
  style-mirror completeness. Retire the riskiest source-grep pins as they're replaced;
  keep grep pins only where text IS the contract (CSP, banned patterns).
- WebApplicationFactory tests for `/api/prompt/status|parse` (no-CLI fallback,
  malformed body) + stub-exe tests for RunCliAsync success/garbage/timeout-kill.
- Golden fixtures: flags-on case per mode (studio default grid+minimums; all-five-flags;
  one single-dwelling sample) — extend `regen-golden-contracts.ps1`.
- Cache-buster consistency fact (both ?v= tokens exist, match, date-shaped); adapter
  parity: boot Kestrel + run `test_fp_generate.py` in CI, pin all 5 presets + rules/
  program blocks; EnsureDefaults negative tests (null elements, NaN, gridModule −1);
  `/api/samples`, `/api/schemas/{kind}` facts; PowerShell launcher smoke on Windows
  (SkippableFact, not silent green).
- From audit round 2: a transposed-plate parity test so the vertical halves of the five
  axis-mirrored generator pairs are actually exercised (V11); make CLI `TryReadSample`
  honor its Try-contract and pin the missing-samples-dir behavior (V9).
- Exit: a regression in anything an architect touches fails `dotnet test`.

### WS-6 — Production defaults & packaging (S/M)
- Defaults ON: recommender + critic everywhere (additive outputs, zero geometry risk);
  spine + drift + priors default-checked for new studio documents; engine-level
  defaults decided consciously (flip + regenerate goldens in one commit, or keep
  byte-compat for raw JSON — document which).
- Single-dwelling: shipped sample (`two-bed-apartment-input.json` with program +
  grid + minimums), both sample tables, golden pin, Building/Apartment mode switch in
  the studio, section in `docs/floor-plan-generation-engine.md`.
- Port studio parity to the Grasshopper adapter (dwelling program, rules, plate
  auto-sizing, AI intent pass-through); un-stale its comment; README parity claim true
  again.
- Refresh `docs/roadmap.md` + backfill CHANGELOG; commit the P6 spec + this goal doc.
- UX debt from the register: dwelling stepper min, 1366×768 overflow, 4-tab mobile
  grid, toggle-effect chips in Run Review, AI-parse cancel button, a11y trio, window
  drop guard, named local projects (IndexedDB or server file store) beyond the single
  draft slot.
- V6 (major): form/stepper and inspector edits join the same undo/redo history as
  canvas edits (snapshot before mutate, debounced for keystrokes) — or the undo
  affordance must say it is canvas-only; plus the round-2 frontend minors: single
  startup generate, a generate fetch timeout that un-wedges the toolbar, and
  draft persistence that survives a half-typed Advanced JSON edit.
- Exit: fresh clone → run script → an architect gets best-quality output and can find
  every capability without reading source.

### WS-7 — German deliverables (M/L)
- WoFlV-weighted `wohnflaeche` metric (balcony factor 0.25 default, configurable) +
  DIN 277 BGF/NF breakdown as additive output fields; label existing figures as gross
  polygon areas; one doc page mapping every metric to DIN 277 / WoFlV terms.
- German heuristic brief vocabulary (Zimmer/Wohnung/Bad/Küche/qm; "3-Zimmer" = 2 Schlaf
  + Wohnen) so briefs work without an AI CLI; surface which parser ran; plan the de/en
  UI string table.
- Print sheet: fixed paper scale (1:100/1:50), title block, scale bar, north arrow —
  print stylesheet or SVG→PDF; DXF writer (polylines + the existing layer contract).
- Exit: what leaves the tool is usable in German practice — on paper and in CAD.

### WS-8 — P6 grid-driven layout (L; the capability leap)
- Implement `docs/superpowers/specs/2026-06-30-p6-grid-driven-layout-design.md` as
  spec'd: P6.0 GridFrame lattice + commensurability policy → P6.1 grid corridor →
  P6.2 integer-cell units → P6.3 cell-block rooms (congruent baths, bed-driven
  bedrooms) → P6.4 `layoutMode:"grid"` + real lattice overlay → P6.5 verification
  (on-grid invariants, byte-identity of existing modes, schema 1.2→1.3).
- Exit: the blue grid IS the geometry; bathrooms congruent; plates commensurate.

### WS-9 — EBA portfolio priors (deferred — user-gated)
- Blocked on: EBA plan data (format decision was explicitly deferred 2026-06-30).
- When unblocked: offline extractor → aggregate stats → regenerate
  `PortfolioPriors.Default()` per the P3 regeneration contract; relabel the toggle to
  real provenance. Until then the WS-1 label fix keeps the UI honest.

## Verification protocol (every workstream)

1. Server stopped → `./.dotnet/dotnet.exe test` full suite green (never commit red).
2. Generation-affecting changes: regenerate goldens by script in the same commit; frozen
   SHA-256 byte-identity holds for every path that promises it.
3. Seed sweeps (rectangular 200 / L-shaped 60 / irregular 60 / dwelling 80) all valid +
   deterministic after engine changes.
4. Frontend changes: bump both `?v=` tokens; verify in the live studio (preview server)
   including one screenshot; AGENTS.md editor invariants asserted after geometry edits.
5. Adversarial review workflow over the diff before merge; findings fixed or refuted.
6. `main` pushed after each landed workstream (cross-machine drift hazard).

## Non-goals

Multi-user/SaaS/auth/cloud sync; full IFC adapter (DXF + print first; keep IFC honest
JSON handoff); non-orthogonal geometry; mobile-first UI (graceful ≥1280 px is the bar);
replacing the interval splitter with a general polygon optimizer (roadmap item 1 stays
future work behind P6); paid font bundling (Akkurat remains per-machine drop-in).

## Sizing (rough)

WS-0 one audit-day; WS-1+2 ≈ a focused week; WS-3+4 ≈ 1–2 weeks incl. golden ritual;
WS-5 ≈ 1 week alongside; WS-6 ≈ 2–4 days; WS-7 ≈ 1–2 weeks; WS-8 ≈ multi-week (its own
five-phase track); WS-9 unblocked-on-data. Sequencing: 0 → (1,2) → (3,4,5) → 6 → 7 → 8,
with 9 whenever data arrives.
