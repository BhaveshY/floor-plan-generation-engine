// Direct manipulation on the plan: one pointer pipeline for selecting, panning, dragging walls / doors /
// windows, and the add-door, add-window and split tools. Every change is an engine command (applyEdit),
// which snaps, keeps rooms watertight, re-hosts openings, validates, and rejects edits that break the plan.
"use strict";

let gesture = null;

function bindEditing() {
  els.planSvg.addEventListener("pointerdown", onPointerDown);
  window.addEventListener("pointermove", onPointerMove);
  window.addEventListener("pointerup", onPointerUp);
  window.addEventListener("pointercancel", () => { cancelGesture(); render(); });
  els.planSvg.addEventListener("pointerleave", () => { if (!gesture) { clearHover(); } });
}

/** Plan coordinates (metres, y up) of a pointer event. */
function toModel(event) {
  const m = els.planSvg.getScreenCTM();
  if (!m) {
    return null;
  }
  const p = els.planSvg.createSVGPoint();
  p.x = event.clientX;
  p.y = event.clientY;
  const q = p.matrixTransform(m.inverse());
  return { x: q.x, y: -q.y };
}

const snap = (v, step = 0.05) => Math.round(v / step) * step;

function hitOf(event) {
  const node = event.target.closest ? event.target.closest("[data-select-kind]") : null;
  return node ? { kind: node.dataset.selectKind, id: node.dataset.selectId || "" } : null;
}

function roomAt(variant, p) {
  return (variant.rooms || []).find((r) => p.x > r.bounds.minX && p.x < r.bounds.maxX && p.y > r.bounds.minY && p.y < r.bounds.maxY) || null;
}

// ---------------------------------------------------------------------------
// Pointer pipeline
// ---------------------------------------------------------------------------

function onPointerDown(event) {
  if (state.view !== "plan" || !els.planSvg.getAttribute("viewBox")) {
    return;
  }
  const point = toModel(event);
  const variant = current();
  const hit = hitOf(event);
  // Pan: middle button or Space held. With the select tool, a press on anything that is not a wall,
  // door or window becomes a pan once the pointer moves, and a selection if it does not.
  if (event.button === 1 || state.spaceHeld) {
    startPan(event);
    return;
  }
  if (event.button !== 0 || !variant || !point) {
    return;
  }
  event.preventDefault();
  if (state.busy) {
    return;
  }

  if (state.tool === "door") {
    applyEdit({ op: "add_door", x: point.x, y: point.y }, "Adding door…");
    return;
  }
  if (state.tool === "window") {
    const room = roomAt(variant, point) || (state.selection && state.selection.kind === "room" ? findElement(variant, state.selection) : null);
    if (!room) {
      showToast("Click inside the room that should get the window.", "warning");
      return;
    }
    applyEdit({ op: "add_window", roomId: room.id, x: point.x, y: point.y }, "Adding window…");
    return;
  }
  if (state.tool === "split") {
    const room = roomAt(variant, point);
    if (!room) {
      showToast("Click inside a room to split it.", "warning");
      return;
    }
    const axis = splitAxis(room, event.shiftKey);
    applyEdit({ op: "split_room", roomId: room.id, axis, at: snap(axis === "x" ? point.x : point.y) }, "Splitting room…");
    return;
  }

  // Select tool: walls, doors and windows can be dragged; a click without movement just selects.
  if (!hit || !["wall", "door", "window"].includes(hit.kind)) {
    const room = roomAt(variant, point);
    gesture = { kind: "pan-or-select", hit: hit || (room ? { kind: "room", id: room.id } : null), event, clientX: event.clientX, clientY: event.clientY, moved: false };
    return;
  }
  const item = findElement(variant, hit);
  gesture = { kind: hit ? hit.kind : null, hit, item, start: point, current: point, clientX: event.clientX, clientY: event.clientY, moved: false };
  if (item && hit.kind === "wall") {
    const c = item.centerline;
    gesture.vertical = Math.abs(c.start.x - c.end.x) < 1e-6;
    gesture.at = gesture.vertical ? c.start.x : c.start.y;
    gesture.fixed = item.layerType === "exterior" || item.layerType === "core";
  }
  try { els.planSvg.setPointerCapture(event.pointerId); } catch (_) { /* optional */ }
}

function onPointerMove(event) {
  if (state.panDrag) {
    movePan(event);
    return;
  }
  const point = toModel(event);
  if (!point) {
    return;
  }
  if (!gesture) {
    hover(event, point);
    return;
  }
  if (gesture.kind === "pan-or-select") {
    if (Math.hypot(event.clientX - gesture.clientX, event.clientY - gesture.clientY) > 4) {
      const start = gesture.event;
      gesture = null;
      startPan(start);
      movePan(event);
    }
    return;
  }
  gesture.current = point;
  if (!gesture.moved && Math.hypot(event.clientX - gesture.clientX, event.clientY - gesture.clientY) > 4) {
    gesture.moved = true;
    if (gesture.kind === "wall" && !gesture.fixed) {
      requestWallRange(gesture);
    }
  }
  if (gesture.moved) {
    drawGesture();
  }
}

