// Floor Plan Studio — application shell. Brief panel, plan canvas with variant strip, inspector.
// Drawing: plan-render.js. Direct manipulation: edit.js. All geometry decisions are the engine's.
"use strict";

const state = {
  samples: [],
  input: null,
  brief: "",
  understood: [],
  output: null,
  variants: {},
  originals: {},
  order: [],
  history: {},
  selectedVariantId: "",
  view: "plan",
  tab: "overview",
  tool: "select",
  layers: { furniture: true, labels: true, dimensions: true, circulation: false, graph: false, units: false, grid: false },
  zoom: 1,
  panX: 0,
  panY: 0,
  viewFrame: null,
  panDrag: null,
  spaceHeld: false,
  selection: null,
  busy: false,
  inputDirty: false,
  autoTimer: 0,
  runSerial: 0,
  syncing: false,
  pendingDraft: null
};

const draftKey = "fp3.studio";
const maxPlanLabelFontSize = 0.85;
const maxZoom = 10;
const historyLimit = 80;
const unitTypes = [
  { type: "studio", label: "Studio", min: 25, max: 45 },
  { type: "one_bed", label: "1-Bed", min: 40, max: 65 },
  { type: "two_bed", label: "2-Bed", min: 60, max: 90 },
  { type: "three_bed", label: "3-Bed", min: 80, max: 115 }
];
const programFields = [
  { key: "bedrooms", label: "Bedrooms", min: 0, max: 5, fallback: 2 },
  { key: "bathrooms", label: "Bathrooms", min: 1, max: 4, fallback: 1 },
  { key: "study", label: "Studies", min: 0, max: 3, fallback: 0 },
  { key: "store", label: "Store rooms", min: 0, max: 3, fallback: 0 }
];

const $ = (id) => document.getElementById(id);
const els = {
  projectName: $("projectName"),
  statusPill: $("statusPill"),
  exportBtn: $("exportBtn"),
  exportMenu: $("exportMenu"),
  briefText: $("briefText"),
  briefBtn: $("briefBtn"),
  understood: $("understood"),
  plateWidth: $("plateWidth"),
  plateDepth: $("plateDepth"),
  coreBlock: $("coreBlock"),
  hasCore: $("hasCore"),
  coreFields: $("coreFields"),
  coreX: $("coreX"),
  coreY: $("coreY"),
  coreW: $("coreW"),
  coreD: $("coreD"),
  mixBlock: $("mixBlock"),
  mixRows: $("mixRows"),
  mixAreas: $("mixAreas"),
  mixTotal: $("mixTotal"),
  programBlock: $("programBlock"),
  programSteppers: $("programSteppers"),
  pgDining: $("pgDining"),
  pgBalcony: $("pgBalcony"),
  corridorWidth: $("corridorWidth"),
  doorWidth: $("doorWidth"),
  minUnitArea: $("minUnitArea"),
  variantCount: $("variantCount"),
  strictness: $("strictness"),
  dayBedrooms: $("dayBedrooms"),
  dayLiving: $("dayLiving"),
  templateSelect: $("templateSelect"),
  templateBtn: $("templateBtn"),
  importBtn: $("importBtn"),
  importFile: $("importFile"),
  canvas: $("canvas"),
  planSvg: $("planSvg"),
  viewer3d: $("viewer3d"),
  planTools: $("planTools"),
  modelTools: $("modelTools"),
  viewerHint: $("viewerHint"),
  zoomLabel: $("zoomLabel"),
  layersBtn: $("layersBtn"),
  layersMenu: $("layersMenu"),
  canvasBadge: $("canvasBadge"),
  readout: $("readout"),
  toast: $("toast"),
  emptyState: $("emptyState"),
  variantStrip: $("variantStrip"),
  variantSummary: $("variantSummary"),
  inspector: $("inspector"),
  checkCount: $("checkCount")
};

init();

// ---------------------------------------------------------------------------
// Start-up and wiring
// ---------------------------------------------------------------------------

async function init() {
  buildForm();
  bindEvents();
  bindEditing();
  const params = new URLSearchParams(window.location.search);
  try {
    await loadSamples();
    if (params.get("view") === "3d") {
      state.view = "model3d";
    }
    if (params.get("brief")) {
      els.briefText.value = params.get("brief");
      await generateFromBrief();
      return;
    }
    if (params.get("sample") && state.samples.some((s) => s.name === params.get("sample"))) {
      await loadSample(params.get("sample"), false);
    } else if (!restoreDraft()) {
      await loadSample("rectangular-core", false);
    }
  } catch (error) {
    setStatus("Offline", "bad");
    showEmpty("The studio service is not reachable", window.location.protocol === "file:"
      ? "Start it with scripts/run-web and open http://localhost:5127."
      : error.message);
    return;
  }
  await generate();
  applyPendingDraft();
}

function buildForm() {
  els.mixRows.innerHTML = unitTypes.map((u) => `
    <div class="mix-row">
      <label for="mix-${u.type}">${u.label}</label>
      <input id="mix-${u.type}" type="range" min="0" max="100" step="5" data-mix="${u.type}">
      <output id="mixv-${u.type}">0%</output>
    </div>`).join("");
  els.mixAreas.innerHTML = `<span></span><span>Min m²</span><span>Max m²</span>` + unitTypes.map((u) => `
    <span>${u.label}</span>
    <input type="number" min="10" step="1" data-area-min="${u.type}" aria-label="${u.label} minimum area">
    <input type="number" min="10" step="1" data-area-max="${u.type}" aria-label="${u.label} maximum area">`).join("");
  els.programSteppers.innerHTML = programFields.map((f) => `
    <div class="stepper">
      <span>${f.label}</span>
      <span class="stepper-ctl">
        <button type="button" data-step="${f.key}" data-delta="-1" aria-label="Fewer ${f.label.toLowerCase()}">−</button>
        <output id="pg-${f.key}">0</output>
        <button type="button" data-step="${f.key}" data-delta="1" aria-label="More ${f.label.toLowerCase()}">+</button>
      </span>
    </div>`).join("");
}

function bindEvents() {
  els.briefBtn.addEventListener("click", generateFromBrief);
  els.briefText.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) {
      e.preventDefault();
      generateFromBrief();
    }
  });
  els.briefText.addEventListener("input", () => { state.brief = els.briefText.value; saveDraft(); });
  const left = document.querySelector(".side-left");
  left.addEventListener("input", onFormInput);
  left.addEventListener("change", onFormInput);
  document.querySelectorAll("[data-mode]").forEach((b) => b.addEventListener("click", () => setMode(b.dataset.mode)));
  els.programSteppers.addEventListener("click", (e) => {
    const b = e.target.closest("[data-step]");
    if (!b) {
      return;
    }
    const field = programFields.find((f) => f.key === b.dataset.step);
    const out = $(`pg-${field.key}`);
    out.textContent = String(clamp(Number(out.textContent) + Number(b.dataset.delta), field.min, field.max));
    onFormInput({ target: out });
  });
  els.templateBtn.addEventListener("click", () => loadSample(els.templateSelect.value, true));
  els.importBtn.addEventListener("click", () => els.importFile.click());
  els.importFile.addEventListener("change", importFile);

  document.querySelectorAll("[data-view]").forEach((b) => b.addEventListener("click", () => setView(b.dataset.view)));
  document.querySelectorAll("[data-tab]").forEach((b) => b.addEventListener("click", () => setTab(b.dataset.tab)));
  document.querySelector('[data-action="undo"]').addEventListener("click", undo);
  document.querySelector('[data-action="redo"]').addEventListener("click", redo);
  toggleMenu(els.exportBtn, els.exportMenu);
  toggleMenu(els.layersBtn, els.layersMenu);
  els.exportMenu.addEventListener("click", (e) => {
    const b = e.target.closest("[data-export]");
    if (b) {
      els.exportMenu.hidden = true;
      exportAs(b.dataset.export);
    }
  });
  els.layersMenu.addEventListener("change", (e) => {
    const box = e.target.closest("[data-layer]");
    if (box) {
      state.layers[box.dataset.layer] = box.checked;
      saveDraft();
      render();
    }
  });
  els.planTools.addEventListener("click", (e) => {
    const tool = e.target.closest("[data-tool]");
    const zoom = e.target.closest("[data-zoom]");
    if (tool) {
      setTool(tool.dataset.tool);
    } else if (zoom) {
      zoomBy(zoom.dataset.zoom);
    }
  });
  els.modelTools.addEventListener("click", (e) => {
    const b = e.target.closest("[data-camera]");
    if (b) {
      withViewer((viewer) => viewer.setCameraMode(b.dataset.camera));
    }
  });
  els.variantStrip.addEventListener("click", (e) => {
    const card = e.target.closest("[data-variant]");
    if (card) {
      selectVariant(card.dataset.variant);
    }
  });
  els.inspector.addEventListener("click", onInspectorClick);
  els.inspector.addEventListener("change", onInspectorChange);
  els.planSvg.addEventListener("wheel", onWheel, { passive: false });
  els.planSvg.addEventListener("dblclick", onDoubleClick);
  document.addEventListener("keydown", onKeyDown);
  document.addEventListener("keyup", (e) => {
    if (e.code === "Space") {
      state.spaceHeld = false;
      els.canvas.classList.remove("space-pan");
    }
  });
  let frame = 0;
  window.addEventListener("resize", () => {
    if (!frame) {
      frame = requestAnimationFrame(() => { frame = 0; renderCanvas(); });
    }
  });
}

