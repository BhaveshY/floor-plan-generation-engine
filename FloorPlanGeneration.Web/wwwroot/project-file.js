"use strict";

// Portable studio projects store design intent and deliberate edits. Server
// reports, generated alternatives and derived topology are always rebuilt.
const projectSchema = "floor-plan-project-1.0";

function geometryBasis(variant) {
  return JSON.stringify([
    variant.units.map((unit) => [unit.id, unit.polygon.points]),
    variant.rooms.map((room) => [room.id, room.roomType, room.polygon.points]),
    variant.corridors.map((corridor) => [corridor.id, corridor.polygon.points]),
    variant.walls.map((wall) => [wall.id, wall.centerline, wall.thickness]),
    variant.doorsOpenings.map((door) => [door.id, door.location, door.width, door.hostWall])
  ]);
}

// Asking for more or fewer alternatives can leave the edited option intact.
// Carry its checks forward only when both the design input and the actual
// generated geometry match. A variant number alone is never sufficient.
function reconcileEdits(input, signature, choices) {
  if (!hasGeometryOverrides() || state.editsSignature === signature) { return; }
  const previous = state.lastPreviewResponse?.output?.variants || [];
  let matches = false;
  try {
    const saved = JSON.parse(state.editsSignature);
    saved.generationSettings.variantCount = input.generationSettings.variantCount;
    matches = JSON.stringify(saved) === signature;
  } catch { /* Missing or obsolete draft. */ }
  for (const id of Object.keys(state.geometryEdits)) {
    const old = previous.find(v => v.variantId === id);
    const next = choices.find(v => v.variantId === id);
    if (matches && old && next?.validation?.passed && geometryBasis(old) === geometryBasis(next)) { continue; }
    delete state.geometryEdits[id];
    delete state.editValidations[id];
  }
  state.editsSignature = signature;
  if (hasGeometryOverridesFor(state.selectedVariantId)) { state.draftSelection = state.selectedVariantId; }
}

// Switching scales should not discard a checked, edited apartment. Only the
// active draft is persisted across reloads. Other modes stay in this tab.
const layoutDrafts = new Map();

function currentStudioProject() {
  const output = state.lastPreviewResponse?.output;
  if (state.busy || state.previewStale || state.inputDirty || !output?.variants.length) { return null; }
  const changes = output.variants.filter((v) => hasGeometryOverridesFor(v.variantId)).map((v) => ({
    variantId: v.variantId,
    basis: geometryBasis(v),
    edits: state.geometryEdits[v.variantId]
  }));
  return {
    schemaVersion: projectSchema,
    input: state.input,
    brief: state.appliedBrief,
    selectedVariantId: state.selectedVariantId,
    editsVersion: geometryEditsVersion,
    changes
  };
}

function saveStudioProject() {
  const file = currentStudioProject();
  if (!file) { return; }
  const id = String(state.input.project?.id || "").replace(/[^a-zA-Z0-9_-]/g, "-").slice(0, 60);
  const name = (id || "floor-plan") + ".plan.json";
  const text = JSON.stringify(file, null, 2);
  if (new Blob([text]).size > 4 * 1024 * 1024) {
    setStatus("The project exceeds the 4 MB size limit. Save the input separately.");
    return;
  }
  downloadText(name, text);
  setStatus("Saved " + name);
}

function checkedProjectChanges(project, options) {
  const changes = {};
  if (!Array.isArray(project.changes) || project.editsVersion !== geometryEditsVersion) {
    throw new Error("This project uses an incompatible edit format.");
  }
  const point = (p) => Boolean(p && Number.isFinite(p.x) && Number.isFinite(p.y) && Math.abs(p.x) < 1e6 && Math.abs(p.y) < 1e6);
  for (const change of project.changes) {
    const plan = options.find((v) => v.variantId === change.variantId);
    if (!plan || geometryBasis(plan) !== JSON.stringify(JSON.parse(change.basis)) || Object.hasOwn(changes, plan.variantId)) {
      throw new Error("A saved edit belongs to a different layout. Open it with the original generator version.");
    }
    const source = { room: plan.rooms, unit: plan.units, corridor: plan.corridors, wall: plan.walls, door: plan.doorsOpenings };
    const accepted = {};
    for (const [kind, edits] of Object.entries(change.edits)) {
      if (!Object.hasOwn(source, kind)) { throw new Error("Unknown edit type."); }
      accepted[kind] = {};
      for (const [id, value] of Object.entries(edits)) {
        const original = source[kind].find((item) => item.id === id);
        if (!original || Object.hasOwn(Object.prototype, id)) { throw new Error("Unknown edited element."); }
        const valid = kind === "wall" ? point(value.start) && point(value.end) : kind === "door" ? point(value)
          : Array.isArray(value) && value.length === original.polygon.points.length && value.every(point) &&
            value[0].x === value.at(-1).x && value[0].y === value.at(-1).y;
        if (!valid) { throw new Error("An edit has invalid coordinates or an open boundary."); }
        accepted[kind][id] = value;
      }
    }
    changes[plan.variantId] = accepted;
  }
  return changes;
}

async function recoverStudioProject() {
  const button = document.getElementById("recoverProjectBtn");
  if (state.busy || !state.recovery) { return; }
  button.disabled = true;
  try { await openStudioProject(state.recovery); }
  catch (error) { reportBriefProblem(error.message); }
  finally { button.disabled = false; }
}

async function openStudioProject(project) {
  if (!project?.input?.floorplate?.outer?.points || !project.selectedVariantId) { throw new Error("Missing project geometry or selection."); }
  const input = ensureInputShape(clone(project.input));
  const revision = state.inputRevision;
  const response = await fetchJson("/api/generate", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ input, allowDrawingOnly: true })
  });
  const choices = response.output?.variants || [];
  const selected = choices.find((v) => v.variantId === project.selectedVariantId);
  if (!selected?.validation?.passed) { throw new Error("The saved alternative could not be regenerated safely."); }
  const changes = checkedProjectChanges(project, choices);
  if (revision !== state.inputRevision) { throw new Error("The current plan changed while opening the file."); }
  setInput(input);
  state.brief = typeof project.brief === "string" ? project.brief : "";
  els.projectName.value = state.brief;
  state.appliedBrief = state.brief;
  state.response = state.lastPreviewResponse = response;
  state.selectedVariantId = selected.variantId;
  state.geometryEdits = changes;
  state.lastRunInputSignature = JSON.stringify(state.input);
  state.editsSignature = state.lastRunInputSignature;
  state.zoom = 1;
  state.panX = state.panY = 0;
  renderPromptUnderstood(null, "");
  reportBriefProblem("");
  saveDraft();
  renderAll();
  if (hasGeometryOverridesFor(selected.variantId)) { await validateEffectiveVariant(selected); }
  else { setStatus("Opened project · " + selected.variantId); }
}
