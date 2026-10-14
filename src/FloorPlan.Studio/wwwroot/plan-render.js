// Plan rendering: 2D construction-document plan, furniture, axon, 3D model scene, circulation
// and logic overlays, plus small SVG/format helpers. Shared globals: state, els.
"use strict";

function renderSvgDefs() {
  const defs = svgEl("defs");
  // 45-degree poché hatch tiled in real model metres so it scales with the plan.
  // Heavy tile (denser) for demising/structure, light tile for partitions.
  defs.appendChild(buildHatchPattern("wallPocheHeavy", 0.05, 0.026));
  defs.appendChild(buildHatchPattern("wallPocheLight", 0.058, 0.018));
  // Arrowhead for circulation flow lines, sized off the stroke so it stays
  // proportionate at every zoom level.
  const arrow = svgEl("marker", {
    id: "circ-arrow",
    viewBox: "0 0 10 10",
    refX: "8",
    refY: "5",
    markerWidth: "4.2",
    markerHeight: "4.2",
    markerUnits: "strokeWidth",
    orient: "auto-start-reverse"
  });
  arrow.appendChild(svgEl("path", { d: "M 0 1 L 8 5 L 0 9 z", class: "circ-arrow-head" }));
  defs.appendChild(arrow);
  // Wet-room flooring: a quiet 45 cm tile grid in real metres, the material
  // hint a drawn plan gives bathrooms and kitchens.
  const tile = svgEl("pattern", {
    id: "wetTile",
    patternUnits: "userSpaceOnUse",
    width: "0.45",
    height: "0.45"
  });
  tile.appendChild(svgEl("path", { d: "M 0.45 0 L 0 0 L 0 0.45", class: "wet-tile-line" }));
  defs.appendChild(tile);
  els.planSvg.appendChild(defs);
}

function buildHatchPattern(id, gap, weight) {
  const pattern = svgEl("pattern", {
    id,
    patternUnits: "userSpaceOnUse",
    width: formatNumber(gap, 3),
    height: formatNumber(gap, 3),
    patternTransform: "rotate(45)"
  });
  pattern.appendChild(svgEl("line", {
    x1: 0,
    y1: 0,
    x2: 0,
    y2: formatNumber(gap, 3),
    stroke: "#1b2026",
    "stroke-width": formatNumber(weight, 3)
  }));
  return pattern;
}

function renderDimensionGuides(bounds, units = "m") {
  if (!bounds || bounds.width <= 0 || bounds.height <= 0) {
    return;
  }

  const maxDim = Math.max(bounds.width, bounds.height);
  const offset = Math.max(maxDim * 0.075, 1.6);
  const labelGap = Math.max(maxDim * 0.024, 0.58);
  const tick = Math.max(maxDim * 0.012, 0.28);
  // Dimension lettering scales with the plan so a 12 m cottage doesn't get
  // billboard-sized text while a 60 m slab keeps legible labels.
  const font = clamp(maxDim * 0.016, 0.3, 0.78);
  // Witness (extension) lines start with a small gap off the object and run just
  // past the dimension line, with 45-degree oblique tick slashes at each station —
  // the architectural convention (NKBA) instead of perpendicular crossbars.
  const witnessGap = Math.max(maxDim * 0.009, 0.16);
  const over = tick * 0.6;
  const centerX = bounds.minX + bounds.width / 2;
  const centerY = bounds.minY + bounds.height / 2;
  const group = svgEl("g", { class: "dimension-guides", "aria-hidden": "true" });

  const topY = bounds.maxY + offset;
  appendDimensionLine(group, bounds.minX, bounds.maxY + witnessGap, bounds.minX, topY + over, "dimension-witness");
  appendDimensionLine(group, bounds.maxX, bounds.maxY + witnessGap, bounds.maxX, topY + over, "dimension-witness");
  appendDimensionLine(group, bounds.minX, topY, bounds.maxX, topY);
  appendObliqueTick(group, bounds.minX, topY, tick);
  appendObliqueTick(group, bounds.maxX, topY, tick);
  appendDimensionText(group, `${formatNumber(bounds.width, 1)} ${units || "m"}`, centerX, topY + labelGap, "horizontal", font);

  const bottomY = bounds.minY - offset;
  appendDimensionLine(group, bounds.minX, bounds.minY - witnessGap, bounds.minX, bottomY - over, "dimension-witness");
  appendDimensionLine(group, bounds.maxX, bounds.minY - witnessGap, bounds.maxX, bottomY - over, "dimension-witness");
  appendDimensionLine(group, bounds.minX, bottomY, bounds.maxX, bottomY);
  appendObliqueTick(group, bounds.minX, bottomY, tick);
  appendObliqueTick(group, bounds.maxX, bottomY, tick);

  const rightX = bounds.maxX + offset;
  appendDimensionLine(group, bounds.maxX + witnessGap, bounds.minY, rightX + over, bounds.minY, "dimension-witness");
  appendDimensionLine(group, bounds.maxX + witnessGap, bounds.maxY, rightX + over, bounds.maxY, "dimension-witness");
  appendDimensionLine(group, rightX, bounds.minY, rightX, bounds.maxY);
  appendObliqueTick(group, rightX, bounds.minY, tick);
  appendObliqueTick(group, rightX, bounds.maxY, tick);
  appendDimensionText(group, `${formatNumber(bounds.height, 1)} ${units || "m"}`, rightX + labelGap, centerY, "vertical", font);

  const leftX = bounds.minX - offset;
  appendDimensionLine(group, bounds.minX - witnessGap, bounds.minY, leftX - over, bounds.minY, "dimension-witness");
  appendDimensionLine(group, bounds.minX - witnessGap, bounds.maxY, leftX - over, bounds.maxY, "dimension-witness");
  appendDimensionLine(group, leftX, bounds.minY, leftX, bounds.maxY);
  appendObliqueTick(group, leftX, bounds.minY, tick);
  appendObliqueTick(group, leftX, bounds.maxY, tick);
  renderScaleBar(group, bounds, units || "m", offset);

  els.planSvg.appendChild(group);
}

function appendDimensionLine(group, x1, y1, x2, y2, className = "dimension-line") {
  group.appendChild(svgEl("line", {
    class: className,
    x1: round(x1),
    y1: round(-y1),
    x2: round(x2),
    y2: round(-y2)
  }));
}

function appendObliqueTick(group, x, y, size) {
  // 45-degree slash centred on the witness station (architectural dimension tick).
  const half = size * 0.7;
  group.appendChild(svgEl("line", {
    class: "dimension-tick",
    x1: round(x - half),
    y1: round(-(y - half)),
    x2: round(x + half),
    y2: round(-(y + half))
  }));
}

function appendDimensionText(group, label, x, y, orientation = "horizontal", fontSize = 0.68) {
  const renderedY = round(-y);
  const text = svgEl("text", {
    class: `dimension-label dimension-label-${orientation}`,
    x: round(x),
    y: renderedY,
    "text-anchor": "middle",
    "font-size": formatNumber(fontSize, 2)
  });
  if (orientation === "vertical") {
    text.setAttribute("transform", `rotate(-90 ${round(x)} ${renderedY})`);
  }
  text.textContent = label;
  group.appendChild(text);
}

function renderScaleBar(group, bounds, units = "m", offset = 1.6) {
  const length = niceScaleBarLength(bounds.width * 0.18);
  if (!Number.isFinite(length) || length <= 0) {
    return;
  }

  const inset = Math.max(offset * 0.35, 0.8);
  const x1 = bounds.maxX - inset - length;
  const x2 = bounds.maxX - inset;
  const y = bounds.minY - Math.max(offset * 0.5, 1.05);
  const tick = Math.max(Math.max(bounds.width, bounds.height) * 0.008, 0.2);
  const scaleGroup = svgEl("g", { class: "scale-bar", "aria-hidden": "true" });

  const font = clamp(Math.max(bounds.width, bounds.height) * 0.016, 0.3, 0.72);
  appendScaleBarLine(scaleGroup, x1, y, x2, y, "scale-bar-line");
  appendScaleBarLine(scaleGroup, x1, y - tick, x1, y + tick, "scale-bar-tick");
  appendScaleBarLine(scaleGroup, x2, y - tick, x2, y + tick, "scale-bar-tick");
  appendScaleBarText(scaleGroup, "0", x1, y - tick * 1.7, "start", font);
  appendScaleBarText(scaleGroup, `${formatNumber(length, length >= 10 ? 0 : 1)} ${units || "m"}`, x2, y - tick * 1.7, "end", font);
  group.appendChild(scaleGroup);
}

function niceScaleBarLength(target) {
  if (!Number.isFinite(target) || target <= 0) {
    return 1;
  }

  const power = Math.pow(10, Math.floor(Math.log10(target)));
  const normalized = target / power;
  const factor = normalized >= 5 ? 5 : normalized >= 2 ? 2 : 1;
  return factor * power;
}

function appendScaleBarLine(group, x1, y1, x2, y2, className) {
  group.appendChild(svgEl("line", {
    class: className,
    x1: round(x1),
    y1: round(-y1),
    x2: round(x2),
    y2: round(-y2)
  }));
}

function appendScaleBarText(group, label, x, y, anchor, fontSize = 0.72) {
  const text = svgEl("text", {
    class: "scale-bar-label",
    x: round(x),
    y: round(-y),
    "text-anchor": anchor,
    "font-size": formatNumber(fontSize, 2)
  });
  text.textContent = label;
  group.appendChild(text);
}

function renderNorthArrow(bounds) {
  if (!bounds || bounds.width <= 0 || bounds.height <= 0) {
    return;
  }

  const maxDim = Math.max(bounds.width, bounds.height);
  const size = clamp(maxDim * 0.03, 0.85, 1.7);
  const offset = Math.max(maxDim * 0.075, 1.6);
  const cx = bounds.maxX + offset * 0.58;
  const baseY = bounds.maxY + offset * 0.18;
  const group = svgEl("g", { class: "north-arrow", "aria-hidden": "true" });
  group.appendChild(polygonEl([
    { x: cx, y: -(baseY + size) },
    { x: cx - size * 0.32, y: -baseY },
    { x: cx, y: -(baseY + size * 0.3) },
    { x: cx + size * 0.32, y: -baseY }
  ], "north-arrow-needle"));
  const label = svgEl("text", {
    class: "north-arrow-label",
    x: round(cx),
    y: round(-(baseY + size + size * 0.52)),
    "text-anchor": "middle",
    "font-size": formatNumber(size * 0.6, 2)
  });
  label.textContent = "N";
  group.appendChild(label);
  els.planSvg.appendChild(group);
}

function renderInputAccessMarkers(group, input, bounds) {
  const entries = input && input.access && Array.isArray(input.access.entryPoints)
    ? input.access.entryPoints
    : [];
  if (entries.length === 0 || !bounds) {
    return;
  }

  const markerGroup = svgEl("g", { class: "entry-markers", "aria-hidden": "true" });
  entries.slice(0, 4).forEach((point) => {
    if (!Number.isFinite(Number(point.x)) || !Number.isFinite(Number(point.y))) {
      return;
    }
    markerGroup.appendChild(polygonEl(entryMarkerPoints(point, bounds), "entry-marker"));
  });
  if (markerGroup.childElementCount > 0) {
    group.appendChild(markerGroup);
  }
}

function entryMarkerPoints(point, bounds) {
  const x = Number(point.x);
  const y = Number(point.y);
  const size = clamp(Math.max(bounds.width, bounds.height) * 0.018, 0.42, 0.9);
  const side = closestPointSide({ x, y }, bounds);
  if (side === "top") {
    return [
      { x, y: y - size * 0.12 },
      { x: x - size * 0.42, y: y + size },
      { x: x + size * 0.42, y: y + size }
    ];
  }
  if (side === "left") {
    return [
      { x: x + size * 0.12, y },
      { x: x - size, y: y - size * 0.42 },
      { x: x - size, y: y + size * 0.42 }
    ];
  }
  if (side === "right") {
    return [
      { x: x - size * 0.12, y },
      { x: x + size, y: y - size * 0.42 },
      { x: x + size, y: y + size * 0.42 }
    ];
  }
  return [
    { x, y: y + size * 0.12 },
    { x: x - size * 0.42, y: y - size },
    { x: x + size * 0.42, y: y - size }
  ];
}