function toggleMenu(button, menu) {
  button.addEventListener("click", (e) => {
    e.stopPropagation();
    const open = menu.hidden;
    document.querySelectorAll(".menu-list").forEach((m) => { m.hidden = true; });
    menu.hidden = !open;
    button.setAttribute("aria-expanded", open ? "true" : "false");
  });
  document.addEventListener("click", (e) => {
    if (!menu.hidden && !menu.contains(e.target)) {
      menu.hidden = true;
      button.setAttribute("aria-expanded", "false");
    }
  });
}

// ---------------------------------------------------------------------------
// API and brief
// ---------------------------------------------------------------------------

async function api(path, body) {
  const response = await fetch(path, body === undefined
    ? { headers: { Accept: "application/json" } }
    : { method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" }, body: JSON.stringify(body) });
  const text = await response.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch (_) { data = null; }
  if (!response.ok) {
    throw new Error(data && (data.detail || data.title) ? data.detail || data.title : `HTTP ${response.status}`);
  }
  return data;
}

async function loadSamples() {
  state.samples = await api("/api/samples");
  els.templateSelect.innerHTML = state.samples.map((s) => `<option value="${escapeHtml(s.name)}" title="${escapeHtml(s.description || "")}">${escapeHtml(titleCase(s.name))}</option>`).join("");
}

async function loadSample(name, run) {
  const input = await api(`/api/samples/${encodeURIComponent(name)}`);
  els.templateSelect.value = name;
  state.brief = "";
  state.understood = [];
  els.briefText.value = "";
  setInput(input);
  if (run) {
    await generate();
  }
}

async function generateFromBrief() {
  const text = els.briefText.value.trim();
  if (!text) {
    els.briefText.focus();
    showToast("Describe the apartment or floor first.", "warning");
    return;
  }
  try {
    setBusy(true, "Reading brief…");
    const result = await api("/api/brief", { text });
    setBusy(false);
    state.brief = text;
    state.understood = result.understood || [];
    setInput(result.input);
    els.briefText.value = text;
    await generate();
  } catch (error) {
    setBusy(false);
    showToast(`The brief could not be read: ${error.message}`, "error");
  }
}

async function importFile() {
  const file = els.importFile.files && els.importFile.files[0];
  els.importFile.value = "";
  if (!file) {
    return;
  }
  try {
    const data = JSON.parse(await file.text());
    if (data && data.input && data.variant) {
      setInput(data.input);
      await generate();
      adoptVariant(data.variant);
    } else {
      setInput(data.input && data.input.floorplate ? data.input : data);
      await generate();
    }
  } catch (error) {
    showToast(`That file could not be opened: ${error.message}`, "error");
  }
}

// ---------------------------------------------------------------------------
// Input <-> form
// ---------------------------------------------------------------------------

function setInput(input) {
  const doc = clone(input);
  doc.project = doc.project || { id: "project", name: "Floor plan", units: "m", seed: 1 };
  doc.floorplate = doc.floorplate || { outer: { points: rectPoints(0, 0, 42, 22) } };
  doc.fixedElements = doc.fixedElements || [];
  doc.access = doc.access || {};
  doc.access.entryPoints = doc.access.entryPoints || [];
  doc.program = doc.program || {};
  doc.rules = doc.rules || {};
  doc.generationSettings = doc.generationSettings || {};
  state.input = doc;
  state.inputDirty = false;
  clearTimeout(state.autoTimer);
  state.output = null;
  state.variants = {};
  state.originals = {};
  state.order = [];
  state.history = {};
  state.selectedVariantId = "";
  state.selection = null;
  syncForm();
  saveDraft();
  render();
}

const isDwelling = () => state.input && state.input.generationSettings.layoutMode === "single_dwelling";
const firstCore = (input) => (input.fixedElements || []).find((f) => f && f.polygon && f.polygon.points && f.blocksGeneration !== false) || null;

function syncForm() {
  const input = state.input;
  state.syncing = true;
  const plate = boundsOfPoints(input.floorplate.outer.points);
  const rules = input.rules;
  const dwelling = isDwelling();
  document.querySelectorAll("[data-mode]").forEach((b) => b.setAttribute("aria-checked", String(b.dataset.mode === (dwelling ? "single_dwelling" : "multi_unit"))));
  els.plateWidth.value = num(plate.width);
  els.plateDepth.value = num(plate.height);
  els.coreBlock.hidden = dwelling;
  els.mixBlock.hidden = dwelling;
  els.programBlock.hidden = !dwelling;
  const core = firstCore(input);
  const cb = core ? boundsOfPoints(core.polygon.points) : null;
  els.hasCore.checked = Boolean(core);
  els.coreFields.hidden = !core;
  els.coreX.value = num(cb ? cb.minX - plate.minX : 18);
  els.coreY.value = num(cb ? cb.minY - plate.minY : 8);
  els.coreW.value = num(cb ? cb.width : 6);
  els.coreD.value = num(cb ? cb.height : 6);
  const targets = input.program.targetUnitTypes || [];
  const sum = targets.reduce((a, t) => a + (Number(t.targetRatio) || 0), 0) || 1;
  unitTypes.forEach((u) => {
    const t = targets.find((x) => x.type === u.type);
    const pct = t ? Math.round((Number(t.targetRatio) || 0) / sum * 100) : 0;
    $(`mix-${u.type}`).value = String(pct);
    $(`mixv-${u.type}`).textContent = `${pct}%`;
    els.mixAreas.querySelector(`[data-area-min="${u.type}"]`).value = num(t && t.minArea ? t.minArea : u.min);
    els.mixAreas.querySelector(`[data-area-max="${u.type}"]`).value = num(t && t.maxArea ? t.maxArea : u.max);
  });
  updateMixTotal();
  const program = input.program.dwelling || {};
  programFields.forEach((f) => { $(`pg-${f.key}`).textContent = String(Number.isFinite(Number(program[f.key])) && Number(program[f.key]) >= 0 ? program[f.key] : f.fallback); });
  els.pgDining.checked = Number(program.dining) > 0;
  els.pgBalcony.checked = Number(program.balcony) > 0;
  els.corridorWidth.value = num(rules.minCorridorWidth || 1.8);
  els.doorWidth.value = num(rules.doorWidth || 0.9);
  els.minUnitArea.value = num(rules.minUnitArea || 0);
  els.variantCount.value = input.generationSettings.variantCount || 4;
  els.strictness.value = input.generationSettings.strictness || "balanced";
  els.dayBedrooms.checked = rules.requireDaylightForBedrooms !== false;
  els.dayLiving.checked = rules.requireDaylightForLiving !== false;
  els.briefText.value = state.brief || "";
  els.understood.hidden = !state.understood.length;
  els.understood.innerHTML = state.understood.map((u) => `<span>${escapeHtml(u)}</span>`).join("");
  state.syncing = false;
}

function updateMixTotal() {
  const total = unitTypes.reduce((a, u) => a + Number($(`mix-${u.type}`).value), 0);
  els.mixTotal.textContent = total === 100 ? "" : `${total}% · shares are normalised`;
  unitTypes.forEach((u) => { $(`mixv-${u.type}`).textContent = `${$(`mix-${u.type}`).value}%`; });
}

function setMode(mode) {
  if (!state.input || (mode === "single_dwelling") === isDwelling()) {
    return;
  }
  state.input.generationSettings.layoutMode = mode;
  if (mode === "single_dwelling") {
    const plate = boundsOfPoints(state.input.floorplate.outer.points);
    if (plate.width > 20 || plate.height > 16) {
      state.input.floorplate.outer.points = rectPoints(0, 0, 11, 8.4);
    }
    state.input.access.entryPoints = [];
  }
  syncForm();
  readForm();
  scheduleGenerate();
}

function onFormInput(event) {
  if (state.syncing || event.target === els.briefText || !state.input) {
    return;
  }
  if (event.target && event.target.dataset && event.target.dataset.mix) {
    updateMixTotal();
  }
  els.coreFields.hidden = !els.hasCore.checked;
  readForm();
  scheduleGenerate();
}

function readForm() {
  const input = state.input;
  const dwelling = isDwelling();
  const plate = boundsOfPoints(input.floorplate.outer.points);
  const width = clamp(read(els.plateWidth, plate.width), 4, 300);
  const depth = clamp(read(els.plateDepth, plate.height), 4, 300);
  const sx = width / plate.width, sy = depth / plate.height;
  if (Math.abs(sx - 1) > 1e-9 || Math.abs(sy - 1) > 1e-9) {
    const scale = (pts) => (pts || []).forEach((p) => { p.x = round((p.x - plate.minX) * sx); p.y = round((p.y - plate.minY) * sy); });
    scale(input.floorplate.outer.points);
    (input.floorplate.holes || []).forEach((h) => scale(h.points));
    (input.fixedElements || []).forEach((f) => scale(f.polygon && f.polygon.points));
    scale(input.access.entryPoints);
    scale(input.access.verticalCoreAccess);
  }
  input.rules.minCorridorWidth = clamp(read(els.corridorWidth, 1.8), 0.9, 4);
  input.rules.doorWidth = clamp(read(els.doorWidth, 0.9), 0.7, 1.5);
  input.rules.minUnitArea = clamp(read(els.minUnitArea, 0), 0, 400);
  input.rules.requireDaylightForBedrooms = els.dayBedrooms.checked;
  input.rules.requireDaylightForLiving = els.dayLiving.checked;
  input.generationSettings.variantCount = clamp(Math.trunc(read(els.variantCount, 4)), 1, 12);
  input.generationSettings.strictness = els.strictness.value;
  input.generationSettings.layoutMode = dwelling ? "single_dwelling" : "multi_unit";
  if (dwelling) {
    input.fixedElements = [];
    input.access.verticalCoreAccess = [];
    if (!input.access.entryPoints.length) {
      input.access.entryPoints = [{ x: round(width / 2), y: 0 }];
    }
    const program = { kitchens: 1, livings: 1 };
    programFields.forEach((f) => { program[f.key] = Number($(`pg-${f.key}`).textContent); });
    program.dining = els.pgDining.checked ? 1 : 0;
    program.balcony = els.pgBalcony.checked ? 1 : 0;
    input.program = { dwelling: program };
  } else {
    delete input.program.dwelling;
    const b = boundsOfPoints(input.floorplate.outer.points);
    const others = (input.fixedElements || []).filter((f) => f !== firstCore(input));
    if (els.hasCore.checked) {
      const w = clamp(read(els.coreW, 6), 1, width), d = clamp(read(els.coreD, 6), 1, depth);
      const x = b.minX + clamp(read(els.coreX, (width - w) / 2), 0, width - w);
      const y = b.minY + clamp(read(els.coreY, (depth - d) / 2), 0, depth - d);
      const core = firstCore(input) || { id: "core-01", type: "core", blocksGeneration: true };
      core.polygon = { id: core.id, points: rectPoints(x, y, w, d) };
      input.fixedElements = [core, ...others];
    } else {
      input.fixedElements = others;
    }
    input.access.verticalCoreAccess = [];
    input.program.targetUnitTypes = unitTypes.map((u) => {
      const min = clamp(read(els.mixAreas.querySelector(`[data-area-min="${u.type}"]`), u.min), 10, 400);
      const max = Math.max(min, read(els.mixAreas.querySelector(`[data-area-max="${u.type}"]`), u.max));
      return { type: u.type, minArea: min, maxArea: max, targetRatio: Number($(`mix-${u.type}`).value) / 100 };
    }).filter((t) => t.targetRatio > 0);
  }
  saveDraft();
}

function scheduleGenerate() {
  state.inputDirty = true;
  clearTimeout(state.autoTimer);
  state.autoTimer = setTimeout(generate, 650);
  setStatus("Updating…", "busy");
  renderCanvasBadge();
  els.planSvg.classList.add("is-stale");
}

// ---------------------------------------------------------------------------
// Generation, variants, history
// ---------------------------------------------------------------------------

async function generate() {
  if (!state.input) {
    return;
  }
  clearTimeout(state.autoTimer);
  const serial = ++state.runSerial;
  setBusy(true, "Generating…");
  try {
    const response = await api("/api/generate", { input: state.input });
    if (serial !== state.runSerial) {
      return;
    }
    const keep = state.selectedVariantId;
    state.output = response.output;
    state.variants = {};
    state.originals = {};
    state.history = {};
    state.order = [];
    (response.output.variants || []).forEach((v) => {
      state.variants[v.variantId] = v;
      state.originals[v.variantId] = v;
      state.history[v.variantId] = { undo: [], redo: [] };
      state.order.push(v.variantId);
    });
    state.selectedVariantId = state.variants[keep] ? keep : response.bestVariantId || state.order[0] || "";
    state.selection = null;
    state.inputDirty = false;
    saveDraft();
  } catch (error) {
    if (serial === state.runSerial) {
      state.inputDirty = false;
      showToast(error.message, "error");
    }
  } finally {
    if (serial === state.runSerial) {
      setBusy(false);
      render();
    }
  }
}

const current = () => state.variants[state.selectedVariantId] || null;
const variants = () => state.order.map((id) => state.variants[id]).filter(Boolean);
const isEdited = (id) => Boolean(state.variants[id] && state.originals[id] && state.variants[id] !== state.originals[id]);

function selectVariant(id) {
  if (!state.variants[id] || id === state.selectedVariantId) {
    return;
  }
  state.selectedVariantId = id;
  state.selection = null;
  state.zoom = 1;
  state.panX = 0;
  state.panY = 0;
  saveDraft();
  render();
}

function adoptVariant(variant) {
  if (!variant || !variant.variantId) {
    return;
  }
  const id = variant.variantId;
  if (!state.variants[id]) {
    state.order.unshift(id);
    state.originals[id] = variant;
    state.history[id] = { undo: [], redo: [] };
  }
  state.variants[id] = variant;
  state.selectedVariantId = id;
  render();
  recheck();
}

async function recheck() {
  const variant = current();
  if (!variant) {
    return;
  }
  try {
    const result = await api("/api/validate", { input: state.input, variant });
    state.variants[state.selectedVariantId] = result.variant;
    render();
  } catch (error) {
    showToast(error.message, "error");
  }
}

/** Sends one edit to the engine. Accepted edits replace the variant and are undoable. */
async function applyEdit(command, label) {
  const variant = current();
  if (!variant || state.busy) {
    return null;
  }
  if (state.inputDirty) {
    showToast("Wait for the plan to finish updating.", "warning");
    return null;
  }
  try {
    setBusy(true, label || "Applying…");
    const result = await api("/api/edit", { input: state.input, variant, command });
    if (!result.accepted) {
      showToast(result.message, "warning");
      return result;
    }
    const id = state.selectedVariantId;
    const history = state.history[id];
    history.undo.push(state.variants[id]);
    if (history.undo.length > historyLimit) {
      history.undo.shift();
    }
    history.redo = [];
    state.variants[id] = result.variant;
    if (state.selection && !findElement(result.variant, state.selection)) {
      state.selection = null;
    }
    showToast(result.message, "ok");
    saveDraft();
    return result;
  } catch (error) {
    showToast(error.message, "error");
    return null;
  } finally {
    setBusy(false);
    render();
  }
}

function undo() {
  const h = state.history[state.selectedVariantId];
  if (!h || !h.undo.length || state.busy) {
    return;
  }
  h.redo.push(state.variants[state.selectedVariantId]);
  state.variants[state.selectedVariantId] = h.undo.pop();
  state.selection = null;
  saveDraft();
  render();
  showToast("Undone", "ok");
}

function redo() {
  const h = state.history[state.selectedVariantId];
  if (!h || !h.redo.length || state.busy) {
    return;
  }
  h.undo.push(state.variants[state.selectedVariantId]);
  state.variants[state.selectedVariantId] = h.redo.pop();
  state.selection = null;
  saveDraft();
  render();
  showToast("Redone", "ok");
}

function revert() {
  const id = state.selectedVariantId;
  if (!isEdited(id)) {
    return;
  }
  const h = state.history[id];
  h.undo.push(state.variants[id]);
  h.redo = [];
  state.variants[id] = state.originals[id];
  state.selection = null;
  saveDraft();
  render();
  showToast("Back to the generated plan. Undo restores your edits.", "ok");
}

// ---------------------------------------------------------------------------
// Draft (per browser, best effort)
// ---------------------------------------------------------------------------

function saveDraft() {
  try {
    const edited = {};
    state.order.forEach((id) => { if (isEdited(id)) { edited[id] = state.variants[id]; } });
    localStorage.setItem(draftKey, JSON.stringify({ input: state.input, brief: state.brief, understood: state.understood, selected: state.selectedVariantId, layers: state.layers, edited }));
  } catch (_) {
    // Storage blocked or full: the studio still works.
  }
}

function restoreDraft() {
  try {
    const draft = JSON.parse(localStorage.getItem(draftKey) || "null");
    if (!draft || !draft.input || !draft.input.floorplate) {
      return false;
    }
    state.brief = draft.brief || "";
    state.understood = draft.understood || [];
    Object.assign(state.layers, draft.layers || {});
    setInput(draft.input);
    state.pendingDraft = { edited: draft.edited || {}, selected: draft.selected || "" };
    return true;
  } catch (_) {
    return false;
  }
}

function applyPendingDraft() {
  const pending = state.pendingDraft;
  state.pendingDraft = null;
  if (!pending) {
    return;
  }
  Object.entries(pending.edited).forEach(([id, v]) => { if (state.variants[id] && v && v.variantId === id) { state.variants[id] = v; } });
  if (state.variants[pending.selected]) {
    state.selectedVariantId = pending.selected;
  }
  render();
}

// ---------------------------------------------------------------------------
// Rendering
// ---------------------------------------------------------------------------

function render() {
  const variant = current();
  els.projectName.textContent = projectName();
  document.querySelectorAll("[data-view]").forEach((b) => b.setAttribute("aria-selected", String(b.dataset.view === state.view)));
  document.querySelectorAll("[data-tab]").forEach((b) => b.setAttribute("aria-selected", String(b.dataset.tab === state.tab)));
  els.layersMenu.querySelectorAll("[data-layer]").forEach((box) => { box.checked = Boolean(state.layers[box.dataset.layer]); });
  const h = state.history[state.selectedVariantId];
  document.querySelector('[data-action="undo"]').disabled = !h || !h.undo.length || state.busy;
  document.querySelector('[data-action="redo"]').disabled = !h || !h.redo.length || state.busy;
  els.briefBtn.disabled = state.busy;
  if (!state.busy) {
    if (!state.output) {
      setStatus("Ready", "idle");
    } else if (!variant) {
      setStatus("No plan", "bad");
    } else if (variant.status === "valid") {
      setStatus(isEdited(variant.variantId) ? "Edited · valid" : "Valid", "ok");
    } else {
      setStatus(`${variant.validation.errorCount} issue${variant.validation.errorCount === 1 ? "" : "s"}`, "bad");
    }
  }
  renderCanvas();
  renderVariants();
  renderInspector();
}

function renderCanvasBadge() {
  const text = state.inputDirty ? "Updating plan…" : (current() && isEdited(state.selectedVariantId) ? "Edited" : "");
  els.canvasBadge.hidden = !text;
  els.canvasBadge.textContent = text;
}

function renderCanvas() {
  const variant = current();
  const bounds = plateBounds();
  els.canvas.dataset.tool = state.view === "plan" ? state.tool : "";
  els.planTools.hidden = state.view !== "plan";
  els.modelTools.hidden = state.view !== "model3d";
  els.planTools.querySelectorAll("[data-tool]").forEach((b) => b.classList.toggle("active", b.dataset.tool === state.tool));
  els.zoomLabel.textContent = `${Math.round(state.zoom * 100)}%`;
  els.planSvg.classList.toggle("is-stale", state.inputDirty);
  renderCanvasBadge();
  if (!variant) {
    showEmpty(state.output ? "No plan for this brief" : (state.busy ? "Generating…" : "No plan yet"),
      state.output ? firstProblem() : "Write a brief or load a template, then generate.");
  } else {
    els.emptyState.hidden = true;
  }
  if (state.view === "model3d") {
    els.planSvg.style.display = "none";
    els.viewer3d.hidden = false;
    if (variant && bounds) {
      const scene = buildModelScene(variant, state.input, bounds);
      withViewer((viewer) => { viewer.setScene(scene); viewer.setActive(true); });
    }
    return;
  }
  els.planSvg.style.display = "";
  els.viewer3d.hidden = true;
  if (viewerApi) {
    viewerApi.setActive(false);
  }
  drawPlan(variant, bounds);
}

function previewTransform() {
  return "scale(1,-1)";
}

function plateBounds() {
  if (state.output && state.output.site && state.output.site.bounds) {
    return state.output.site.bounds;
  }
  return state.input ? boundsOfPoints(state.input.floorplate.outer.points) : null;
}

function drawPlan(variant, bounds) {
  clearSvg();
  if (!bounds) {
    return;
  }
  const style = document.createElementNS("http://www.w3.org/2000/svg", "style");
  style.textContent = planDrawingCss();
  els.planSvg.appendChild(style);
  renderSvgDefs();
  els.planSvg.setAttribute("viewBox", previewViewBox(bounds, state.zoom));
  els.planSvg.setAttribute("preserveAspectRatio", "xMidYMid meet");
  const group = svgEl("g", { transform: previewTransform() });
  els.planSvg.appendChild(group);
  // The white sheet holds the drawing and its dimension strings (same offsets as renderDimensionGuides).
  const maxDim = Math.max(bounds.width, bounds.height);
  const margin = Math.max(maxDim * 0.075, 1.6) + Math.max(maxDim * 0.024, 0.58) + 0.7;
  group.appendChild(svgEl("rect", { class: "plan-sheet", x: round(bounds.minX - margin), y: round(bounds.minY - margin), width: round(bounds.width + margin * 2), height: round(bounds.height + margin * 2) }));
  if (state.layers.dimensions) {
    renderDimensionGuides(bounds, "m");
  }
  renderNorthArrow(bounds);
  renderPlanGrid(group, bounds);
  const site = state.output ? state.output.site : null;
  const outlines = site && site.floorplate.length ? site.floorplate.map((p) => p.points) : [state.input.floorplate.outer.points];
  outlines.forEach((points) => group.appendChild(polygonEl(points, "boundary")));
  const cores = site ? site.cores : (state.input.fixedElements || []).map((f) => ({ id: f.id, type: f.type, polygons: [f.polygon], bounds: boundsOfPoints(f.polygon.points) }));
  cores.forEach((core) => {
    (core.polygons || []).forEach((p) => group.appendChild(polygonEl(p.points, selectableClass("fixed", "core", core.id), selectableAttributes("core", core.id))));
    const b = core.bounds;
    if (b && b.width >= 2 && b.height >= 1.2) {
      const size = clamp(Math.min(b.width, b.height) * 0.16, 0.3, 0.55);
      const label = svgEl("text", { class: "core-label", x: round(b.minX + b.width / 2), y: round(-(b.minY + b.height / 2) + size * 0.34), "text-anchor": "middle", "font-size": formatNumber(size, 2) });
      label.textContent = (core.type || "core").toUpperCase();
      els.planSvg.appendChild(label);
    }
  });
  renderInputAccessMarkers(group, state.input, bounds);
  if (!variant) {
    return;
  }
  (variant.rooms || []).forEach((room) => {
    group.appendChild(polygonEl(room.polygon.points, selectableClass(`room ${roomCategoryClass(room)}`, "room", room.id), selectableAttributes("room", room.id)));
  });
  (variant.corridors || []).forEach((c) => {
    group.appendChild(polygonEl(c.polygon.points, selectableClass("corridor", "corridor", c.id), selectableAttributes("corridor", c.id)));
  });
  renderPlanGlyphLayer(group, variant);
  const wallById = new Map((variant.walls || []).map((w) => [w.id, w]));
  (variant.walls || []).forEach((w) => renderWallSegment(group, w));
  (variant.doorsOpenings || []).forEach((d) => renderDoorOpening(group, d, wallById.get(d.hostWall), bounds, variant));
  renderWindowLayer(group, variant);
  if (state.layers.units) {
    const layer = svgEl("g", { class: "unit-outlines", "pointer-events": "none" });
    (variant.units || []).forEach((u) => layer.appendChild(polygonEl(u.polygon.points, "unit-outline")));
    group.appendChild(layer);
  }
  if (state.layers.graph) {
    renderSpatialGraph(group, variant);
  }
  if (state.layers.circulation) {
    renderCirculationOverlay(group, variant, bounds);
  }
  renderSelectedRoomHalo(group, variant);
  renderRoomLabels(variant);
  if (state.layers.units) {
    (variant.units || []).forEach((u) => {
      const t = svgEl("text", { class: "unit-tag", x: round(u.bounds.minX + 0.3), y: round(-(u.bounds.maxY - 0.6)), "font-size": "0.42" });
      t.textContent = `${shortUnitType(u.type)} · ${formatNumber(u.area, 0)} m²`;
      els.planSvg.appendChild(t);
    });
  }
  renderSelectionOverlay(group, variant);
}

function showEmpty(title, text) {
  els.emptyState.hidden = false;
  els.emptyState.innerHTML = `<div class="empty-card"><strong>${escapeHtml(title)}</strong><p>${escapeHtml(text)}</p></div>`;
}

function firstProblem() {
  const d = (state.output && state.output.diagnostics) || [];
  const hit = d.find((x) => x.severity === "error") || d.find((x) => x.severity === "warning");
  return hit ? hit.message : "No valid layout fits these constraints.";
}

function renderVariants() {
  const list = variants();
  const valid = list.filter((v) => v.status === "valid").length;
  els.variantSummary.textContent = list.length ? `${valid} of ${list.length} valid · ranked by score` : "";
  if (!list.length) {
    els.variantStrip.innerHTML = `<div class="empty-text">${state.busy ? "Generating…" : "Variants appear here after you generate."}</div>`;
    return;
  }
  const site = state.output && state.output.site;
  els.variantStrip.innerHTML = list.map((v, i) => {
    const m = v.metrics;
    const tags = [
      i === 0 && v.status === "valid" ? '<span class="tag tag-best">Best</span>' : "",
      isEdited(v.variantId) ? '<span class="tag tag-edit">Edited</span>' : "",
      v.status === "valid" ? "" : '<span class="tag tag-bad">Issues</span>'
    ].join("");
    return `
      <button type="button" class="variant-card${v.variantId === state.selectedVariantId ? " active" : ""}" data-variant="${escapeHtml(v.variantId)}" aria-pressed="${v.variantId === state.selectedVariantId}">
        ${variantThumbnailSvg(v, site)}
        <span>
          <span class="v-title">Option ${i + 1} ${tags}</span>
          <span class="v-meta">${isDwelling()
            ? `${m.roomCount} rooms · ${formatNumber(m.netArea, 0)} m²<br>quality ${formatPercent(m.unitQuality, 0)}`
            : `${m.unitCount} units · ${formatPercent(m.efficiency, 0)} efficient<br>${escapeHtml(compactMix(v.units))}`}</span>
        </span>
      </button>`;
  }).join("");
}

// ---------------------------------------------------------------------------
// Inspector
// ---------------------------------------------------------------------------

function setTab(tab) {
  state.tab = tab;
  if (tab !== "overview") {
    state.selection = null;
  }
  render();
}

function renderInspector() {
  const variant = current();
  const errors = variant ? variant.validation.errorCount : 0;
  els.checkCount.textContent = errors ? String(errors) : "";
  if (!variant) {
    els.inspector.innerHTML = `<p class="empty-text">${state.output ? escapeHtml(firstProblem()) : "Generate a plan to see its numbers here."}</p>`;
    return;
  }
  if (state.selection && state.tab === "overview") {
    els.inspector.innerHTML = selectionHtml(variant);
    return;
  }
  els.inspector.innerHTML = state.tab === "rooms" ? scheduleHtml(variant) : state.tab === "checks" ? checksHtml(variant) : overviewHtml(variant);
}

function overviewHtml(v) {
  const m = v.metrics;
  const errors = v.validation.errorCount, warnings = v.validation.warningCount;
  const verdict = errors
    ? `<div class="verdict verdict-bad"><b>${errors} issue${errors === 1 ? "" : "s"} to fix</b><p>See Checks — click an issue to find it on the plan.</p></div>`
    : warnings
      ? `<div class="verdict verdict-warn"><b>Valid, ${warnings} note${warnings === 1 ? "" : "s"}</b><p>All rules pass; some rooms or units are outside their preferred size.</p></div>`
      : `<div class="verdict verdict-ok"><b>Valid</b><p>All rooms reachable, daylit and within their minimums.</p></div>`;
  const targets = (state.input.program && state.input.program.targetUnitTypes) || [];
  const sum = targets.reduce((a, t) => a + (Number(t.targetRatio) || 0), 0) || 1;
  const rows = aggregateUnits(v.units);
  const mix = rows.length && !isDwelling() ? `
    <div class="section">
      <div class="section-title"><h3>Unit mix</h3><span class="hint">bar = actual · tick = target</span></div>
      <div class="bars">${rows.map((r) => {
        const share = r.count / Math.max(1, m.unitCount);
        const t = targets.find((x) => x.type === r.type);
        const target = t ? (Number(t.targetRatio) || 0) / sum : null;
        return `<div class="bar-row"><span>${escapeHtml(shortUnitType(r.type))}</span>
          <span class="bar"><i style="width:${Math.round(share * 100)}%"></i>${target !== null ? `<b style="left:${Math.round(target * 100)}%"></b>` : ""}</span>
          <em>${r.count} · ${formatNumber(r.averageArea, 0)} m²</em></div>`;
      }).join("")}</div>
    </div>` : "";
  const editedRow = isEdited(v.variantId)
    ? `<div class="section"><div class="section-title"><h3>Edits</h3><button type="button" class="link" data-act="revert">Revert to generated</button></div><p class="hint">${state.history[v.variantId].undo.length} change(s) on this option. Every edit was re-validated by the engine.</p></div>`
    : "";
  return `
    <div class="section">
      ${verdict}
      <div class="kpis">${isDwelling() ? `
        <div class="kpi"><span>Floor area</span><strong>${formatNumber(m.netArea, 0)}<small> m²</small></strong></div>
        <div class="kpi"><span>Rooms</span><strong>${m.roomCount}</strong><small>${v.rooms.filter((r) => r.roomType === "bedroom").length} bedrooms</small></div>
        <div class="kpi"><span>Living space</span><strong>${formatNumber(v.rooms.filter((r) => ["living", "dining", "kitchen"].includes(r.roomType)).reduce((a, r) => a + r.area, 0), 0)}<small> m²</small></strong><small>living, dining, kitchen</small></div>
        <div class="kpi"><span>Room quality</span><strong>${formatPercent(m.unitQuality, 0)}</strong><small>sizes and proportions</small></div>` : `
        <div class="kpi"><span>Units</span><strong>${m.unitCount}</strong></div>
        <div class="kpi"><span>Net area</span><strong>${formatNumber(m.netArea, 0)}<small> m²</small></strong></div>
        <div class="kpi"><span>Efficiency</span><strong>${formatPercent(m.efficiency, 0)}</strong><small>net / (gross − cores)</small></div>
        <div class="kpi"><span>Room quality</span><strong>${formatPercent(m.unitQuality, 0)}</strong><small>sizes and proportions</small></div>`}
      </div>
    </div>
    ${mix}
    <div class="section">
      <div class="section-title"><h3>Areas</h3><span class="hint">to wall centrelines</span></div>
      <div class="rows">
        <div class="row"><span>Gross floor</span><strong>${formatNumber(m.grossArea, 1)} m²</strong></div>
        <div class="row"><span>Apartments</span><strong>${formatNumber(m.netArea, 1)} m² · ${formatPercent(m.netGrossRatio, 0)}</strong></div>
        ${m.circulationArea ? `<div class="row"><span>Corridors and lobby</span><strong>${formatNumber(m.circulationArea, 1)} m²</strong></div>` : ""}
        ${m.coreArea ? `<div class="row"><span>Cores</span><strong>${formatNumber(m.coreArea, 1)} m²</strong></div>` : ""}
        ${m.commonStorageArea ? `<div class="row"><span>Storage and shafts</span><strong>${formatNumber(m.commonStorageArea, 1)} m²</strong></div>` : ""}
      </div>
    </div>
    ${editedRow}
    <div class="section">
      <p class="hint">Click a room, wall, door or window to change it. Drag walls, doors and windows directly; add doors, windows or split rooms with the tools under the plan.</p>
    </div>`;
}

function scheduleHtml(v) {
  const rooms = v.rooms;
  const groups = (v.units || []).map((u) => {
    const unitRooms = rooms.filter((r) => r.unitId === u.id);
    return `<div class="schedule-unit">
      <button type="button" data-select="unit:${escapeHtml(u.id)}" class="${isSelection("unit", u.id) ? "active" : ""}">${escapeHtml(u.name)} <span>${escapeHtml(u.id)} · ${formatNumber(u.area, 1)} m²</span></button>
      ${unitRooms.map(roomRow).join("")}
    </div>`;
  });
  const common = rooms.filter((r) => !r.unitId);
  if (common.length) {
    groups.push(`<div class="schedule-unit"><button type="button" disabled>Common <span>${common.length} room(s)</span></button>${common.map(roomRow).join("")}</div>`);
  }
  const summary = aggregateUnits(v.units);
  const total = summary.reduce((a, r) => a + r.totalArea, 0);
  return `
    ${!isDwelling() ? `<div class="section"><div class="section-title"><h3>Units</h3></div>
      <table class="table"><thead><tr><th>Type</th><th>No.</th><th>Avg</th><th>Range</th><th>Total</th></tr></thead><tbody>
      ${summary.map((r) => `<tr><td>${escapeHtml(shortUnitType(r.type))}</td><td>${r.count}</td><td>${formatNumber(r.averageArea, 1)}</td><td>${formatNumber(r.minArea, 0)}–${formatNumber(r.maxArea, 0)}</td><td>${formatNumber(r.totalArea, 1)}</td></tr>`).join("")}
      <tr><td><b>Total</b></td><td><b>${v.units.length}</b></td><td></td><td></td><td><b>${formatNumber(total, 1)}</b></td></tr></tbody></table>
      <p class="hint">Areas in m².</p></div>` : ""}
    <div class="section"><div class="section-title"><h3>Rooms</h3><span class="hint">${rooms.length} rooms</span></div>${groups.join("")}</div>`;
}

function compactMix(units) {
  const short = { studio: "S", one_bed: "1B", two_bed: "2B", three_bed: "3B", four_bed: "4B" };
  return aggregateUnits(units).map((r) => `${r.count}×${short[r.type] || r.type}`).join("  ") || "—";
}

function roomRow(r) {
  return `<button type="button" class="schedule-room${isSelection("room", r.id) ? " active" : ""}" data-select="room:${escapeHtml(r.id)}">
    ${escapeHtml(r.name)}<span>${formatNumber(r.width, 2)} × ${formatNumber(r.depth, 2)}</span><strong>${formatNumber(r.area, 1)} m²</strong></button>`;
}

function checksHtml(v) {
  const findings = v.validation.checks.filter((c) => c.name.includes(".") && c.severity !== "info");
  const notes = (v.diagnostics || []).concat((state.output && state.output.diagnostics) || []).filter((d) => d.severity !== "info");
  const groups = v.validation.checks.filter((c) => !c.name.includes("."));
  const issue = (sev, title, text, source) => `<button type="button" class="issue ${sev}" ${source ? `data-find="${escapeHtml(source)}"` : ""}><i></i><span><strong>${escapeHtml(title)}</strong><span>${escapeHtml(text)}</span></span></button>`;
  return `
    <div class="section">
      <div class="section-title"><h3>Rule checks</h3></div>
      <div class="rows">${groups.map((g) => `<div class="row"><span>${escapeHtml(humanizeCode(g.name))}</span><strong class="${g.passed ? "good-text" : ""}">${g.passed ? (g.severity === "warning" ? "Notes" : "Pass") : "Fail"}</strong></div>`).join("")}</div>
    </div>
    <div class="section">
      <div class="section-title"><h3>Issues</h3><span class="hint">${findings.length}</span></div>
      ${findings.length ? findings.map((f) => issue(f.severity, humanizeCode(f.name.split(".")[1]), f.reason, f.sourceId)).join("") : '<p class="empty-text good-text">Nothing to fix.</p>'}
    </div>
    ${notes.length ? `<div class="section"><div class="section-title"><h3>Generator notes</h3></div>${notes.map((n) => issue(n.severity, humanizeCode(n.code.split(".").pop()), n.message, n.sourceId)).join("")}</div>` : ""}`;
}

function selectionHtml(v) {
  const sel = state.selection;
  const item = findElement(v, sel);
  if (!item) {
    state.selection = null;
    return overviewHtml(v);
  }
  const back = `<button type="button" class="link" data-act="deselect">← Overview</button>`;
  const notes = v.validation.checks.filter((c) => c.name.includes(".") && c.sourceId === item.id && c.severity !== "info")
    .map((c) => `<div class="note ${c.severity}">${escapeHtml(c.reason)}</div>`).join("");
  let title = "", sub = "", body = "";
  if (sel.kind === "room") {
    const unit = (v.units || []).find((u) => u.id === item.unitId);
    title = item.name;
    sub = `${formatNumber(item.width, 2)} × ${formatNumber(item.depth, 2)} m · ${formatNumber(item.area, 1)} m² · ${item.daylight ? "window" : "no window"}${unit ? ` · ${unit.name} ${unit.id}` : ""}`;
    const near = adjacentSpaces(v, item);
    const merge = near.filter((n) => n.kind === "room" && n.unitId === item.unitId && n.fullSide);
    const doorTo = near.filter((n) => n.length >= 0.9 && !v.doorsOpenings.some((d) => d.connectsSpaces.includes(n.id) && d.connectsSpaces.includes(item.id)));
    body = `
      <label class="form-row"><span>Use</span><select data-change="type">${["living", "bedroom", "kitchen", "dining", "bathroom", "wc", "hall", "storage", "study", "utility", "pooja", "balcony"].map((t) => `<option value="${t}"${t === item.roomType ? " selected" : ""}>${titleCase(t)}</option>`).join("")}</select></label>
      <div class="actions">
        <button type="button" class="btn btn-small" data-act="split-long">Split across</button>
        <button type="button" class="btn btn-small" data-act="split-short">Split along</button>
        <button type="button" class="btn btn-small" data-act="add-window">Add window</button>
      </div>
      ${merge.length ? `<label class="form-row"><span>Merge with</span><select data-change="merge"><option value="">Choose…</option>${merge.map((n) => `<option value="${escapeHtml(n.id)}">${escapeHtml(n.name)}</option>`).join("")}</select></label>` : ""}
      ${doorTo.length ? `<label class="form-row"><span>Add a door to</span><select data-change="door-to"><option value="">Choose…</option>${doorTo.map((n) => `<option value="${escapeHtml(n.id)}">${escapeHtml(n.name)}</option>`).join("")}</select></label>` : ""}`;
  } else if (sel.kind === "door") {
    title = item.kind === "opening" ? "Opening" : item.kind === "entrance" ? "Entrance door" : item.kind === "exterior" ? "Building entrance" : "Door";
    sub = `${formatNumber(item.width, 2)} m · ${item.connectsSpaces.map((id) => spaceName(v, id)).join(" ↔ ")}`;
    body = item.kind === "opening"
      ? `<div class="actions"><button type="button" class="btn btn-small" data-act="to-door">Make it a door</button><button type="button" class="btn btn-small btn-danger" data-act="remove-door">Close it</button></div>`
      : `<label class="form-row"><span>Width</span><span class="input-unit"><input type="number" min="0.6" max="2.5" step="0.05" value="${formatNumber(item.width, 2)}" data-change="door-width"><em>m</em></span></label>
        <div class="actions">
          <button type="button" class="btn btn-small" data-act="flip-hinge">Flip hinge</button>
          <button type="button" class="btn btn-small" data-act="flip-swing">Flip swing</button>
          <button type="button" class="btn btn-small" data-act="to-opening">Make opening</button>
          <button type="button" class="btn btn-small btn-danger" data-act="remove-door">Delete</button>
        </div><p class="hint">Drag the door along its wall, or onto another wall to connect different rooms.</p>`;
  } else if (sel.kind === "window") {
    title = "Window";
    sub = `${formatNumber(item.width, 2)} m · ${spaceName(v, item.roomId)}`;
    body = `<label class="form-row"><span>Width</span><span class="input-unit"><input type="number" min="0.4" max="6" step="0.05" value="${formatNumber(item.width, 2)}" data-change="window-width"><em>m</em></span></label>
      <div class="actions"><button type="button" class="btn btn-small btn-danger" data-act="remove-window">Delete</button></div>`;
  } else if (sel.kind === "wall") {
    const c = item.centerline;
    const vertical = Math.abs(c.start.x - c.end.x) < 1e-6;
    const fixed = item.layerType === "exterior" || item.layerType === "core";
    title = `${titleCase(item.layerType === "unit_demising" ? "party" : item.layerType)} wall`;
    sub = `${formatNumber(Math.hypot(c.end.x - c.start.x, c.end.y - c.start.y), 2)} m long · ${formatNumber(item.thickness * 1000, 0)} mm`;
    body = fixed ? `<p class="hint">Exterior and core walls are fixed by the site.</p>` : `
      <label class="form-row"><span>Position ${vertical ? "x" : "y"}</span><span class="input-unit"><input type="number" step="0.05" value="${formatNumber(vertical ? c.start.x : c.start.y, 2)}" data-change="wall-at"><em>m</em></span></label>
      <div class="actions"><button type="button" class="btn btn-small" data-act="nudge-">−10 cm</button><button type="button" class="btn btn-small" data-act="nudge+">+10 cm</button></div>
      <p class="hint">Drag the wall on the plan; rooms on both sides follow and doors stay attached.</p>`;
  } else if (sel.kind === "unit") {
    title = `${item.name} ${item.id}`;
    sub = `${formatNumber(item.area, 1)} m² · ${item.roomIds.length} rooms`;
    body = `<label class="form-row"><span>Unit type</span><select data-change="unit-type">${["studio", "one_bed", "two_bed", "three_bed", "four_bed"].map((t) => `<option value="${t}"${t === item.type ? " selected" : ""}>${shortUnitType(t)}</option>`).join("")}</select></label>`;
  } else if (sel.kind === "corridor") {
    title = item.name;
    sub = `${formatNumber(item.width, 2)} m wide · ${formatNumber(item.area, 1)} m²`;
  } else if (sel.kind === "core") {
    title = "Core";
    sub = "Fixed by the brief. Move it in the Building section.";
  }
  return `<div class="section">${back}<div class="inspect-head"><h3>${escapeHtml(title)}</h3></div><div class="inspect-sub">${escapeHtml(sub)}</div>${notes}${body}</div>`;
}

function findElement(variant, selection) {
  if (!variant || !selection) {
    return null;
  }
  if (selection.kind === "core") {
    return ((state.output && state.output.site && state.output.site.cores) || []).find((c) => c.id === selection.id) || null;
  }
  const lists = { room: variant.rooms, unit: variant.units, corridor: variant.corridors, door: variant.doorsOpenings, window: variant.windows, wall: variant.walls };
  return (lists[selection.kind] || []).find((x) => x.id === selection.id) || null;
}

function spaceName(v, id) {
  if (id === "outside") {
    return "Outside";
  }
  const s = (v.rooms || []).find((r) => r.id === id) || (v.corridors || []).find((c) => c.id === id);
  return s ? s.name : titleCase(id);
}

function adjacentSpaces(v, room) {
  const a = room.bounds;
  const out = [];
  const near = (x, y) => Math.abs(x - y) < 1e-6;
  [["room", v.rooms], ["corridor", v.corridors]].forEach(([kind, list]) => (list || []).forEach((s) => {
    const b = s.bounds;
    if (s.id === room.id) {
      return;
    }
    let length = 0, full = false;
    if (near(a.maxX, b.minX) || near(b.maxX, a.minX)) {
      length = Math.min(a.maxY, b.maxY) - Math.max(a.minY, b.minY);
      full = near(a.minY, b.minY) && near(a.maxY, b.maxY);
    } else if (near(a.maxY, b.minY) || near(b.maxY, a.minY)) {
      length = Math.min(a.maxX, b.maxX) - Math.max(a.minX, b.minX);
      full = near(a.minX, b.minX) && near(a.maxX, b.maxX);
    }
    if (length > 0.05) {
      out.push({ id: s.id, kind, name: s.name, unitId: s.unitId || null, length, fullSide: full, bounds: b });
    }
  }));
  return out;
}

function sharedMid(a, b) {
  const near = (x, y) => Math.abs(x - y) < 1e-6;
  if (near(a.maxX, b.minX) || near(b.maxX, a.minX)) {
    return { x: near(a.maxX, b.minX) ? a.maxX : a.minX, y: (Math.max(a.minY, b.minY) + Math.min(a.maxY, b.maxY)) / 2 };
  }
  return { x: (Math.max(a.minX, b.minX) + Math.min(a.maxX, b.maxX)) / 2, y: near(a.maxY, b.minY) ? a.maxY : a.minY };
}

function wallNudge(wall, delta) {
  const c = wall.centerline;
  const vertical = Math.abs(c.start.x - c.end.x) < 1e-6;
  return { op: "move_wall", wallId: wall.id, to: round((vertical ? c.start.x : c.start.y) + delta) };
}

function onInspectorClick(e) {
  const pick = e.target.closest("[data-select]");
  if (pick) {
    const [kind, id] = pick.dataset.select.split(":");
    state.selection = { kind, id };
    state.tab = "overview";
    render();
    return;
  }
  const find = e.target.closest("[data-find]");
  if (find) {
    const id = find.dataset.find;
    const kind = ["room", "door", "window", "unit", "corridor", "wall"].find((k) => findElement(current(), { kind: k, id }));
    if (kind) {
      state.selection = { kind, id };
      state.tab = "overview";
      render();
    }
    return;
  }
  const act = e.target.closest("[data-act]");
  if (!act) {
    return;
  }
  const a = act.dataset.act;
  if (a === "deselect") {
    state.selection = null;
    render();
    return;
  }
  if (a === "revert") {
    revert();
    return;
  }
  const v = current();
  const item = findElement(v, state.selection);
  if (!item) {
    return;
  }
  const b = item.bounds;
  const longX = b && b.width >= b.height;
  const commands = {
    "split-long": () => ({ op: "split_room", roomId: item.id, axis: longX ? "x" : "y", at: longX ? b.minX + b.width / 2 : b.minY + b.height / 2 }),
    "split-short": () => ({ op: "split_room", roomId: item.id, axis: longX ? "y" : "x", at: longX ? b.minY + b.height / 2 : b.minX + b.width / 2 }),
    "add-window": () => ({ op: "add_window", roomId: item.id, x: b.minX + b.width / 2, y: b.minY + b.height / 2 }),
    "flip-hinge": () => ({ op: "flip_door", doorId: item.id, flip: "hinge" }),
    "flip-swing": () => ({ op: "flip_door", doorId: item.id, flip: "swing" }),
    "to-opening": () => ({ op: "set_door_kind", doorId: item.id, kind: "opening" }),
    "to-door": () => ({ op: "set_door_kind", doorId: item.id, kind: "door" }),
    "remove-door": () => ({ op: "remove_door", doorId: item.id }),
    "remove-window": () => ({ op: "remove_window", windowId: item.id }),
    "nudge-": () => wallNudge(item, -0.1),
    "nudge+": () => wallNudge(item, 0.1)
  };
  if (commands[a]) {
    applyEdit(commands[a]());
  }
}

function onInspectorChange(e) {
  const field = e.target.closest("[data-change]");
  const v = current();
  const item = findElement(v, state.selection);
  if (!field || !item || field.value === "") {
    return;
  }
  const value = field.value;
  const commands = {
    type: () => ({ op: "set_room_type", roomId: item.id, type: value }),
    merge: () => ({ op: "merge_rooms", roomId: item.id, otherRoomId: value }),
    "door-to": () => {
      const other = adjacentSpaces(v, item).find((n) => n.id === value);
      const p = other ? sharedMid(item.bounds, other.bounds) : null;
      return p ? { op: "add_door", fromSpace: item.id, toSpace: value, x: p.x, y: p.y } : null;
    },
    "door-width": () => ({ op: "resize_door", doorId: item.id, width: Number(value) }),
    "window-width": () => ({ op: "resize_window", windowId: item.id, width: Number(value) }),
    "wall-at": () => ({ op: "move_wall", wallId: item.id, to: Number(value) }),
    "unit-type": () => ({ op: "set_unit_type", unitId: item.id, type: value })
  };
  const make = commands[field.dataset.change];
  const command = make ? make() : null;
  if (command) {
    applyEdit(command);
  }
}

// ---------------------------------------------------------------------------
// Views, zoom, keyboard
// ---------------------------------------------------------------------------

function setView(view) {
  if (view === state.view) {
    return;
  }
  cancelGesture();
  state.view = view;
  render();
}

function setTool(tool) {
  cancelGesture();
  state.tool = ["select", "door", "window", "split"].includes(tool) ? tool : "select";
  render();
  const hints = { select: "", door: "Click on a wall between two spaces to add a door.", window: "Click inside a room near its facade to add a window.", split: "Click inside a room to split it. Shift turns the cut." };
  if (hints[state.tool]) {
    showToast(hints[state.tool], "ok");
  }
}

function zoomBy(kind) {
  if (kind === "fit") {
    state.zoom = 1;
    state.panX = 0;
    state.panY = 0;
  } else {
    state.zoom = clamp(state.zoom * (kind === "in" ? 1.25 : 0.8), 1, maxZoom);
  }
  renderCanvas();
}

function onWheel(e) {
  if (!state.viewFrame || state.view !== "plan") {
    return;
  }
  e.preventDefault();
  const rect = els.planSvg.getBoundingClientRect();
  const z = clamp(state.zoom * (e.deltaY < 0 ? 1.12 : 1 / 1.12), 1, maxZoom);
  if (Math.abs(z - state.zoom) < 1e-4 || !rect.width) {
    return;
  }
  const f = state.viewFrame;
  const w0 = f.width / state.zoom, h0 = f.height / state.zoom;
  const x0 = f.centerX + state.panX - w0 / 2, y0 = f.centerY + state.panY - h0 / 2;
  const fx = clamp((e.clientX - rect.left) / rect.width, 0, 1), fy = clamp((e.clientY - rect.top) / rect.height, 0, 1);
  const ax = x0 + fx * w0, ay = y0 + fy * h0;
  const w1 = f.width / z, h1 = f.height / z;
  state.zoom = z;
  state.panX = ax - fx * w1 + w1 / 2 - f.centerX;
  state.panY = ay - fy * h1 + h1 / 2 - f.centerY;
  renderCanvas();
}

function onDoubleClick(e) {
  const t = e.target.closest ? e.target.closest("[data-select-kind]") : null;
  const item = t ? findElement(current(), { kind: t.dataset.selectKind, id: t.dataset.selectId }) : null;
  const b = item && item.bounds;
  const f = state.viewFrame;
  if (!b || !f) {
    zoomBy("fit");
    return;
  }
  state.zoom = clamp(Math.min(f.width / (b.width * 3), f.height / (b.height * 3)), 1, maxZoom);
  state.panX = b.minX + b.width / 2 - f.centerX;
  state.panY = -(b.minY + b.height / 2) - f.centerY;
  renderCanvas();
}

function onKeyDown(e) {
  const tag = (e.target && e.target.tagName || "").toLowerCase();
  if (tag === "input" || tag === "textarea" || tag === "select" || state.view === "model3d") {
    return;
  }
  if (e.code === "Space") {
    state.spaceHeld = true;
    els.canvas.classList.add("space-pan");
    e.preventDefault();
    return;
  }
  if (e.ctrlKey || e.metaKey) {
    const k = e.key.toLowerCase();
    if (k === "z") {
      e.preventDefault();
      if (e.shiftKey) { redo(); } else { undo(); }
    } else if (k === "y") {
      e.preventDefault();
      redo();
    }
    return;
  }
  if (handleEditKey(e)) {
    return;
  }
  const map = { v: () => setTool("select"), d: () => setTool("door"), w: () => setTool("window"), s: () => setTool("split"), "+": () => zoomBy("in"), "=": () => zoomBy("in"), "-": () => zoomBy("out"), 0: () => zoomBy("fit") };
  const fn = map[e.key.toLowerCase()];
  if (fn) {
    e.preventDefault();
    fn();
  } else if (e.key === "Escape") {
    if (state.tool !== "select") {
      setTool("select");
    } else if (state.selection) {
      state.selection = null;
      render();
    }
  }
}

// ---------------------------------------------------------------------------
// 3D viewer (lazy-loaded three.js module)
// ---------------------------------------------------------------------------

let viewerPromise = null;
let viewerApi = null;

function withViewer(fn) {
  if (viewerApi) {
    fn(viewerApi);
    return;
  }
  if (!viewerPromise) {
    viewerPromise = import("./viewer3d.js").then((module) => {
      viewerApi = module.createViewer(els.viewer3d, {
        onPickRoom: (id) => { state.selection = id ? { kind: "room", id: String(id) } : null; renderInspector(); },
        onModeChange: (mode) => {
          els.modelTools.querySelectorAll("[data-camera]").forEach((b) => b.classList.toggle("active", b.dataset.camera === mode));
          els.viewerHint.textContent = mode === "walk" ? "W A S D to move · mouse to look · Esc to stop" : "Drag to orbit · scroll to zoom";
        },
        onStatus: () => {}
      });
      return viewerApi;
    }).catch((error) => {
      viewerPromise = null;
      showToast(`3D viewer failed to load: ${error.message}`, "error");
      return null;
    });
  }
  viewerPromise.then((viewer) => { if (viewer) { fn(viewer); } });
}

// ---------------------------------------------------------------------------
// Export
// ---------------------------------------------------------------------------

function exportAs(kind) {
  const v = current();
  const base = slug(projectName());
  if (kind === "copy-api") {
    copy(JSON.stringify({ input: state.input }, null, 2), "API request copied — POST it to /api/generate");
    return;
  }
  if (kind === "input-json") {
    downloadText(`${base}-brief.json`, JSON.stringify(state.input, null, 2));
    return;
  }
  if (!v) {
    showToast("Generate a plan first.", "warning");
    return;
  }
  if (kind === "plan-json") {
    downloadText(`${base}-option-${state.order.indexOf(v.variantId) + 1}.json`, JSON.stringify({
      kind: "eba-floor-plan",
      schemaVersion: state.output.schemaVersion,
      engine: state.output.metadata.engine,
      projectName: projectName(),
      edited: isEdited(v.variantId),
      site: state.output.site,
      input: state.input,
      variant: v
    }, null, 2));
  } else if (kind === "all-json") {
    downloadText(`${base}-all-options.json`, JSON.stringify({ ...state.output, variants: variants() }, null, 2));
  } else if (kind === "svg") {
    if (state.view !== "plan") {
      setView("plan");
    }
    const copyNode = els.planSvg.cloneNode(true);
    copyNode.setAttribute("xmlns", "http://www.w3.org/2000/svg");
    copyNode.querySelectorAll(".edit-overlay, .wall-hit, .door-hit, .window-hit, .plan-grid, .room-selected-halo-group").forEach((n) => n.remove());
    copyNode.querySelectorAll(".selected-element").forEach((n) => n.classList.remove("selected-element"));
    downloadText(`${base}-option-${state.order.indexOf(v.variantId) + 1}.svg`, new XMLSerializer().serializeToString(copyNode), "image/svg+xml");
  } else if (kind === "glb") {
    const scene = buildModelScene(v, state.input, plateBounds());
    withViewer((viewer) => { viewer.setScene(scene); viewer.exportGlb(); });
  }
}

async function copy(text, message) {
  try {
    await navigator.clipboard.writeText(text);
    showToast(message, "ok");
  } catch (_) {
    downloadText("floor-plan-request.json", text);
  }
}

// ---------------------------------------------------------------------------
// Small helpers
// ---------------------------------------------------------------------------

function setStatus(text, tone) {
  els.statusPill.textContent = text;
  els.statusPill.dataset.tone = tone || "idle";
}

function setBusy(busy, label) {
  state.busy = busy;
  document.body.classList.toggle("is-busy", busy);
  if (busy) {
    setStatus(label || "Working…", "busy");
  }
}

let toastTimer = 0;
function showToast(text, tone) {
  if (!text) {
    return;
  }
  els.toast.textContent = text;
  els.toast.dataset.tone = tone || "ok";
  els.toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { els.toast.hidden = true; }, tone === "ok" ? 2200 : 5000);
}

function projectName() {
  return (state.input && state.input.project && state.input.project.name) || "Floor plan";
}

function slug(text) {
  return String(text || "plan").toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "") || "plan";
}

function read(field, fallback) {
  const v = Number(field && field.value);
  return field && field.value !== "" && Number.isFinite(v) ? v : fallback;
}

function num(v) {
  return Number.isFinite(Number(v)) ? String(Math.round(Number(v) * 100) / 100) : "";
}

function rectPoints(x, y, w, d) {
  return [{ x: round(x), y: round(y) }, { x: round(x + w), y: round(y) }, { x: round(x + w), y: round(y + d) }, { x: round(x), y: round(y + d) }];
}