function onPointerUp() {
  if (state.panDrag) {
    endPan();
    return;
  }
  if (!gesture) {
    return;
  }
  const g = gesture;
  gesture = null;
  removeLayer("fp-gesture");
  showReadout("");
  if (!g.moved) {
    state.selection = g.hit && ["room", "unit", "corridor", "door", "window", "wall", "core"].includes(g.hit.kind) ? g.hit : null;
    if (state.selection) {
      state.tab = "overview";
    }
    render();
    return;
  }
  if (!g.item || !["wall", "door", "window"].includes(g.kind)) {
    render();
    return;
  }
  state.selection = g.hit;
  if (g.kind === "wall") {
    if (g.fixed) {
      showToast("Exterior and core walls are fixed by the site.", "warning");
      render();
      return;
    }
    const to = wallTarget(g);
    if (Math.abs(to - g.at) < 0.025) {
      render();
      return;
    }
    applyEdit({ op: "move_wall", wallId: g.item.id, to }, "Moving wall…");
  } else if (g.kind === "door") {
    applyEdit({ op: "move_door", doorId: g.item.id, x: snap(g.current.x), y: snap(g.current.y) }, "Moving door…");
  } else {
    applyEdit({ op: "move_window", windowId: g.item.id, x: snap(g.current.x), y: snap(g.current.y) }, "Moving window…");
  }
}

function cancelGesture() {
  gesture = null;
  state.panDrag = null;
  removeLayer("fp-gesture");
  clearHover();
}

// ---------------------------------------------------------------------------
// Panning
// ---------------------------------------------------------------------------

function startPan(event) {
  const rect = els.planSvg.getBoundingClientRect();
  const vb = els.planSvg.getAttribute("viewBox").split(/\s+/).map(Number);
  if (event.cancelable) {
    event.preventDefault();
  }
  state.panDrag = { x: event.clientX, y: event.clientY, panX: state.panX, panY: state.panY, sx: vb[2] / rect.width, sy: vb[3] / rect.height, w: vb[2], h: vb[3], moved: false };
  els.canvas.classList.add("is-panning");
}

function movePan(event) {
  const d = state.panDrag;
  const f = state.viewFrame;
  if (!f) {
    return;
  }
  if (Math.abs(event.clientX - d.x) + Math.abs(event.clientY - d.y) > 3) {
    d.moved = true;
  }
  const lx = Math.max((f.width - d.w) / 2, 0), ly = Math.max((f.height - d.h) / 2, 0);
  state.panX = clamp(d.panX - (event.clientX - d.x) * d.sx, -lx, lx);
  state.panY = clamp(d.panY - (event.clientY - d.y) * d.sy, -ly, ly);
  els.planSvg.setAttribute("viewBox", `${formatNumber(f.centerX + state.panX - d.w / 2, 3)} ${formatNumber(f.centerY + state.panY - d.h / 2, 3)} ${formatNumber(d.w, 3)} ${formatNumber(d.h, 3)}`);
}

function endPan() {
  const moved = state.panDrag.moved;
  state.panDrag = null;
  els.canvas.classList.remove("is-panning");
  if (!moved && state.selection) {
    state.selection = null;
  }
  render();
}

// ---------------------------------------------------------------------------
// Wall range, previews and hover
// ---------------------------------------------------------------------------

function requestWallRange(g) {
  api("/api/edit", { input: state.input, variant: current(), command: { op: "wall_range", wallId: g.item.id } })
    .then((result) => {
      if (gesture !== g || !result) {
        return;
      }
      if (result.range) {
        g.range = result.range;
      } else if (!result.accepted) {
        g.fixed = true;
        g.reason = result.message;
      }
      drawGesture();
    })
    .catch(() => {});
}

function wallTarget(g) {
  let to = snap(g.vertical ? g.current.x : g.current.y);
  if (g.range) {
    to = clamp(to, g.range.min, g.range.max);
  }
  return Math.round(to * 1000) / 1000;
}

function layer(id) {
  let g = els.planSvg.querySelector(`#${id}`);
  if (!g) {
    g = svgEl("g", { id, class: "edit-overlay", transform: previewTransform(), "pointer-events": "none" });
    els.planSvg.appendChild(g);
  }
  while (g.firstChild) {
    g.removeChild(g.firstChild);
  }
  return g;
}

function removeLayer(id) {
  const g = els.planSvg.querySelector(`#${id}`);
  if (g) {
    g.remove();
  }
}

function showReadout(text) {
  els.readout.hidden = !text;
  els.readout.textContent = text || "";
}