function closestPointSide(point, bounds) {
  const candidates = [
    ["left", Math.abs(point.x - bounds.minX)],
    ["right", Math.abs(point.x - bounds.maxX)],
    ["bottom", Math.abs(point.y - bounds.minY)],
    ["top", Math.abs(point.y - bounds.maxY)]
  ].filter(([, distance]) => Number.isFinite(distance));
  candidates.sort((a, b) => a[1] - b[1]);
  return candidates.length ? candidates[0][0] : "bottom";
}

function previewViewBox(bounds, zoom) {
  const maxDim = Math.max(bounds.width, bounds.height);
  // Reserve a margin big enough for the dimension strings + scale bar drawn by
  // renderDimensionGuides so they live inside the viewBox instead of being
  // clipped off into the letterbox gutters.
  const offset = Math.max(maxDim * 0.075, 1.6);
  const labelGap = Math.max(maxDim * 0.024, 0.58);
  const margin = offset + labelGap + 0.85;
  // SVG space is Y-flipped by the group transform, so the plan spans
  // [-maxY, -minY]; pad symmetrically around that.
  let minX = bounds.minX - margin;
  let minY = -bounds.maxY - margin;
  let width = bounds.width + margin * 2;
  let height = bounds.height + margin * 2;

  // Expand the short axis so the viewBox aspect matches the canvas element.
  // With preserveAspectRatio "meet" the drawing then fills the frame edge to
  // edge and stays centred, removing the dead band above and below the plan.
  const frameAspect = previewFrameAspect();
  const contentAspect = height > 0 ? width / height : frameAspect;
  if (frameAspect > 0 && contentAspect > frameAspect) {
    const target = width / frameAspect;
    minY -= (target - height) / 2;
    height = target;
  } else if (frameAspect > 0) {
    const target = height * frameAspect;
    minX -= (target - width) / 2;
    width = target;
  }

  const safeZoom = clamp(Number(zoom) || 1, 1, maxZoom);
  const fullCenterX = minX + width / 2;
  const fullCenterY = minY + height / 2;
  // Record the fit-frame (zoom = 1) so pan/wheel handlers can map screen points
  // to model space and convert a desired centre back into a pan offset.
  state.viewFrame = { centerX: fullCenterX, centerY: fullCenterY, width, height };
  const viewWidth = width / safeZoom;
  const viewHeight = height / safeZoom;
  // Pan is stored relative to the fit centre; clamp it so the plan can never be
  // dragged entirely out of view (limit shrinks to zero as zoom returns to 1).
  const panLimitX = Math.max((width - viewWidth) / 2, 0);
  const panLimitY = Math.max((height - viewHeight) / 2, 0);
  const panX = clamp(Number(state.panX) || 0, -panLimitX, panLimitX);
  const panY = clamp(Number(state.panY) || 0, -panLimitY, panLimitY);
  state.panX = panX;
  state.panY = panY;
  const centerX = fullCenterX + panX;
  const centerY = fullCenterY + panY;
  return [centerX - viewWidth / 2, centerY - viewHeight / 2, viewWidth, viewHeight]
    .map((value) => formatNumber(value, 3))
    .join(" ");
}

function previewFrameAspect() {
  const el = els.planSvg;
  const width = el ? el.clientWidth : 0;
  const height = el ? el.clientHeight : 0;
  if (width > 0 && height > 0) {
    return width / height;
  }
  return 1.6;
}

function renderPlanGrid(group, bounds) {
  if (!state.layers.grid || !bounds) {
    return;
  }
  const layer = svgEl("g", { class: "plan-grid" });
  const startX = Math.floor(bounds.minX), endX = Math.ceil(bounds.maxX);
  const startY = Math.floor(bounds.minY), endY = Math.ceil(bounds.maxY);
  for (let x = startX; x <= endX; x += 1) {
    layer.appendChild(lineEl({ x, y: bounds.minY }, { x, y: bounds.maxY }, x % 5 === 0 ? "grid-line grid-line-major" : "grid-line"));
  }
  for (let y = startY; y <= endY; y += 1) {
    layer.appendChild(lineEl({ x: bounds.minX, y }, { x: bounds.maxX, y }, y % 5 === 0 ? "grid-line grid-line-major" : "grid-line"));
  }
  group.appendChild(layer);
}

// ---------------------------------------------------------------------------
// 3D AXON — a real plan-oblique axonometric built from the model: the plan is
// rotated 45° with foreshortened depth, verticals rise true, walls and the
// core are extruded volumes whose faces are painter-sorted back to front.
// Pure SVG polygons — deterministic, zoomable, and export-safe (no filters).
// ---------------------------------------------------------------------------
const axonSettings = {
  angle: Math.PI / 4,
  depthScale: 0.62,
  wallHeight: 2.7,
  partitionHeight: 2.35,
  coreHeight: 3.3,
  slabDepth: 0.35
};

// Door and window openings to carve out of each wall volume, keyed by wall id.
// Doors come straight from the model (hostWall); window spans reuse the exact
// 2D glazing geometry and attach to the facade wall they sit on.
const axonOpenings = {
  doorHead: 2.08,
  sillTop: 0.95,
  glassTop: 2.25
};

// Openings carved out of each wall volume, keyed by wall id: doors and windows
// both come straight from the model (hostWall + span).
function axonWallCuts(variant) {
  const cuts = new Map();
  const add = (wallId, cut) => {
    if (!wallId) {
      return;
    }
    if (!cuts.has(wallId)) {
      cuts.set(wallId, []);
    }
    cuts.get(wallId).push(cut);
  };
  const spanRange = (span) => {
    const horizontal = Math.abs(span.end.y - span.start.y) < 1e-6;
    return horizontal
      ? { lo: Math.min(span.start.x, span.end.x), hi: Math.max(span.start.x, span.end.x) }
      : { lo: Math.min(span.start.y, span.end.y), hi: Math.max(span.start.y, span.end.y) };
  };
  (variant.doorsOpenings || []).forEach((door) => {
    if (door && door.span && door.kind !== "opening") {
      add(String(door.hostWall || ""), { ...spanRange(door.span), kind: "door" });
    }
  });
  (variant.windows || []).forEach((window) => {
    if (window && window.span) {
      add(String(window.hostWall || ""), { ...spanRange(window.span), kind: "window" });
    }
  });
  return cuts;
}

// Shared by the SVG axon and the 3D model: openings clamped into the wall,
// doors winning where a window overlaps one, ordered along the wall axis.
// One implementation so the two views can never disagree about an opening.
function wallCutIntervals(cuts, axisLo, axisHi) {
  const doors = (cuts || []).filter((cut) => cut.kind === "door");
  return (cuts || [])
    .map((cut) => ({ ...cut, lo: Math.max(cut.lo, axisLo + 0.02), hi: Math.min(cut.hi, axisHi - 0.02) }))
    .filter((cut) => cut.hi - cut.lo > 0.2)
    .filter((cut) => cut.kind === "door"
      || !doors.some((door) => intervalOverlap(cut.lo, cut.hi, door.lo, door.hi) > 0.01))
    .sort((a, b) => a.lo - b.lo);
}

// Model-space volume decomposition of one wall: solid runs between openings,
// a lintel above each door gap, and sill + glass + header stacks at windows —
// the same bands the axon extrudes, emitted as data boxes for the viewer.
function wallVolumeParts(wall, cuts) {
  const thickness = Math.max(Number(wall.thickness) || 0.1, 0.06);
  const footprint = wallFootprint(wall, thickness);
  if (!footprint) {
    return [];
  }
  const partition = String(wall.layerType || "") === "interior";
  const height = partition ? axonSettings.partitionHeight : axonSettings.wallHeight;
  const wallKind = partition ? "wall-partition" : "wall";
  const frame = boundsOfPoints(footprint);
  const horizontal = frame.width >= frame.height;
  const axisLo = horizontal ? frame.minX : frame.minY;
  const axisHi = horizontal ? frame.maxX : frame.maxY;
  const crossLo = horizontal ? frame.minY : frame.minX;
  const crossHi = horizontal ? frame.maxY : frame.maxX;

  const parts = [];
  const emit = (lo, hi, z0, z1, kind) => {
    if (hi - lo <= 0.04 || z1 - z0 <= 0.01) {
      return;
    }
    parts.push(horizontal
      ? { x0: lo, y0: crossLo, x1: hi, y1: crossHi, z0, z1, kind }
      : { x0: crossLo, y0: lo, x1: crossHi, y1: hi, z0, z1, kind });
  };

  let cursor = axisLo;
  wallCutIntervals(cuts, axisLo, axisHi).forEach((cut) => {
    const lo = Math.max(cut.lo, cursor);
    const hi = Math.max(cut.hi, lo);
    if (lo - cursor > 0.04) {
      emit(cursor, lo, 0, height, wallKind);
    }
    if (cut.kind === "door") {
      emit(lo, hi, axonOpenings.doorHead, height, wallKind);
    } else {
      emit(lo, hi, 0, axonOpenings.sillTop, wallKind);
      emit(lo, hi, axonOpenings.sillTop, axonOpenings.glassTop, "glass");
      emit(lo, hi, axonOpenings.glassTop, height, wallKind);
    }
    cursor = Math.max(cursor, hi);
  });
  if (axisHi - cursor > 0.04) {
    emit(cursor, axisHi, 0, height, wallKind);
  }
  return parts;
}

function ringPoints(points) {
  const ring = (points || []).map((p) => ({ x: Number(p.x), y: Number(p.y) }));
  if (ring.length > 1) {
    const first = ring[0];
    const last = ring[ring.length - 1];
    if (Math.abs(first.x - last.x) < 1e-9 && Math.abs(first.y - last.y) < 1e-9) {
      ring.pop();
    }
  }
  return ring;
}

// White-model furniture: a few honest volumes at real heights so rooms read
// at eye level during the walkthrough — never decoration the plan doesn't claim.
function modelFurnitureFor(room) {
  const bounds = roomVisualBounds(room);
  if (!bounds) {
    return [];
  }
  const inner = insetBounds(bounds, 0.24);
  if (inner.width < 1.15 || inner.height < 1.15) {
    return [];
  }
  const type = roomCategoryClass(room);
  const boxes = [];
  const push = (x0, y0, x1, y1, z1) => {
    const cx0 = Math.max(inner.minX, Math.min(x0, x1));
    const cy0 = Math.max(inner.minY, Math.min(y0, y1));
    const cx1 = Math.min(inner.maxX, Math.max(x0, x1));
    const cy1 = Math.min(inner.maxY, Math.max(y0, y1));
    if (cx1 - cx0 > 0.18 && cy1 - cy0 > 0.18) {
      boxes.push({ x0: cx0, y0: cy0, x1: cx1, y1: cy1, z0: 0.06, z1, kind: "furniture" });
    }
  };
  const cx = inner.minX + inner.width / 2;
  if (type === "room-bedroom") {
    const width = Math.min(1.7, inner.width * 0.55);
    push(cx - width / 2, inner.minY, cx + width / 2, inner.minY + Math.min(2.05, inner.height * 0.6), 0.52);
    push(cx - width / 2 - 0.55, inner.minY, cx - width / 2 - 0.12, inner.minY + 0.45, 0.5);
    push(cx + width / 2 + 0.12, inner.minY, cx + width / 2 + 0.55, inner.minY + 0.45, 0.5);
  } else if (type === "room-living") {
    const width = Math.min(2.3, inner.width * 0.62);
    push(cx - width / 2, inner.maxY - 0.92, cx + width / 2, inner.maxY, 0.74);
    push(cx - 0.55, inner.maxY - 2.05, cx + 0.55, inner.maxY - 1.45, 0.38);
    push(cx - Math.min(0.9, width / 2), inner.minY, cx + Math.min(0.9, width / 2), inner.minY + 0.42, 0.5);
  } else if (type === "room-kitchen") {
    if (inner.width >= inner.height) {
      push(inner.minX, inner.minY, inner.maxX, inner.minY + 0.62, 0.92);
    } else {
      push(inner.minX, inner.minY, inner.minX + 0.62, inner.maxY, 0.92);
    }
  } else if (type === "room-bathroom") {
    push(inner.minX, inner.minY, inner.minX + Math.min(1.05, inner.width * 0.5), inner.minY + 0.52, 0.86);
    push(inner.maxX - 0.42, inner.minY, inner.maxX, inner.minY + 0.66, 0.42);
  } else if (type === "room-service") {
    push(inner.minX, inner.minY, inner.minX + 0.5, inner.maxY, 1.9);
  }
  return boxes;
}

function buildModelScene(variant, input, bounds) {
  const sceneData = {
    name: variant && variant.variantId ? String(variant.variantId) : "floor-plan",
    bounds: { minX: bounds.minX, minY: bounds.minY, width: bounds.width, height: bounds.height },
    slabDepth: axonSettings.slabDepth,
    boxes: [],
    prisms: [],
    floors: [],
    labels: [],
    selectedRoomId: state.selection && state.selection.kind === "room" ? String(state.selection.id) : ""
  };

  const plate = input && input.floorplate && input.floorplate.outer ? input.floorplate.outer.points : null;
  if (plate) {
    sceneData.prisms.push({ points: ringPoints(plate), z0: -axonSettings.slabDepth, z1: 0, kind: "slab" });
  }
  ((input && input.fixedElements) || []).forEach((fixed) => {
    if (fixed.polygon && fixed.polygon.points) {
      sceneData.prisms.push({ points: ringPoints(fixed.polygon.points), z0: 0, z1: axonSettings.coreHeight, kind: "core" });
    }
  });

  if (variant) {
    (variant.rooms || []).forEach((room) => {
      sceneData.floors.push({
        points: ringPoints(room.polygon.points),
        kind: roomCategoryClass(room).replace("room-", "floor-"),
        roomId: String(room.id || ""),
        name: planRoomLabelName(room)
      });
      modelFurnitureFor(room).forEach((box) => sceneData.boxes.push(box));
      const roomBounds = roomVisualBounds(room);
      if (roomBounds && Math.min(roomBounds.width, roomBounds.height) >= 1.6) {
        sceneData.labels.push({
          x: roomBounds.minX + roomBounds.width / 2,
          y: roomBounds.minY + roomBounds.height / 2,
          z: 1.55,
          text: compactRoomLabel(room)
        });
      }
    });
    (variant.corridors || []).forEach((corridor) => {
      sceneData.floors.push({ points: ringPoints(corridor.polygon.points), kind: "floor-corridor", roomId: "", name: "" });
    });
    const cutsByWall = axonWallCuts(variant);
    (variant.walls || []).forEach((wall) => {
      wallVolumeParts(wall, cutsByWall.get(String(wall.id || ""))).forEach((box) => sceneData.boxes.push(box));
    });
  }
  return sceneData;
}

// ---------------------------------------------------------------------------
// CIRCULATION — a movement diagram derived from the model's door network:
// every door connects two spaces, so the flow lines run space → door → space.
// Buildings read as a corridor spine with arrowed travel directions and unit
// spurs; dwellings read as the entry arrow plus the room-to-room door graph.
// ---------------------------------------------------------------------------
function nearestPointOnSegment(point, start, end) {
  const dx = end.x - start.x;
  const dy = end.y - start.y;
  const lengthSq = dx * dx + dy * dy;
  if (lengthSq < 1e-12) {
    return { x: start.x, y: start.y };
  }
  const t = clamp(((point.x - start.x) * dx + (point.y - start.y) * dy) / lengthSq, 0, 1);
  return { x: start.x + dx * t, y: start.y + dy * t };
}

function circulationAnchor(spaceId, door, spaces) {
  const space = spaces.get(String(spaceId || ""));
  if (!space) {
    return null;
  }
  if (space.kind === "corridor" && space.centerline) {
    return nearestPointOnSegment(door.location, space.centerline.start, space.centerline.end);
  }
  return space.center;
}

function circulationFlowPath(group, points, className) {
  const attr = points
    .filter(Boolean)
    .map((p) => `${formatNumber(p.x, 3)},${formatNumber(p.y, 3)}`)
    .join(" ");
  group.appendChild(svgEl("polyline", {
    class: className,
    points: attr,
    "marker-end": "url(#circ-arrow)"
  }));
}

function renderCirculationOverlay(group, variant, bounds) {
  const overlay = svgEl("g", { class: "circulation-overlay", "aria-hidden": "true" });
  const spaces = new Map();
  const register = (items, kind) => (items || []).forEach((item) => {
    const itemBounds = item.polygon ? boundsOfPoints(item.polygon.points) : null;
    if (!itemBounds) {
      return;
    }
    spaces.set(String(item.id || ""), {
      kind,
      center: { x: itemBounds.minX + itemBounds.width / 2, y: itemBounds.minY + itemBounds.height / 2 },
      centerline: kind === "corridor" && item.centerline ? item.centerline : null
    });
  });
  register(variant.units, "unit");
  register(variant.rooms, "room");
  register(variant.corridors, "corridor");

  // The corridor spine: dashed centerline with travel arrows both ways.
  (variant.corridors || []).forEach((corridor) => {
    const line = corridor.centerline;
    if (!line || !line.start || !line.end) {
      return;
    }
    overlay.appendChild(svgEl("line", {
      class: "circ-spine",
      x1: round(line.start.x), y1: round(line.start.y),
      x2: round(line.end.x), y2: round(line.end.y)
    }));
    const inset = 0.18;
    const stepX = Math.sign(line.end.x - line.start.x) * inset;
    const stepY = Math.sign(line.end.y - line.start.y) * inset;
    const mid = { x: (line.start.x + line.end.x) / 2, y: (line.start.y + line.end.y) / 2 };
    const toEnd = { x: line.end.x - stepX, y: line.end.y - stepY };
    const toStart = { x: line.start.x + stepX, y: line.start.y + stepY };
    circulationFlowPath(overlay, [mid, toEnd], "circ-flow circ-spine-arrow");
    circulationFlowPath(overlay, [mid, toStart], "circ-flow circ-spine-arrow");
  });

  const plateCenter = bounds
    ? { x: bounds.minX + bounds.width / 2, y: bounds.minY + bounds.height / 2 }
    : null;
  (variant.doorsOpenings || []).forEach((door) => {
    if (!door || !door.location) {
      return;
    }
    const connects = door.connectsSpaces || [];
    const isEntry = door.kind === "exterior" || door.kind === "entrance";
    const dwellingEntry = isEntry && connects.some((id) => spaces.get(String(id)) && spaces.get(String(id)).kind === "unit")
      && (variant.corridors || []).length === 0;

    if (dwellingEntry && plateCenter) {
      // The way in: an arrow from outside the facade through the entry door
      // to the hub room the door opens into.
      const hubId = connects.map(String).find((id) => spaces.get(id) && spaces.get(id).kind === "room");
      const hub = hubId ? spaces.get(hubId) : null;
      const dx = door.location.x - plateCenter.x;
      const dy = door.location.y - plateCenter.y;
      const horizontal = Math.abs(dx) >= Math.abs(dy);
      const outside = {
        x: door.location.x + (horizontal ? Math.sign(dx || 1) * 1.4 : 0),
        y: door.location.y + (horizontal ? 0 : Math.sign(dy || 1) * 1.4)
      };
      circulationFlowPath(overlay, [outside, door.location, hub ? hub.center : null], "circ-flow circ-entry-flow");
    } else if (connects.length >= 2) {
      const from = circulationAnchor(connects[0], door, spaces);
      const to = circulationAnchor(connects[1], door, spaces);
      if (from && to) {
        const corridorFirst = spaces.get(String(connects[0])) && spaces.get(String(connects[0])).kind === "corridor";
        const points = corridorFirst ? [from, door.location, to] : [to, door.location, from];
        circulationFlowPath(overlay, points, "circ-flow");
      }
    }

    overlay.appendChild(svgEl("circle", {
      class: isEntry ? "circ-door-dot circ-entry-dot" : "circ-door-dot",
      cx: round(door.location.x),
      cy: round(door.location.y),
      r: isEntry ? 0.24 : 0.15
    }));
  });

  group.appendChild(overlay);
}

// Room-to-room connectivity: a node per space, an edge per door or opening.
function renderSpatialGraph(group, variant) {
  const centers = new Map();
  (variant.rooms || []).concat(variant.corridors || []).forEach((space) => {
    const b = roomVisualBounds(space);
    if (b) {
      centers.set(String(space.id), { x: b.minX + b.width / 2, y: b.minY + b.height / 2, corridor: !space.roomType });
    }
  });
  (variant.doorsOpenings || []).forEach((door) => {
    const [a, b] = (door.connectsSpaces || []).map((id) => centers.get(String(id)));
    if (a && b) {
      group.appendChild(svgEl("line", {
        class: `spatial-graph-edge${door.kind === "opening" ? " graph-open" : ""}`,
        x1: round(a.x), y1: round(a.y), x2: round(b.x), y2: round(b.y)
      }));
    }
  });
  centers.forEach((c, id) => {
    group.appendChild(svgEl("circle", {
      class: `spatial-graph-node graph-${c.corridor ? "corridor" : "room"}`,
      cx: round(c.x),
      cy: round(c.y),
      r: c.corridor ? 0.22 : 0.14,
      ...selectableAttributes("room", id)
    }));
  });
}

function renderPlanGlyphLayer(group, variant) {
  const layer = svgEl("g", { class: "plan-visual-layer", "aria-hidden": "true" });
  renderWetRoomFloors(layer, variant);
  if (state.layers.circulation) {
    renderCorridorCenterlines(layer, variant);
  }
  if (state.layers.furniture) {
    renderRoomFixtures(layer, variant);
  }
  if (layer.childElementCount > 0) {
    group.appendChild(layer);
  }
}

// Bathrooms and kitchens read as tiled floors — under the fixtures, so the
// material hint never competes with the line work above it.
function renderWetRoomFloors(layer, variant) {
  (variant.rooms || []).forEach((room) => {
    const type = String(room && (room.roomType || "")).toLowerCase();
    if (!type.includes("bath") && !type.includes("kitchen") && !type.includes("wc")) {
      return;
    }
    // roomVisualBounds applies any manual edits, so the tiling follows the
    // room when a wall is dragged (rooms are rectangles by construction).
    const roomBounds = roomVisualBounds(room);
    if (roomBounds && roomBounds.width > 0.4 && roomBounds.height > 0.4) {
      const tile = rectEl(roomBounds.minX, roomBounds.minY, roomBounds.width, roomBounds.height, "floor-tile");
      tile.setAttribute("data-room-ref", String(room.id || ""));
      layer.appendChild(tile);
    }
  });
}

// Windows are openings punched through the wall poché, so this layer MUST
// paint after the walls. Each window is the engine's own: a span on a facade wall.
function renderWindowLayer(group, variant) {
  if (!variant) {
    return;
  }
  const layer = svgEl("g", { class: "plan-window-layer" });
  (variant.windows || []).forEach((window) => {
    const span = window.span;
    if (!span || !span.start || !span.end) {
      return;
    }
    const wrap = svgEl("g", {
      class: selectableClass("window-group", "window", window.id),
      "data-room-ref": String(window.roomId || ""),
      ...selectableAttributes("window", window.id)
    });
    appendWindowSymbol(wrap, span);
    layer.appendChild(wrap);
  });
  if (layer.childElementCount > 0) {
    group.appendChild(layer);
  }
}





// A glazed window symbol (break in the wall poché, two frame lines, mullion, jambs)
// on a span {start, end} that lies on the facade wall line.
function appendWindowSymbol(layer, span) {
  const horizontal = Math.abs(span.end.y - span.start.y) < 1e-6;
  const a = horizontal ? Math.min(span.start.x, span.end.x) : Math.min(span.start.y, span.end.y);
  const b = horizontal ? Math.max(span.start.x, span.end.x) : Math.max(span.start.y, span.end.y);
  const edge = horizontal ? span.start.y : span.start.x;
  const t = 0.12;
  const side = horizontal ? "top" : "right";
  const lo = horizontal ? { x: a, y: edge } : { x: edge, y: a };
  const hi = horizontal ? { x: b, y: edge } : { x: edge, y: b };
  if (horizontal) {
    layer.appendChild(rectEl(a, edge - t, b - a, t * 2, "window-break"));
  } else {
    layer.appendChild(rectEl(edge - t, a, t * 2, b - a, "window-break"));
  }
  layer.appendChild(lineEl(offsetAcross(lo, side, -t), offsetAcross(hi, side, -t), "window-frame"));
  layer.appendChild(lineEl(offsetAcross(lo, side, t), offsetAcross(hi, side, t), "window-frame"));
  layer.appendChild(lineEl(lo, hi, "window-mullion"));
  layer.appendChild(lineEl(offsetAcross(lo, side, -t), offsetAcross(lo, side, t), "window-jamb"));
  layer.appendChild(lineEl(offsetAcross(hi, side, -t), offsetAcross(hi, side, t), "window-jamb"));
  // Generous invisible grab band so the window can be picked and dragged.
  layer.appendChild(lineEl(lo, hi, "window-hit"));
}