function drawGesture() {
  const g = gesture;
  if (!g || !g.item) {
    return;
  }
  const out = layer("fp-gesture");
  if (g.kind === "wall") {
    const c = g.item.centerline;
    if (g.fixed) {
      out.appendChild(lineEl(c.start, c.end, "edit-guide edit-guide-blocked"));
      showReadout(g.reason || "Fixed wall");
      return;
    }
    const to = wallTarget(g);
    out.appendChild(lineEl(c.start, c.end, "edit-guide edit-guide-origin"));
    out.appendChild(lineEl(g.vertical ? { x: to, y: c.start.y } : { x: c.start.x, y: to }, g.vertical ? { x: to, y: c.end.y } : { x: c.end.x, y: to }, "edit-guide"));
    const delta = to - g.at;
    const atLimit = g.range && (Math.abs(to - g.range.min) < 1e-6 || Math.abs(to - g.range.max) < 1e-6);
    showReadout(`${delta >= 0 ? "+" : "−"}${formatNumber(Math.abs(delta), 2)} m${atLimit ? " · room minimum reached" : ""}`);
    return;
  }
  const p = { x: snap(g.current.x), y: snap(g.current.y) };
  const span = g.item.span;
  const horizontal = span && Math.abs(span.end.y - span.start.y) < 1e-6;
  const half = (Number(g.item.width) || 0.9) / 2;
  out.appendChild(lineEl(horizontal ? { x: p.x - half, y: p.y } : { x: p.x, y: p.y - half }, horizontal ? { x: p.x + half, y: p.y } : { x: p.x, y: p.y + half }, "edit-ghost-span"));
  out.appendChild(svgEl("circle", { class: "edit-ghost", cx: round(p.x), cy: round(p.y), r: 0.16 }));
  showReadout(`Drop on a wall to place the ${g.kind}`);
}

function hover(event, point) {
  if (state.view !== "plan" || state.busy || state.tool === "select") {
    clearHover();
    return;
  }
  const variant = current();
  if (!variant) {
    return;
  }
  const out = layer("fp-hover");
  if (state.tool === "split") {
    const room = roomAt(variant, point);
    if (!room) {
      showReadout("");
      return;
    }
    const b = room.bounds;
    const axis = splitAxis(room, event.shiftKey);
    const at = clamp(snap(axis === "x" ? point.x : point.y), axis === "x" ? b.minX : b.minY, axis === "x" ? b.maxX : b.maxY);
    out.appendChild(lineEl(axis === "x" ? { x: at, y: b.minY } : { x: b.minX, y: at }, axis === "x" ? { x: at, y: b.maxY } : { x: b.maxX, y: at }, "edit-guide"));
    const first = at - (axis === "x" ? b.minX : b.minY);
    const second = (axis === "x" ? b.maxX : b.maxY) - at;
    showReadout(`${room.name}: ${formatNumber(first, 2)} m | ${formatNumber(second, 2)} m`);
  } else {
    out.appendChild(svgEl("circle", { class: "edit-ghost", cx: round(point.x), cy: round(point.y), r: 0.15 }));
  }
}

function clearHover() {
  removeLayer("fp-hover");
  if (!gesture) {
    showReadout("");
  }
}

function splitAxis(room, turned) {
  // Default: cut across the long side so both halves keep sensible proportions.
  const across = room.bounds.width >= room.bounds.height ? "x" : "y";
  return turned ? (across === "x" ? "y" : "x") : across;
}

// ---------------------------------------------------------------------------
// Selection overlay and keyboard
// ---------------------------------------------------------------------------

function renderSelectionOverlay(group, variant) {
  const item = findElement(variant, state.selection);
  if (!item) {
    return;
  }
  const out = svgEl("g", { class: "edit-overlay", "pointer-events": "none" });
  if (state.selection.kind === "wall") {
    const fixed = item.layerType === "exterior" || item.layerType === "core";
    out.appendChild(lineEl(item.centerline.start, item.centerline.end, `edit-wall-selected${fixed ? " fixed" : ""}`));
  } else if ((state.selection.kind === "door" || state.selection.kind === "window") && item.span) {
    out.appendChild(lineEl(item.span.start, item.span.end, "edit-opening-selected"));
  } else if (state.selection.kind === "unit" && item.polygon) {
    out.appendChild(polygonEl(item.polygon.points, "room-selected-halo"));
  }
  group.appendChild(out);
}

function handleEditKey(event) {
  const sel = state.selection;
  if (event.key === "Escape" && (gesture || state.panDrag)) {
    cancelGesture();
    render();
    return true;
  }
  if (!sel || state.view !== "plan") {
    return false;
  }
  if ((event.key === "Delete" || event.key === "Backspace") && (sel.kind === "door" || sel.kind === "window")) {
    event.preventDefault();
    applyEdit(sel.kind === "door" ? { op: "remove_door", doorId: sel.id } : { op: "remove_window", windowId: sel.id });
    return true;
  }
  const dir = { ArrowLeft: -1, ArrowDown: -1, ArrowRight: 1, ArrowUp: 1 }[event.key];
  if (sel.kind === "wall" && dir !== undefined) {
    const wall = findElement(current(), sel);
    const vertical = wall && Math.abs(wall.centerline.start.x - wall.centerline.end.x) < 1e-6;
    const sideways = event.key === "ArrowLeft" || event.key === "ArrowRight";
    if (wall && vertical === sideways) {
      event.preventDefault();
      applyEdit(wallNudge(wall, dir * (event.shiftKey ? 0.5 : 0.1)));
      return true;
    }
  }
  return false;
}