function offsetAcross(point, side, amount) {
  const horizontal = side === "top" || side === "bottom";
  return horizontal
    ? { x: point.x, y: point.y + amount }
    : { x: point.x + amount, y: point.y };
}



function renderCorridorCenterlines(layer, variant) {
  (variant.corridors || []).forEach((corridor) => {
    if (corridor && corridor.centerline && corridor.centerline.start && corridor.centerline.end) {
      layer.appendChild(lineEl(corridor.centerline.start, corridor.centerline.end, "corridor-centerline"));
    }
  });
}

function renderRoomFixtures(layer, variant) {
  const fixtures = svgEl("g", { class: "room-fixtures", "aria-hidden": "true" });
  (variant.rooms || []).forEach((room) => {
    // Per-room wrapper so a live drag can fade exactly this room's furniture.
    const wrap = svgEl("g", { "data-room-ref": String((room && room.id) || "") });
    appendRoomFixture(wrap, room, roomDoorProfile(room, variant));
    if (wrap.childElementCount > 0) {
      fixtures.appendChild(wrap);
    }
  });
  if (fixtures.childElementCount > 0) {
    layer.appendChild(fixtures);
  }
}

function appendRoomFixture(group, room, doorProfile = { sides: new Set(), locations: [], leafSegments: [] }) {
  const bounds = roomVisualBounds(room);
  if (!bounds || bounds.width < 0.75 || bounds.height < 0.75) {
    return;
  }

  const type = String(room && (room.roomType || room.type || "")).toLowerCase();
  if (type.includes("bed")) {
    appendBedroomFixture(group, bounds, doorProfile);
  } else if (type.includes("bath") || type.includes("wc")) {
    appendBathroomFixture(group, bounds);
  } else if (type.includes("kitchen")) {
    appendKitchenFixture(group, bounds, doorProfile);
  } else if (type.includes("living") || type.includes("dining")) {
    appendLivingFixture(group, bounds);
  } else if (type.includes("balcony") || type.includes("terrace")) {
    appendBalconyFixture(group, bounds);
  } else if (type.includes("utility") || type.includes("storage") || type.includes("laundry")) {
    appendUtilityFixture(group, bounds);
  } else if (bounds.width * bounds.height >= 8) {
    appendGeneralRoomFixture(group, bounds);
  }
}

function appendBedroomFixture(group, bounds, doorProfile = { sides: new Set(), locations: [], leafSegments: [] }) {
  const inner = insetBounds(bounds, fixturePadding(bounds));
  if (inner.width < 0.6 || inner.height < 0.6) {
    return;
  }
  const horizontal = inner.width >= inner.height;
  const x0 = inner.minX;
  const y0 = inner.minY;
  const w = inner.width;
  const h = inner.height;
  const roomy = w * h >= 9;
  const reverseBed = horizontal
    ? bedroomDoorPrefersOppositeSide(inner, doorProfile, "left", "right")
    : bedroomDoorPrefersOppositeSide(inner, doorProfile, "bottom", "top");

  if (roomy) {
    const r = Math.min(w, h) * 0.08;
    appendFixtureRect(group, x0 + r, y0 + r, w - r * 2, h - r * 2, "fixture-rug", roundedAttr(0.22));
  }

  // Reserve a wall band for the wardrobe so the bed never collides with it.
  const bandW = horizontal ? w * 0.82 : w;
  const bandH = horizontal ? h : h * 0.82;
  const bedW = horizontal ? bandW * 0.5 : bandW * 0.6;
  const bedH = horizontal ? bandH * 0.66 : bandH * 0.5;
  const bedX = horizontal
    ? reverseBed ? x0 + w - bedW : x0
    : x0 + (bandW - bedW) / 2;
  const bedY = horizontal
    ? y0 + (bandH - bedH) / 2
    : reverseBed ? y0 + h - bedH : y0;
  appendFixtureRect(group, bedX, bedY, bedW, bedH, "fixture-bed", roundedAttr(0.09));

  // Headboard strip, a turned-down duvet fold line, and two pillows at the head.
  const head = Math.max(Math.min(bedW, bedH) * 0.14, 0.07);
  if (horizontal) {
    const headX = reverseBed ? bedX + bedW - head : bedX;
    const pillowX = reverseBed ? bedX + bedW - head * 1.3 - bedW * 0.17 : bedX + head * 1.3;
    const foldX = reverseBed ? bedX + bedW * 0.32 : bedX + bedW * 0.68;
    appendFixtureRect(group, headX, bedY, head, bedH, "fixture-headboard");
    appendFixtureLine(group, foldX, bedY, foldX, bedY + bedH);
    appendFixtureRect(group, pillowX, bedY + bedH * 0.1, bedW * 0.17, bedH * 0.33, "fixture-pillow", roundedAttr(0.05));
    appendFixtureRect(group, pillowX, bedY + bedH * 0.57, bedW * 0.17, bedH * 0.33, "fixture-pillow", roundedAttr(0.05));
  } else {
    const headY = reverseBed ? bedY + bedH - head : bedY;
    const pillowY = reverseBed ? bedY + bedH - head * 1.3 - bedH * 0.17 : bedY + head * 1.3;
    const foldY = reverseBed ? bedY + bedH * 0.32 : bedY + bedH * 0.68;
    appendFixtureRect(group, bedX, headY, bedW, head, "fixture-headboard");
    appendFixtureLine(group, bedX, foldY, bedX + bedW, foldY);
    appendFixtureRect(group, bedX + bedW * 0.1, pillowY, bedW * 0.33, bedH * 0.17, "fixture-pillow", roundedAttr(0.05));
    appendFixtureRect(group, bedX + bedW * 0.57, pillowY, bedW * 0.33, bedH * 0.17, "fixture-pillow", roundedAttr(0.05));
  }

  // Nightstands beside the head, sized to the gap so they stay inside the room.
  if (roomy) {
    if (horizontal) {
      const gap = (bandH - bedH) / 2;
      const ns = Math.min(gap * 0.8, bedW * 0.22);
      if (ns > 0.16) {
        const nightstandX = reverseBed ? bedX + bedW - ns : bedX;
        appendFixtureRect(group, nightstandX, bedY - gap / 2 - ns / 2, ns, ns, "fixture-nightstand");
        appendFixtureRect(group, nightstandX, bedY + bedH + gap / 2 - ns / 2, ns, ns, "fixture-nightstand");
      }
    } else {
      const gap = (bandW - bedW) / 2;
      const ns = Math.min(gap * 0.8, bedH * 0.22);
      if (ns > 0.16) {
        const nightstandY = reverseBed ? bedY + bedH - ns : bedY;
        appendFixtureRect(group, bedX - gap / 2 - ns / 2, nightstandY, ns, ns, "fixture-nightstand");
        appendFixtureRect(group, bedX + bedW + gap / 2 - ns / 2, nightstandY, ns, ns, "fixture-nightstand");
      }
    }
  }

  // Wardrobes use the reserved wall band only when no door leaf crosses it;
  // otherwise they relocate to the clearest perpendicular wall.
  const defaultWardrobe = horizontal
    ? { minX: x0 + w * 0.86, minY: y0 + h * 0.06, maxX: x0 + w * 0.98, maxY: y0 + h * 0.94 }
    : { minX: x0 + w * 0.06, minY: y0 + h * 0.86, maxX: x0 + w * 0.94, maxY: y0 + h * 0.98 };
  const wardrobeBlocked = (doorProfile.leafSegments || [])
    .some((segment) => segmentIntersectsRect(segment, defaultWardrobe, 0.04));
  if (horizontal && !reverseBed && !wardrobeBlocked) {
    const wx = defaultWardrobe.minX;
    appendFixtureRect(group, wx, y0 + h * 0.06, w * 0.12, h * 0.88, "fixture-wardrobe");
    appendDoorSplits(group, wx, y0 + h * 0.06, w * 0.12, h * 0.88, false, 3);
  } else if (!horizontal && !reverseBed && !wardrobeBlocked) {
    const wy = defaultWardrobe.minY;
    appendFixtureRect(group, x0 + w * 0.06, wy, w * 0.88, h * 0.12, "fixture-wardrobe");
    appendDoorSplits(group, x0 + w * 0.06, wy, w * 0.88, h * 0.12, true, 3);
  } else if (horizontal) {
    const wardrobeSide = bedroomClearSide(inner, doorProfile, ["bottom", "top"]);
    const wy = wardrobeSide === "top" ? y0 + h * 0.86 : y0 + h * 0.02;
    appendFixtureRect(group, x0 + w * 0.28, wy, w * 0.44, h * 0.12, "fixture-wardrobe");
    appendDoorSplits(group, x0 + w * 0.28, wy, w * 0.44, h * 0.12, true, 2);
  } else {
    const wardrobeSide = bedroomClearSide(inner, doorProfile, ["left", "right"]);
    const wx = wardrobeSide === "right" ? x0 + w * 0.86 : x0 + w * 0.02;
    appendFixtureRect(group, wx, y0 + h * 0.29, w * 0.12, h * 0.42, "fixture-wardrobe");
    appendDoorSplits(group, wx, y0 + h * 0.29, w * 0.12, h * 0.42, false, 2);
  }
}

function bedroomDoorPrefersOppositeSide(bounds, doorProfile, defaultSide, oppositeSide) {
  const sides = doorProfile && doorProfile.sides ? doorProfile.sides : new Set();
  if (sides.has(defaultSide) && !sides.has(oppositeSide)) {
    return true;
  }
  if (!sides.has(defaultSide)) {
    return false;
  }
  return bedroomClearSide(bounds, doorProfile, [defaultSide, oppositeSide]) === oppositeSide;
}

function bedroomClearSide(bounds, doorProfile, candidates) {
  const sides = doorProfile && doorProfile.sides ? doorProfile.sides : new Set();
  const locations = doorProfile && Array.isArray(doorProfile.locations) ? doorProfile.locations : [];
  return candidates
    .map((side) => ({
      side,
      blocked: sides.has(side),
      clearance: locations.length
        ? Math.min(...locations.map((point) => distanceToRoomSide(point, bounds, side)))
        : 0
    }))
    .sort((a, b) => Number(a.blocked) - Number(b.blocked) || b.clearance - a.clearance)[0].side;
}

function appendBathroomFixture(group, bounds) {
  const inner = insetBounds(bounds, fixturePadding(bounds) * 0.8);
  if (inner.width < 0.5 || inner.height < 0.5) {
    return;
  }
  const horizontal = inner.width >= inner.height;
  const x0 = inner.minX;
  const y0 = inner.minY;
  const w = inner.width;
  const h = inner.height;
  const fit = Math.min(w, h);
  const big = w * h >= 4.5;

  // Wet wall hosts a tub (roomy) or a shower (tight); WC + vanity basin opposite.
  if (horizontal) {
    if (big) {
      const tubH = h * 0.42;
      appendFixtureRect(group, x0, y0, w * 0.5, tubH, "fixture-bath", roundedAttr(0.16));
      appendFixtureEllipse(group, x0 + w * 0.14, y0 + tubH * 0.5, w * 0.045, tubH * 0.2, "fixture-detail");
    } else {
      appendShower(group, x0, y0, Math.min(w * 0.42, fit * 0.7), Math.min(h * 0.5, fit * 0.7));
    }
    appendToilet(group, x0 + w * 0.04, y0 + h - fit * 0.46, fit * 0.42);
    appendBasin(group, x0 + w - w * 0.34, y0 + h - h * 0.34, w * 0.3, h * 0.24);
  } else {
    if (big) {
      const tubW = w * 0.42;
      appendFixtureRect(group, x0, y0, tubW, h * 0.5, "fixture-bath", roundedAttr(0.16));
      appendFixtureEllipse(group, x0 + tubW * 0.5, y0 + h * 0.14, tubW * 0.2, h * 0.045, "fixture-detail");
    } else {
      appendShower(group, x0, y0, Math.min(w * 0.5, fit * 0.7), Math.min(h * 0.42, fit * 0.7));
    }
    appendToilet(group, x0 + w - fit * 0.46, y0 + h * 0.04, fit * 0.42);
    appendBasin(group, x0 + w - w * 0.34, y0 + h - h * 0.3, w * 0.3, h * 0.24);
  }
}

function appendKitchenFixture(group, bounds, doorProfile = { sides: new Set(), locations: [], leafSegments: [] }) {
  const inner = insetBounds(bounds, fixturePadding(bounds) * 0.7);
  if (inner.width < 0.6 || inner.height < 0.6) {
    return;
  }
  const depth = Math.min(Math.min(inner.width, inner.height) * 0.32, 0.85);
  const side = kitchenCounterSide(inner, doorProfile, depth);
  if (!side) {
    return;
  }
  const run = trimKitchenRun(inner, side, depth, doorProfile.leafSegments || []);
  if (!run) {
    return;
  }
  const x0 = run.minX;
  const y0 = run.minY;
  const w = run.width;
  const h = run.height;

  // Pick a wall without an opening. This is intentionally deterministic: a
  // door on the former default wall moves the complete kitchen run to the
  // best clear wall instead of painting a door behind a counter or fridge.
  if (side === "bottom" || side === "top") {
    const counterY = side === "bottom" ? y0 : y0 + h - depth;
    appendFixtureRect(group, x0, counterY, w, depth, "fixture-counter");
    appendDoubleSink(group, x0 + w * 0.08, counterY + depth * 0.2, w * 0.17, depth * 0.6, true);
    appendHob(group, x0 + w * 0.4, counterY + depth * 0.16, Math.min(w * 0.2, depth * 1.5), depth * 0.68);
    appendFixtureRect(group, x0 + w - depth * 1.05, counterY, depth, depth, "fixture-fridge");
    appendFixtureLine(
      group,
      x0 + w - depth * 1.05,
      counterY + depth * 0.55,
      x0 + w - depth * 0.05,
      counterY + depth * 0.55
    );
  } else {
    const counterX = side === "left" ? x0 : x0 + w - depth;
    appendFixtureRect(group, counterX, y0, depth, h, "fixture-counter");
    appendDoubleSink(group, counterX + depth * 0.2, y0 + h * 0.08, depth * 0.6, h * 0.17, false);
    appendHob(group, counterX + depth * 0.16, y0 + h * 0.4, depth * 0.68, Math.min(h * 0.2, depth * 1.5));
    appendFixtureRect(group, counterX, y0 + h - depth * 1.05, depth, depth, "fixture-fridge");
    appendFixtureLine(
      group,
      counterX + depth * 0.55,
      y0 + h - depth * 1.05,
      counterX + depth * 0.55,
      y0 + h - depth * 0.05
    );
  }
}

function kitchenCounterSide(bounds, doorProfile, depth) {
  const blockedSides = doorProfile && doorProfile.sides ? doorProfile.sides : new Set();
  const locations = doorProfile && Array.isArray(doorProfile.locations) ? doorProfile.locations : [];
  const candidates = [
    { side: "bottom", length: bounds.width },
    { side: "top", length: bounds.width },
    { side: "left", length: bounds.height },
    { side: "right", length: bounds.height }
  ];
  candidates.forEach((candidate) => {
    candidate.clearance = locations.length
      ? Math.min(...locations.map((point) => distanceToRoomSide(point, bounds, candidate.side)))
      : 0;
    const counter = counterRectForSide(bounds, candidate.side, depth);
    candidate.collides = (doorProfile.leafSegments || []).some((segment) => segmentIntersectsRect(segment, counter, 0.06));
  });
  const safe = candidates.filter((candidate) => !blockedSides.has(candidate.side) && !candidate.collides);
  safe.sort((a, b) => b.length - a.length || b.clearance - a.clearance);
  return safe.length ? safe[0].side : null;
}

function counterRectForSide(bounds, side, depth) {
  if (side === "top") {
    return { minX: bounds.minX, minY: bounds.maxY - depth, maxX: bounds.maxX, maxY: bounds.maxY };
  }
  if (side === "left") {
    return { minX: bounds.minX, minY: bounds.minY, maxX: bounds.minX + depth, maxY: bounds.maxY };
  }
  if (side === "right") {
    return { minX: bounds.maxX - depth, minY: bounds.minY, maxX: bounds.maxX, maxY: bounds.maxY };
  }
  return { minX: bounds.minX, minY: bounds.minY, maxX: bounds.maxX, maxY: bounds.minY + depth };
}

function trimKitchenRun(bounds, side, depth, leafSegments) {
  const run = { ...bounds };
  const counter = counterRectForSide(bounds, side, depth);
  const horizontal = side === "top" || side === "bottom";
  const center = horizontal
    ? (bounds.minX + bounds.maxX) / 2
    : (bounds.minY + bounds.maxY) / 2;
  (leafSegments || []).forEach((segment) => {
    if (!segmentIntersectsRect(segment, counter, 0.06)) {
      return;
    }
    const start = horizontal ? segment.start.x : segment.start.y;
    const end = horizontal ? segment.end.x : segment.end.y;
    const segmentMin = Math.min(start, end);
    const segmentMax = Math.max(start, end);
    if ((segmentMin + segmentMax) / 2 <= center) {
      if (horizontal) { run.minX = Math.max(run.minX, segmentMax + 0.12); }
      else { run.minY = Math.max(run.minY, segmentMax + 0.12); }
    } else if (horizontal) {
      run.maxX = Math.min(run.maxX, segmentMin - 0.12);
    } else {
      run.maxY = Math.min(run.maxY, segmentMin - 0.12);
    }
  });
  run.width = run.maxX - run.minX;
  run.height = run.maxY - run.minY;
  const span = horizontal ? run.width : run.height;
  return span >= 1.2 ? run : null;
}

function segmentIntersectsRect(segment, rect, padding = 0) {
  const minX = rect.minX - padding;
  const maxX = rect.maxX + padding;
  const minY = rect.minY - padding;
  const maxY = rect.maxY + padding;
  const dx = segment.end.x - segment.start.x;
  const dy = segment.end.y - segment.start.y;
  let lower = 0;
  let upper = 1;
  const clips = [[-dx, segment.start.x - minX], [dx, maxX - segment.start.x],
    [-dy, segment.start.y - minY], [dy, maxY - segment.start.y]];
  for (const [direction, offset] of clips) {
    if (Math.abs(direction) < 1e-9) {
      if (offset < 0) { return false; }
      continue;
    }
    const ratio = offset / direction;
    if (direction < 0) { lower = Math.max(lower, ratio); } else { upper = Math.min(upper, ratio); }
    if (lower > upper) { return false; }
  }
  return true;
}

function distanceToRoomSide(point, bounds, side) {
  if (side === "left") { return Math.abs(point.x - bounds.minX); }
  if (side === "right") { return Math.abs(bounds.maxX - point.x); }
  if (side === "bottom") { return Math.abs(point.y - bounds.minY); }
  return Math.abs(bounds.maxY - point.y);
}

function roomDoorProfile(room, variant) {
  const profile = { sides: new Set(), locations: [], leafSegments: [] };
  const bounds = roomVisualBounds(room);
  if (!room || !bounds) {
    return profile;
  }
  const roomId = String(room.id || "");
  (variant.doorsOpenings || []).forEach((door) => {
    const spaces = Array.isArray(door.connectsSpaces) ? door.connectsSpaces.map(String) : [];
    if (!door.location || !door.span || spaces.indexOf(roomId) < 0) {
      return;
    }
    profile.sides.add(closestPointSide(door.location, bounds));
    profile.locations.push({ x: Number(door.location.x), y: Number(door.location.y) });
    if (door.kind === "opening") {
      return;
    }
    const start = door.span.start;
    const end = door.span.end;
    const horizontal = Math.abs(end.y - start.y) < 1e-6;
    const direction = horizontal ? { ux: 1, uy: 0, nx: 0, ny: 1 } : { ux: 0, uy: 1, nx: -1, ny: 0 };
    const lo = horizontal ? (start.x <= end.x ? start : end) : (start.y <= end.y ? start : end);
    const hinge = door.hinge === "end" ? (lo === start ? end : start) : lo;
    const width = Math.max(Number(door.width) || 0.9, 0.45);
    const swingSign = doorSwingSign(door, direction, bounds, variant);
    profile.locations.push({ x: hinge.x, y: hinge.y });
    profile.leafSegments.push({
      start: hinge,
      end: { x: hinge.x + direction.nx * width * swingSign, y: hinge.y + direction.ny * width * swingSign }
    });
  });
  return profile;
}

function appendLivingFixture(group, bounds) {
  const inner = insetBounds(bounds, fixturePadding(bounds));
  if (inner.width < 0.7 || inner.height < 0.7) {
    return;
  }
  const horizontal = inner.width >= inner.height;
  const x0 = inner.minX;
  const y0 = inner.minY;
  const w = inner.width;
  const h = inner.height;

  // Anchor rug under the seating zone, then a sofa facing a media unit across a table.
  if (w * h >= 10) {
    const r = Math.min(w, h) * 0.06;
    const rw = (horizontal ? w * 0.62 : w) - r * 2;
    const rh = (horizontal ? h : h * 0.62) - r * 2;
    appendFixtureRect(group, x0 + r, y0 + r, rw, rh, "fixture-rug", roundedAttr(0.18));
  }

  // The media wall sits across the room from the sofa, which also keeps the
  // central label band clear — a fixture line through "LIVING" reads as a
  // strikethrough, not as furniture.
  if (horizontal) {
    appendSofa(group, x0 + w * 0.03, y0 + h * 0.16, w * 0.13, h * 0.66, false);
    appendFixtureRect(group, x0 + w * 0.24, y0 + h * 0.36, w * 0.12, h * 0.28, "fixture-table", roundedAttr(0.05));
    appendFixtureRect(group, x0 + w * 0.92, y0 + h * 0.2, w * 0.05, h * 0.6, "fixture-tv");
  } else {
    appendSofa(group, x0 + w * 0.16, y0 + h * 0.03, w * 0.66, h * 0.13, true);
    appendFixtureRect(group, x0 + w * 0.36, y0 + h * 0.17, w * 0.28, h * 0.12, "fixture-table", roundedAttr(0.05));
    appendFixtureRect(group, x0 + w * 0.2, y0 + h * 0.92, w * 0.6, h * 0.05, "fixture-tv");
  }
}

function appendBalconyFixture(group, bounds) {
  const inner = insetBounds(bounds, fixturePadding(bounds) * 0.7);
  const railThickness = Math.max(Math.min(inner.width, inner.height) * 0.08, 0.08);
  appendFixtureRect(group, inner.minX, inner.maxY - railThickness, inner.width, railThickness, "fixture-counter");
  appendFixtureCircle(group, inner.minX + inner.width * 0.22, inner.minY + inner.height * 0.42, Math.min(inner.width, inner.height) * 0.11, "fixture-plant");
  appendFixtureCircle(group, inner.maxX - inner.width * 0.2, inner.minY + inner.height * 0.35, Math.min(inner.width, inner.height) * 0.09, "fixture-plant");
}

function appendUtilityFixture(group, bounds) {
  const inner = insetBounds(bounds, fixturePadding(bounds));
  const size = Math.min(inner.width, inner.height) * 0.32;
  appendFixtureRect(group, inner.minX + inner.width * 0.1, inner.minY + inner.height * 0.14, size, size, "fixture-appliance");
  appendFixtureRect(group, inner.minX + inner.width * 0.1 + size * 1.18, inner.minY + inner.height * 0.14, size, size, "fixture-appliance");
  appendFixtureRect(group, inner.maxX - inner.width * 0.22, inner.minY + inner.height * 0.12, inner.width * 0.12, inner.height * 0.72, "fixture-wardrobe");
}

function appendGeneralRoomFixture(group, bounds) {
  const inner = insetBounds(bounds, fixturePadding(bounds));
  if (inner.width < 0.7 || inner.height < 0.7) {
    return;
  }
  const cx = inner.minX + inner.width * 0.5;
  const cy = inner.minY + inner.height * 0.5;
  const tw = inner.width * 0.34;
  const th = inner.height * 0.26;
  appendFixtureRect(group, cx - tw / 2, cy - th / 2, tw, th, "fixture-table", roundedAttr(0.05));
  const chairW = Math.min(tw * 0.26, 0.5);
  const chairH = Math.min(th * 0.34, 0.5);
  if (chairW > 0.16 && chairH > 0.16) {
    appendFixtureRect(group, cx - tw * 0.28, cy - th / 2 - chairH * 1.1, chairW, chairH, "fixture-chair");
    appendFixtureRect(group, cx + tw * 0.28 - chairW, cy - th / 2 - chairH * 1.1, chairW, chairH, "fixture-chair");
    appendFixtureRect(group, cx - tw * 0.28, cy + th / 2 + chairH * 0.1, chairW, chairH, "fixture-chair");
    appendFixtureRect(group, cx + tw * 0.28 - chairW, cy + th / 2 + chairH * 0.1, chairW, chairH, "fixture-chair");
  }
}

function roundedAttr(radius) {
  return { rx: round(radius), ry: round(radius) };
}

function appendFixtureLine(group, x1, y1, x2, y2, className = "fixture-detail") {
  group.appendChild(lineEl({ x: x1, y: y1 }, { x: x2, y: y2 }, className));
}

function appendDoorSplits(group, x, y, width, height, horizontal, count) {
  for (let i = 1; i < count; i += 1) {
    if (horizontal) {
      const ly = y + (height / count) * i;
      appendFixtureLine(group, x, ly, x + width, ly);
    } else {
      const lx = x + (width / count) * i;
      appendFixtureLine(group, lx, y, lx, y + height);
    }
  }
}

function appendToilet(group, x, y, size) {
  if (size < 0.18) {
    return;
  }
  const w = size * 0.62;
  appendFixtureRect(group, x + (size - w) / 2, y, w, size * 0.3, "fixture-wc", roundedAttr(0.03));
  appendFixtureEllipse(group, x + size / 2, y + size * 0.62, size * 0.32, size * 0.34, "fixture-wc");
}

function appendBasin(group, x, y, width, height) {
  if (width < 0.2 || height < 0.16) {
    return;
  }
  appendFixtureRect(group, x, y, width, height, "fixture-counter", roundedAttr(0.04));
  appendFixtureEllipse(group, x + width / 2, y + height / 2, width * 0.32, height * 0.34, "fixture-sink");
}

function appendShower(group, x, y, width, height) {
  if (width < 0.24 || height < 0.24) {
    return;
  }
  appendFixtureRect(group, x, y, width, height, "fixture-shower", roundedAttr(0.04));
  appendFixtureLine(group, x, y, x + width, y + height);
  appendFixtureLine(group, x + width, y, x, y + height);
  appendFixtureCircle(group, x + width / 2, y + height / 2, Math.min(width, height) * 0.08, "fixture-detail");
}

function appendHob(group, x, y, width, height) {
  appendFixtureRect(group, x, y, width, height, "fixture-stove", roundedAttr(0.03));
  if (Math.min(width, height) > 0.3) {
    [0.3, 0.7].forEach((fx) => [0.3, 0.7].forEach((fy) =>
      appendFixtureCircle(group, x + width * fx, y + height * fy, Math.min(width, height) * 0.13, "fixture-burner")));
  }
}

function appendDoubleSink(group, x, y, width, height, horizontal) {
  appendFixtureRect(group, x, y, width, height, "fixture-sink", roundedAttr(0.03));
  if (horizontal && width > 0.3) {
    appendFixtureLine(group, x + width / 2, y, x + width / 2, y + height);
  } else if (!horizontal && height > 0.3) {
    appendFixtureLine(group, x, y + height / 2, x + width, y + height / 2);
  }
}

function appendSofa(group, x, y, width, height, horizontal) {
  appendFixtureRect(group, x, y, width, height, "fixture-sofa", roundedAttr(0.06));
  if (horizontal) {
    appendFixtureLine(group, x, y, x + width, y);
    appendFixtureLine(group, x + width / 3, y + height * 0.34, x + width / 3, y + height);
    appendFixtureLine(group, x + (width * 2) / 3, y + height * 0.34, x + (width * 2) / 3, y + height);
  } else {
    appendFixtureLine(group, x, y, x, y + height);
    appendFixtureLine(group, x + width * 0.34, y + height / 3, x + width, y + height / 3);
    appendFixtureLine(group, x + width * 0.34, y + (height * 2) / 3, x + width, y + (height * 2) / 3);
  }
}

function fixturePadding(bounds) {
  return Math.min(Math.max(Math.min(bounds.width, bounds.height) * 0.12, 0.14), 0.65);
}

function appendFixtureRect(group, x, y, width, height, className, attributes = {}) {
  if (width <= 0.04 || height <= 0.04) {
    return;
  }
  group.appendChild(rectEl(x, y, width, height, `fixture ${className}`, attributes));
}

function appendFixtureCircle(group, cx, cy, radius, className) {
  if (radius <= 0.03) {
    return;
  }
  group.appendChild(svgEl("circle", {
    class: `fixture ${className}`,
    cx: round(cx),
    cy: round(cy),
    r: round(radius)
  }));
}

function appendFixtureEllipse(group, cx, cy, rx, ry, className) {
  if (rx <= 0.04 || ry <= 0.04) {
    return;
  }
  group.appendChild(svgEl("ellipse", {
    class: `fixture ${className}`,
    cx: round(cx),
    cy: round(cy),
    rx: round(rx),
    ry: round(ry)
  }));
}

function renderSelectedRoomHalo(group, variant) {
  if (!state.selection || state.selection.kind !== "room" || !variant) {
    return;
  }

  const room = (variant.rooms || []).find((item) => String(item.id || "") === state.selection.id);
  const points = room && room.polygon ? room.polygon.points || [] : [];
  const bounds = roomVisualBounds(room);
  if (!room || !bounds || bounds.width <= 0 || bounds.height <= 0) {
    return;
  }

  const halo = svgEl("g", { class: "room-selected-halo-group", "aria-hidden": "true" });
  if (points.length >= 3) {
    halo.appendChild(polygonEl(points, "room-selected-halo"));
  } else {
    halo.appendChild(rectEl(bounds.minX, bounds.minY, bounds.width, bounds.height, "room-selected-halo"));
  }

  // The real, draggable resize grips are drawn by appendGeomResizeHandles in
  // edit mode; the halo stays a pure selection glow so there is exactly one
  // set of handles on screen and every visible grip actually works.
  group.appendChild(halo);
}

function roomVisualBounds(room) {
  if (!room) {
    return null;
  }

  const bounds = room.bounds || {};
  const minX = Number(bounds.minX);
  const minY = Number(bounds.minY);
  const width = Number(bounds.width);
  const height = Number(bounds.height);
  if (Number.isFinite(minX) && Number.isFinite(minY) && width > 0 && height > 0) {
    return { minX, minY, maxX: minX + width, maxY: minY + height, width, height };
  }

  return boundsOfPoints(room.polygon ? room.polygon.points || [] : []);
}

function insetBounds(bounds, amount) {
  const inset = Math.max(0, Math.min(amount, bounds.width * 0.42, bounds.height * 0.42));
  return {
    minX: bounds.minX + inset,
    minY: bounds.minY + inset,
    maxX: bounds.maxX - inset,
    maxY: bounds.maxY - inset,
    width: Math.max(bounds.width - inset * 2, 0),
    height: Math.max(bounds.height - inset * 2, 0)
  };
}

function renderWallSegment(group, wall) {
  if (!wall || !wall.centerline || !wall.centerline.start || !wall.centerline.end) {
    return;
  }

  const attributes = selectableAttributes("wall", wall.id);
  const thickness = wallStrokeWidth(wall);
  const wallClass = selectableClass(`wall wall-${safeClassToken(wall.layerType || "partition")}`, "wall", wall.id);

  // A white halo keeps the wall crisp where it abuts a dark fixture or another wall.
  group.appendChild(lineEl(wall.centerline.start, wall.centerline.end, "wall-backdrop", {
    "stroke-width": formatNumber(thickness + 0.07, 3),
    "data-wall-ref": wall.id
  }));

  // Construction-document poché: each wall is drawn as its real footprint polygon
  // (centerline offset by half its data-driven thickness, in real model metres) so it
  // carries a crisp double-line outline with a hatch-pattern fill between the faces,
  // rather than a single flat stroke. Ends are extended by half-thickness so abutting
  // walls overlap and corners read solid. Degenerate walls fall back to a stroke.
  const footprint = wallFootprint(wall, thickness);
  if (footprint) {
    group.appendChild(polygonEl(footprint, wallClass, { ...attributes, "data-wall-ref": wall.id }));
  } else {
    group.appendChild(lineEl(wall.centerline.start, wall.centerline.end, wallClass, {
      ...attributes,
      "stroke-width": formatNumber(thickness, 3),
      "data-wall-ref": wall.id
    }));
  }
  // Orientation class so edit mode can show the matching resize cursor when
  // the wall itself is grabbed as a slide handle.
  const dirX = Math.abs(Number(wall.centerline.start.x) - Number(wall.centerline.end.x));
  const dirY = Math.abs(Number(wall.centerline.start.y) - Number(wall.centerline.end.y));
  const orientation = dirX <= 0.05 && dirY > 0.05 ? "wall-hit-v" : (dirY <= 0.05 && dirX > 0.05 ? "wall-hit-h" : "");
  const fixed = wall.layerType === "exterior" || wall.layerType === "core";
  group.appendChild(lineEl(wall.centerline.start, wall.centerline.end, `wall-hit${orientation ? ` ${orientation}` : ""}${fixed ? " wall-fixed" : ""}`,
    { ...attributes, "data-wall-ref": wall.id }));
}

function wallFootprint(wall, thickness) {
  const direction = wallDirection(wall);
  if (!direction) {
    return null;
  }

  const start = wall.centerline.start;
  const end = wall.centerline.end;
  const half = thickness / 2;
  const ext = thickness / 2;
  const sx = Number(start.x) - direction.ux * ext;
  const sy = Number(start.y) - direction.uy * ext;
  const ex = Number(end.x) + direction.ux * ext;
  const ey = Number(end.y) + direction.uy * ext;
  const nx = direction.nx * half;
  const ny = direction.ny * half;
  return [
    { x: sx + nx, y: sy + ny },
    { x: ex + nx, y: ey + ny },
    { x: ex - nx, y: ey - ny },
    { x: sx - nx, y: sy - ny }
  ];
}

function renderDoorOpening(group, door, wall, bounds, variant) {
  if (!door || !door.location || !door.span) {
    return;
  }
  const doorGroup = svgEl("g", {
    class: selectableClass(`door door-opening-group door-${safeClassToken(door.kind)}`, "door", door.id),
    ...selectableAttributes("door", door.id)
  });
  const tooltip = svgEl("title");
  tooltip.textContent = `${titleCase(door.kind || "door")} · ${formatNumber(door.width, 2)} m · ${(door.connectsSpaces || []).join(" ↔ ")}`;
  doorGroup.appendChild(tooltip);

  const start = door.span.start;
  const end = door.span.end;
  const horizontal = Math.abs(end.y - start.y) < 1e-6;
  const direction = horizontal ? { ux: 1, uy: 0, nx: 0, ny: 1 } : { ux: 0, uy: 1, nx: -1, ny: 0 };
  const lo = horizontal ? (start.x <= end.x ? start : end) : (start.y <= end.y ? start : end);
  const hi = lo === start ? end : start;
  const gapWidth = Math.max(wallStrokeWidth(wall) * 1.85, 0.22);
  doorGroup.appendChild(lineEl(lo, hi, "door-gap", { "stroke-width": formatNumber(gapWidth, 3) }));
  doorGroup.appendChild(lineEl(lo, hi, "door-hit", { "stroke-width": formatNumber(Math.max(gapWidth * 2.2, 0.5), 3) }));
  if (door.kind === "opening") {
    group.appendChild(doorGroup);
    return;
  }

  // The leaf hangs on its hinge corner and swings into the space the engine names.
  const hinge = door.hinge === "end" ? hi : lo;
  const free = hinge === lo ? hi : lo;
  const width = Math.max(Number(door.width) || 0.9, 0.45);
  const swingSign = doorSwingSign(door, direction, bounds, variant);
  const open = { x: hinge.x + direction.nx * width * swingSign, y: hinge.y + direction.ny * width * swingSign };
  doorGroup.appendChild(lineEl(hinge, open, "door-leaf"));
  // Arc from the free jamb to the open leaf tip, centred on the hinge.
  const cross = (free.x - hinge.x) * (open.y - hinge.y) - (free.y - hinge.y) * (open.x - hinge.x);
  doorGroup.appendChild(svgEl("path", {
    class: "door-swing",
    d: `M ${formatNumber(free.x, 3)} ${formatNumber(free.y, 3)} A ${formatNumber(width, 3)} ${formatNumber(width, 3)} 0 0 ${cross > 0 ? 1 : 0} ${formatNumber(open.x, 3)} ${formatNumber(open.y, 3)}`
  }));
  group.appendChild(doorGroup);
}

function wallDirection(wall) {
  if (!wall || !wall.centerline || !wall.centerline.start || !wall.centerline.end) {
    return null;
  }

  const start = wall.centerline.start;
  const end = wall.centerline.end;
  const dx = Number(end.x) - Number(start.x);
  const dy = Number(end.y) - Number(start.y);
  const length = Math.sqrt(dx * dx + dy * dy);
  if (!Number.isFinite(length) || length <= 0) {
    return null;
  }

  const ux = dx / length;
  const uy = dy / length;
  return { ux, uy, nx: -uy, ny: ux };
}

// +1 when the leaf opens toward the wall normal (nx, ny), -1 otherwise: the
// engine says which space the door swings into; the leaf opens toward it.
function doorSwingSign(door, direction, bounds, variant) {
  if (!door || !door.location || !direction) {
    return 1;
  }
  const target = spaceCenter(variant, door.swingInto);
  if (!target) {
    return 1;
  }
  const dot = (target.x - door.location.x) * direction.nx + (target.y - door.location.y) * direction.ny;
  return dot >= 0 ? 1 : -1;
}

function spaceCenter(variant, id) {
  const key = String(id || "");
  const space = (variant.rooms || []).find((room) => room.id === key)
    || (variant.corridors || []).find((corridor) => corridor.id === key);
  const bounds = space ? roomVisualBounds(space) : null;
  if (bounds) {
    return { x: bounds.minX + bounds.width / 2, y: bounds.minY + bounds.height / 2 };
  }
  const core = ((state.output && state.output.site && state.output.site.cores) || []).find((c) => c.id === key);
  if (core && core.bounds) {
    return { x: core.bounds.minX + core.bounds.width / 2, y: core.bounds.minY + core.bounds.height / 2 };
  }
  return null;
}

function wallStrokeWidth(wall) {
  const thickness = Number(wall && wall.thickness);
  return clamp(Number.isFinite(thickness) ? thickness : 0.12, 0.08, 0.34);
}

function renderRoomLabels(variant) {
  if (!state.layers.labels) {
    return;
  }

  const densePlan = countOf(variant.rooms) > 14;
  (variant.rooms || []).forEach((room) => {
    const points = room.polygon ? room.polygon.points || [] : [];
    const bounds = roomVisualBounds(room) || boundsOfPoints(points);
    if (!shouldShowRoomLabel(room, bounds, densePlan)) {
      return;
    }

    const centerX = bounds.minX + bounds.width / 2;
    const centerY = bounds.minY + bounds.height / 2;
    const fontSize = roomLabelFontSize(bounds, densePlan);
    const text = svgEl("text", {
      class: "svg-label room-label",
      "data-room-ref": String(room.id || ""),
      x: round(centerX),
      y: round(-centerY + fontSize * 0.34),
      "text-anchor": "middle",
      "font-size": formatNumber(fontSize, 2)
    });
    const title = svgEl("tspan", { x: round(centerX), dy: 0 });
    const narrow = Math.min(bounds.width, bounds.height) < 1.9;
    title.textContent = densePlan || narrow ? compactRoomLabel(room) : planRoomLabelName(room);
    text.appendChild(title);
    const minSpan = Math.min(bounds.width, bounds.height);
    const showMeta = minSpan >= 1.8;
    if (showMeta) {
      const meta = svgEl("tspan", {
        class: "room-label-meta",
        x: round(centerX),
        dy: formatNumber(fontSize * 1.3, 2)
      });
      const areaValue = Number(room && room.area);
      meta.textContent = Number.isFinite(areaValue) && areaValue > 0 ? `${formatNumber(areaValue, 1)} m²` : roomDimensionText(room, bounds, 2);
      text.appendChild(meta);
    }
    els.planSvg.appendChild(text);
  });
}

function shouldShowRoomLabel(room, bounds, densePlan) {
  if (!bounds || bounds.width <= 0 || bounds.height <= 0) {
    return false;
  }

  const minDimension = Math.min(bounds.width, bounds.height);
  const area = Number(room && room.area) || bounds.width * bounds.height;
  if (densePlan) {
    // A construction document labels every habitable room; only skip closets and
    // slivers too small to seat even a compact tag without colliding with walls.
    return minDimension >= 1.7 && area >= 3.2;
  }

  return minDimension >= 1.2 && area >= 2.5;
}

function roomLabelFontSize(bounds, densePlan) {
  const minDimension = Math.min(bounds.width, bounds.height);
  return clamp(minDimension * 0.1, densePlan ? 0.22 : 0.24, densePlan ? 0.34 : 0.4);
}

function compactRoomLabel(room) {
  const labels = {
    living: "LIV", bedroom: "BED", kitchen: "KIT", dining: "DIN", bathroom: "BATH", wc: "WC", hall: "HALL",
    storage: "STOR", study: "STUDY", utility: "UTIL", pooja: "POOJA", balcony: "BALC", shaft: "SHAFT"
  };
  return labels[String(room && room.roomType || "").toLowerCase()] || "ROOM";
}

function displayRoomType(room) {
  return displayUnitType(room && (room.roomType || room.type || "room"));
}

function planRoomLabelName(room) {
  const type = displayRoomType(room);
  return String(type || compactRoomLabel(room)).toUpperCase();
}

function roomDimensionText(room, bounds, digits = 1) {
  const dimensions = room && room.dimensions ? room.dimensions : {};
  const width = Number(dimensions.width) || (bounds ? bounds.width : 0);
  const depth = Number(dimensions.depth) || (bounds ? bounds.height : 0);
  if (width > 0 && depth > 0) {
    return `${formatNumber(width, digits)} × ${formatNumber(depth, digits)}`;
  }

  const area = Number(room && room.area);
  return Number.isFinite(area) ? `${formatNumber(area, 1)} m²` : "";
}

function roomCategoryClass(room) {
  const type = String(room && (room.roomType || room.type || "")).toLowerCase();
  if (type.includes("bed")) {
    return "room-bedroom";
  }
  if (type.includes("bath") || type.includes("wc")) {
    return "room-bathroom";
  }
  if (type.includes("kitchen")) {
    return "room-kitchen";
  }
  if (type.includes("living") || type.includes("dining")) {
    return "room-living";
  }
  if (type.includes("balcony") || type.includes("terrace")) {
    return "room-balcony";
  }
  if (type.includes("utility") || type.includes("storage") || type.includes("store") ||
    type.includes("laundry") || type.includes("pooja") || type.includes("puja") ||
    type.includes("prayer") || type.includes("foyer")) {
    return "room-service";
  }
  return "room-general";
}

function safeClassToken(value) {
  return String(value || "item").toLowerCase().replace(/[^a-z0-9_-]+/g, "-");
}

function selectableAttributes(kind, id) {
  return {
    "data-select-kind": kind,
    "data-select-id": id == null ? "" : String(id)
  };
}

function selectableClass(baseClass, kind, id) {
  return `${baseClass}${isSelection(kind, id) ? " selected-element" : ""}`;
}

function isSelection(kind, id) {
  return Boolean(state.selection && state.selection.kind === kind && state.selection.id === String(id || ""));
}

function clearSvg() {
  while (els.planSvg.firstChild) {
    els.planSvg.removeChild(els.planSvg.firstChild);
  }
}

function polygonEl(points, className, attributes = {}) {
  return svgEl("polygon", {
    class: className,
    points: (points || []).map((p) => `${p.x},${p.y}`).join(" "),
    ...attributes
  });
}

function rectEl(x, y, width, height, className, attributes = {}) {
  return svgEl("rect", {
    class: className,
    x: round(x),
    y: round(y),
    width: round(width),
    height: round(height),
    ...attributes
  });
}

function lineEl(start, end, className, attributes = {}) {
  return svgEl("line", {
    class: className,
    x1: round(start.x),
    y1: round(start.y),
    x2: round(end.x),
    y2: round(end.y),
    ...attributes
  });
}

function svgEl(name, attributes) {
  const element = document.createElementNS("http://www.w3.org/2000/svg", name);
  Object.entries(attributes || {}).forEach(([key, value]) => element.setAttribute(key, value));
  return element;
}

function collectBounds(output, variant, input) {
  const points = [];
  if (input && input.floorplate && input.floorplate.outer && Array.isArray(input.floorplate.outer.points)) {
    points.push(...input.floorplate.outer.points);
  }
  if (input && Array.isArray(input.fixedElements)) {
    input.fixedElements.forEach((fixed) => {
      if (fixed.polygon && Array.isArray(fixed.polygon.points)) {
        points.push(...fixed.polygon.points);
      }
    });
  }
  if (variant) {
    ["units", "rooms", "corridors"].forEach((key) => {
      (variant[key] || []).forEach((item) => {
        if (item.polygon && Array.isArray(item.polygon.points)) {
          points.push(...item.polygon.points);
        }
      });
    });
  }
  if (output && output.metadata && output.metadata.floorplate && output.metadata.floorplate.bounds) {
    const b = output.metadata.floorplate.bounds;
    points.push({ x: b.minX, y: b.minY }, { x: b.maxX, y: b.maxY });
  }
  return boundsOfPoints(points);
}

function variantThumbnailSvg(variant, site) {
  const b = site && site.bounds;
  if (!b) {
    return "<svg></svg>";
  }
  const pad = Math.max(b.width, b.height) * 0.04;
  const viewBox = [b.minX - pad, -b.maxY - pad, b.width + pad * 2, b.height + pad * 2].map((v) => formatNumber(v, 2)).join(" ");
  const parts = [];
  (site.floorplate || []).forEach((p) => parts.push(thumbPolygon(p.points, "thumb-boundary")));
  (variant.rooms || []).forEach((r) => parts.push(thumbPolygon(r.polygon.points, "thumb-room")));
  (variant.corridors || []).forEach((c) => parts.push(thumbPolygon(c.polygon.points, "thumb-corridor")));
  (variant.units || []).forEach((u) => parts.push(thumbPolygon(u.polygon.points, "thumb-unit")));
  (site.cores || []).forEach((core) => (core.polygons || []).forEach((p) => parts.push(thumbPolygon(p.points, "thumb-core"))));
  return `<svg viewBox="${viewBox}" preserveAspectRatio="xMidYMid meet" aria-hidden="true"><g transform="scale(1,-1)">${parts.join("")}</g></svg>`;
}

function thumbPolygon(points, className) {
  return `<polygon class="${escapeHtml(className)}" points="${(points || []).map((point) => `${point.x},${point.y}`).join(" ")}"></polygon>`;
}

function aggregateUnits(units) {
  const buckets = new Map();
  (units || []).forEach((unit) => {
    const type = unit.type || "unit";
    if (!buckets.has(type)) {
      buckets.set(type, { type, count: 0, totalArea: 0, minArea: Number.POSITIVE_INFINITY, maxArea: 0 });
    }
    const row = buckets.get(type);
    const area = Number(unit.area);
    row.count += 1;
    if (Number.isFinite(area)) {
      row.totalArea += area;
      row.minArea = Math.min(row.minArea, area);
      row.maxArea = Math.max(row.maxArea, area);
    }
  });

  return Array.from(buckets.values())
    .map((row) => ({
      ...row,
      minArea: Number.isFinite(row.minArea) ? row.minArea : 0,
      averageArea: row.count ? row.totalArea / row.count : 0
    }))
    .sort((a, b) => unitTypeSort(a.type) - unitTypeSort(b.type) || a.type.localeCompare(b.type));
}

function unitMixSummary(units) {
  const rows = aggregateUnits(units);
  return rows.map((row) => `${row.count} ${shortUnitType(row.type)}`).join(", ");
}

function countBy(items, selector) {
  return (items || []).reduce((result, item) => {
    const key = selector(item);
    result[key] = (result[key] || 0) + 1;
    return result;
  }, {});
}

function countOf(value) {
  return Array.isArray(value) ? value.length : 0;
}

function unitTypeSort(type) {
  const order = { studio: 1, one_bed: 2, two_bed: 3, three_bed: 4, four_bed: 5 };
  return order[String(type || "").toLowerCase()] || 99;
}

function friendlyStatus(value) {
  switch (String(value || "").toLowerCase()) {
    case "succeeded":
      return "Succeeded";
    case "valid":
      return "Valid";
    case "invalid":
      return "Needs fixes";
    case "partial":
      return "Needs attention";
    case "failed":
      return "Failed";
    case "invalid_input":
      return "Input error";
    case "ready":
      return "Ready";
    default:
      return titleCase(value || "ready");
  }
}

function friendlySeverity(value) {
  const severity = String(value || "info").toLowerCase();
  if (severity === "error") {
    return "Blocking";
  }
  if (severity === "warning") {
    return "Review";
  }
  return titleCase(severity);
}

function friendlyDiagnosticMessage(diagnostic) {
  const message = diagnostic.message || diagnostic.reason || "Review this item before export.";
  const severity = String(diagnostic.severity || "").toLowerCase();
  if (severity === "error") {
    return `${message} This is blocking export-ready confidence.`;
  }
  if (severity === "warning") {
    return `${message} Review it, but the plan can still be inspected.`;
  }
  return message;
}

function friendlyCheckReason(check) {
  const reason = check.reason || "Validation check did not pass.";
  const severity = String(check.severity || "").toLowerCase();
  return severity === "error"
    ? `${reason} Fix this before relying on the variant.`
    : `${reason} Treat this as a review note.`;
}

function svgStyleElement() {
  const style = document.createElementNS("http://www.w3.org/2000/svg", "style");
  style.textContent = planDrawingCss();
  return style;
}

// The drawing's ink: one warm-graphite hue at four strengths, solid wall poché, line-work fixtures,
// white window breaks. Used by the live canvas and by SVG export, so both always match.
function planDrawingCss() {
  // Self-contained styles so the exported drawing is byte-for-byte the live
  // ink rendering: one warm-graphite hue at four strengths, solid wall poché,
  // line-work fixtures, white window breaks. Custom properties are expanded
  // to literals because a standalone SVG has no app stylesheet to resolve
  // var() against. Strokes stay in model metres — correct for vector reuse.
  const ink900 = "#21262b";
  const ink700 = "rgba(33,38,43,0.72)";
  const ink500 = "rgba(33,38,43,0.5)";
  const ink300 = "rgba(33,38,43,0.3)";
  const ink150 = "rgba(33,38,43,0.15)";
  return `
    text{font-family:ui-sans-serif,system-ui,-apple-system,'Segoe UI',Roboto,Helvetica,Arial,sans-serif}
    .plan-sheet{fill:#ffffff;stroke:rgba(33,38,43,0.07);stroke-width:0.02}
    .plan-sheet-shadow{fill:rgba(26,34,42,0.035);stroke:none}
    .boundary{fill:#ffffff;stroke:${ink900};stroke-width:0.3;paint-order:stroke fill}
    .fixed{fill:#2c3338;stroke:none}
    .core-label{fill:rgba(255,255,255,0.85);font-weight:750;letter-spacing:0.22em}
    .corridor{fill:#f0f0ed;stroke:none}
    .unit,.unit-one_bed,.unit-two_bed{fill:none;stroke:${ink150};stroke-width:0.05}
    .spatial-graph-edge{fill:none;stroke:rgba(42,91,173,0.65);stroke-width:0.06}
    .spatial-graph-node{fill:#2a5bad;stroke:#fff;stroke-width:0.045}
    .spatial-graph-node.graph-corridor,.spatial-graph-node.graph-core{fill:#d34f39}
    .grid-line{fill:none;stroke:rgba(250,100,0,0.3);stroke-width:0.035}
    .grid-line-major{stroke:rgba(194,65,12,0.62);stroke-width:0.055}
    .room{fill:#ffffff;stroke:${ink150};stroke-width:0.04}
    .room-bedroom{fill:#f8f5ef}
    .room-bathroom{fill:#f0f4f5}
    .room-kitchen{fill:#f3f5f0}
    .room-living{fill:#faf6ee}
    .room-balcony{fill:#f3f6f1}
    .room-service,.room-general{fill:#f4f4f2}
    .wall{fill:${ink900};stroke:none}
    .wall-exterior,.wall-core,.wall-unit_demising,.wall-corridor{fill:#1a1f24}
    .wall-backdrop{fill:none;stroke:#ffffff}
    .window-break{fill:#ffffff;stroke:none}
    .window-frame{fill:none;stroke:${ink900};stroke-width:0.04}
    .window-mullion{fill:none;stroke:${ink500};stroke-width:0.025}
    .window-jamb{fill:none;stroke:${ink900};stroke-width:0.055}
    .fixture{fill:#ffffff;stroke:${ink500};stroke-width:0.035;stroke-linecap:round;stroke-linejoin:round}
    .fixture-rug{fill:rgba(33,38,43,0.04);stroke:none}
    .fixture-bed{fill:#ffffff;stroke:${ink700};stroke-width:0.04}
    .fixture-headboard{fill:#f2f1ee;stroke:${ink500}}
    .fixture-pillow{fill:#ffffff;stroke:${ink300};stroke-width:0.028}
    .fixture-sink,.fixture-toilet,.fixture-wc{fill:#ffffff;stroke:${ink700};stroke-width:0.038}
    .fixture-nightstand,.fixture-wardrobe,.fixture-counter{fill:#fafaf8;stroke:${ink500}}
    .fixture-appliance,.fixture-stove,.fixture-fridge{fill:#ffffff;stroke:${ink700};stroke-width:0.038}
    .fixture-table{fill:#ffffff;stroke:${ink500}}
    .fixture-chair,.fixture-sofa{fill:#ffffff;stroke:${ink700};stroke-width:0.04}
    .fixture-tv{fill:#f2f1ee;stroke:${ink500}}
    .fixture-bath,.fixture-shower{fill:#ffffff;stroke:${ink700};stroke-width:0.04}
    .fixture-plant{fill:none;stroke:${ink300};stroke-width:0.03}
    .fixture-burner{fill:none;stroke:${ink500};stroke-width:0.03}
    .fixture-detail{fill:none;stroke:${ink300};stroke-width:0.03;stroke-linecap:round}
    .door-gap{stroke:#ffffff;stroke-linecap:butt}
    .door-leaf{fill:none;stroke:${ink900};stroke-width:0.045;stroke-linecap:square}
    .door-swing{fill:none;stroke:${ink300};stroke-width:0.028}
    .door-marker{fill:${ink500};stroke:#fff;stroke-width:0.02}
    .entry-marker{fill:${ink700};stroke:rgba(255,255,255,0.86);stroke-width:0.02}
    .corridor-centerline{fill:none;stroke:${ink300};stroke-width:0.045;stroke-dasharray:0.42 0.28;stroke-linecap:round}
    .svg-label{fill:${ink900};paint-order:stroke;stroke:rgba(255,255,255,0.85);stroke-width:0.09;stroke-linejoin:round}
    .unit-label{fill:${ink300};stroke:rgba(255,255,255,0.6);stroke-width:0.06;font-weight:800}
    .room-label{fill:${ink900};stroke:rgba(255,255,255,0.92);stroke-width:0.1;font-weight:650;letter-spacing:0.07em}
    .room-label-meta{fill:${ink500};font-weight:560;letter-spacing:0.02em}
    .dimension-line,.dimension-tick{fill:none;stroke:${ink300};stroke-width:0.04}
    .dimension-tick{stroke:${ink500}}
    .dimension-witness{fill:none;stroke:${ink150};stroke-width:0.03}
    .dimension-label{fill:${ink700};paint-order:stroke;stroke:rgba(244,247,248,0.94);stroke-width:0.14}
    .dimension-label{stroke-linejoin:round;font-weight:680;letter-spacing:0.04em}
    .scale-bar-line,.scale-bar-tick{stroke:${ink500};stroke-width:0.05;stroke-linecap:square}
    .scale-bar-label{fill:#26313b;paint-order:stroke;stroke:rgba(248,250,251,0.92);stroke-width:0.14;stroke-linejoin:round;font-weight:800}
    .north-arrow-needle{fill:rgba(27,36,48,0.82);stroke:rgba(255,255,255,0.85);stroke-width:0.02}
    .north-arrow-label{fill:rgba(27,36,48,0.78);paint-order:stroke;stroke:rgba(244,247,248,0.9);stroke-width:0.12;stroke-linejoin:round;font-weight:850}
    .wet-tile-line{fill:none;stroke:${ink150};stroke-width:0.014}
    .floor-tile{fill:url(#wetTile);stroke:none}
    .circ-spine{stroke:#fa6400;stroke-width:0.16;stroke-dasharray:0.5 0.32;stroke-linecap:round;fill:none;opacity:0.9}
    .circ-flow{stroke:#fa6400;stroke-width:0.085;stroke-dasharray:0.3 0.22;stroke-linecap:round;stroke-linejoin:round;fill:none;opacity:0.95}
    .circ-entry-flow{stroke-width:0.14;stroke-dasharray:none}
    .circ-spine-arrow{stroke-dasharray:none;stroke-width:0.12}
    .circ-arrow-head{fill:#fa6400}
    .circ-door-dot{fill:#fff;stroke:#fa6400;stroke-width:0.06}
    .circ-entry-dot{fill:#fa6400;stroke:#fff;stroke-width:0.06}
  `;
}

function downloadText(fileName, text, mimeType = "application/json") {
  const blob = new Blob([text], { type: mimeType });
  const link = document.createElement("a");
  link.href = URL.createObjectURL(blob);
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(link.href);
}

function boundsOfPoints(points) {
  const valid = (points || []).filter((p) => Number.isFinite(Number(p.x)) && Number.isFinite(Number(p.y)));
  if (valid.length === 0) {
    return null;
  }
  const xs = valid.map((p) => Number(p.x));
  const ys = valid.map((p) => Number(p.y));
  const minX = Math.min(...xs);
  const maxX = Math.max(...xs);
  const minY = Math.min(...ys);
  const maxY = Math.max(...ys);
  return { minX, minY, maxX, maxY, width: maxX - minX, height: maxY - minY };
}

function polygonArea(points) {
  const valid = (points || []).filter((p) => Number.isFinite(Number(p.x)) && Number.isFinite(Number(p.y)));
  if (valid.length < 3) {
    return 0;
  }

  const sum = valid.reduce((total, point, index) => {
    const next = valid[(index + 1) % valid.length];
    return total + Number(point.x) * Number(next.y) - Number(next.x) * Number(point.y);
  }, 0);
  return Math.abs(sum) / 2;
}

function round(value) {
  return Math.round(Number(value) * 1000) / 1000;
}

function clamp(value, min, max) {
  return Math.min(max, Math.max(min, value));
}

function clone(value) {
  return JSON.parse(JSON.stringify(value || {}));
}

function formatNumber(value, digits) {
  if (!Number.isFinite(Number(value))) {
    return "-";
  }
  return Number(value).toFixed(digits);
}

function formatPercent(value, digits) {
  if (!Number.isFinite(Number(value))) {
    return "-";
  }
  return `${(Number(value) * 100).toFixed(digits)}%`;
}

function firstLine(value) {
  return String(value || "").split(/\r?\n/)[0];
}

function labelText(text) {
  return String(text || "").replace(/\s+\d+(\.\d+)?\s*m(?:2|²)$/i, "");
}

function humanizeCode(value) {
  return String(value || "")
    .replace(/^input\./, "")
    .replace(/^validation\./, "")
    .replace(/^geometry\./, "")
    .replaceAll("_", " ")
    .replaceAll(".", " ")
    .replace(/\b\w/g, (letter) => letter.toUpperCase());
}

function displayUnitType(value) {
  return humanizeCode(value || "unit");
}

function shortUnitType(value) {
  switch (String(value || "").toLowerCase()) {
    case "studio":
      return "Studio";
    case "one_bed":
      return "1-Bed";
    case "two_bed":
      return "2-Bed";
    case "three_bed":
      return "3-Bed";
    case "four_bed":
      return "4-Bed";
    default:
      return displayUnitType(value);
  }
}

function titleCase(value) {
  return humanizeCode(String(value || "").replaceAll("-", " "));
}

function escapeHtml(value) {
  return String(value)
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

function intervalOverlap(aLo, aHi, bLo, bHi) {
  return Math.min(aHi, bHi) - Math.max(aLo, bLo);
}

