"use strict";

// The outer SVG uses paper millimetres. The inner drawing stays in model
// metres so its scale is independent of viewport, zoom, DPR and device size.
function printPlanSheet(output) {
  const variant = selectedVariant(output);
  if (!variant || state.busy || state.previewStale || state.inputDirty || !planTrustState(variant).validationPassed) {
    setStatus("Run checks on the current plan before printing.");
    return;
  }
  if (state.input.project.units?.toLowerCase() !== "m") {
    setStatus("A scaled sheet requires project units in metres.");
    return;
  }
  const previous = {
    viewMode: state.viewMode, labelsVisible: state.labelsVisible, graphVisible: state.graphVisible, selection: state.selection, editMode: state.editMode
  };
  let sheet;
  try {
    Object.assign(state, { viewMode: "plan", labelsVisible: true, graphVisible: false, selection: null, editMode: false });
    renderPreview(output);
    sheet = createPlanSheet(drawingSvg(), output, variant);
  } finally {
    Object.assign(state, previous);
    renderPreview(output);
  }

  // Isolate the SVG's embedded fonts and inks from the live studio.
  document.getElementById("printSheet")?.remove();
  const host = document.createElement("section");
  host.id = "printSheet";
  const root = host.attachShadow({ mode: "open" });
  const ink = new CSSStyleSheet();
  ink.replaceSync(sheet.querySelector("style").textContent);
  sheet.querySelector("style").remove();
  root.adoptedStyleSheets = [ink];
  root.appendChild(sheet);
  document.body.appendChild(host);
  window.addEventListener("afterprint", () => host.remove(), { once: true });
  window.print();
}

function createPlanSheet(plan, output, variant) {
  const floor = output.metadata.floorplate;
  const bounds = floor.bounds;
  const scales = [20, 25, 50, 75, 100, 150, 200, 250, 500, 1000, 1500, 2000, 2500, 5000];
  const scale = scales.find((s) => bounds.width * 1000 / s <= 249 && bounds.height * 1000 / s <= 218)
    || Math.ceil(Math.max(bounds.width, bounds.height) * 5);
  const factor = 1000 / scale;
  const width = bounds.width * factor;
  const height = bounds.height * factor;
  const x = 162 - width / 2;
  const y = 148.5 - height / 2;
  const ink = "#20272d";
  const muted = "#4d606c";
  const fine = "#b5bfc5";
  const sheet = svgEl("svg", {
    viewBox: "0 0 420 297", width: "420mm", height: "297mm", fill: ink,
    "font-family": "system-ui, sans-serif", "font-variant-numeric": "tabular-nums"
  });
  const line = (x1, y1, x2, y2, stroke = ink, weight = 0.26) =>
    sheet.appendChild(svgEl("line", { x1, y1, x2, y2, stroke, "stroke-width": weight }));
  const label = (tx, ty, value, size = 3, weight = 500, fill = ink, anchor = "start") => {
    const node = svgEl("text", { x: tx, y: ty, fill, "text-anchor": anchor, "font-size": size, "font-weight": weight });
    node.textContent = value;
    sheet.appendChild(node);
    return node;
  };
  const border = (a, b, w, h, fill = "none") =>
    sheet.appendChild(svgEl("rect", { x: a, y: b, width: w, height: h, fill, stroke: ink, "stroke-width": 0.35 }));
  border(10, 10, 400, 277);
  line(314, 10, 314, 287, ink, 0.35);
  plan.removeAttribute("id");
  plan.querySelectorAll(".plan-sheet, .plan-sheet-shadow, .north-arrow, .dimension-guides, .scale-bar").forEach((el) => el.remove());
  plan.setAttribute("viewBox", [bounds.minX, -bounds.maxY, bounds.width, bounds.height].join(" "));
  for (const [attr, value] of Object.entries({ x, y, width, height, overflow: "visible" })) plan.setAttribute(attr, value);
  sheet.appendChild(plan);

  // Dimension chains use the actual wall axes. Suppress the intermediate
  // chain if a label wouldn't fit between its two stations on paper.
  function dimension(vertical, edge, stations, side, offset) {
    const pos = edge + offset * side;
    const axis = (i) => vertical ? y + (bounds.maxY - i) * factor : x + (i - bounds.minX) * factor;
    const stroke = (a, b, c, d, color = muted, w = 0.2) => vertical ? line(b, a, d, c, color, w) : line(a, b, c, d, color, w);
    const ticks = [...new Set(stations.map(round))].sort((a, b) => a - b);
    if (ticks.length > 2 && ticks.some((v, i) => i && (v - ticks[i - 1]) * factor < 11)) return;
    stroke(axis(ticks[0]), pos, axis(ticks.at(-1)), pos);
    ticks.forEach((value, i) => {
      const along = axis(value);
      stroke(along, edge + side * 4, along, pos + side * 1.5, fine, 0.16);
      stroke(along - 1.1, pos + 1.1, along + 1.1, pos - 1.1, ink, 0.37);
      if (!i) return;
      const mid = (along + axis(ticks[i - 1])) / 2;
      const outside = pos + (side < 0 ? -1.4 : 3.8);
      const tx = vertical ? outside : mid;
      const ty = vertical ? mid : outside;
      const text = label(tx, ty, formatNumber(value - ticks[i - 1], 2), 3.1, 500, muted, "middle");
      if (vertical) text.setAttribute("transform", "rotate(-90 " + tx + " " + ty + ")");
    });
  }
  const horizontal = [bounds.minX, bounds.maxX];
  const vertical = [bounds.minY, bounds.maxY];
  dimension(false, y, horizontal, -1, 20);
  dimension(true, x, vertical, -1, 20);
  if (isDwellingInput(state.input)) {
    const stations = (key, a, b) => variant.rooms.filter((r) => Math.abs(r.bounds[key] - bounds[key]) < 0.001)
      .flatMap((r) => [r.bounds[a], r.bounds[b]]);
    for (const [side, dx, dy, sx, sy] of [[-1, x, y, "minX", "maxY"], [1, x + width, y + height, "maxX", "minY"]]) {
      const xs = stations(sy, "minX", "maxX");
      const ys = stations(sx, "minY", "maxY");
      if (xs.length > 2) dimension(false, dy, xs, side, 11);
      if (ys.length > 2) dimension(true, dx, ys, side, 11);
    }
  }

  label(25, 21, "N", 3.2, 700, ink, "middle");
  sheet.appendChild(svgEl("path", { d: "M25 23 L28 34 L25 31 L22 34 Z" }));
  const bar = niceScaleBarLength(49 / factor);
  const len = bar * factor;
  border(20, 273, len, 2);
  border(20, 273, len / 2, 2, ink);
  label(20, 280, "0", 2.8);
  label(20 + len, 280, formatNumber(bar, bar < 1 ? 1 : 0) + " m", 2.8, 500, ink, "end");

  const apartment = isDwellingInput(state.input);
  const number = output.variants.findIndex((v) => v.variantId === variant.variantId) + 1;
  sheet.appendChild(svgEl("rect", { x: 321, y: 17, width: 4, height: 4, fill: "#eb6100" }));
  label(328, 20.5, "EBA   /   DESIGN STUDY", 3.4, 740);
  label(403, 20.5, "A–01", 3.4, 650, muted, "end");
  const project = state.input.project.name || "Residential plan";
  let words = project.trim().replace(/\s+/g, " ");
  for (let row = 0; row < 2 && words; row++) {
    const limit = 22;
    const split = words.length > limit ? Math.max(words.lastIndexOf(" ", limit), 1) : words.length;
    const end = split < 6 && words.length > limit ? limit : split;
    const heading = row === 1 && end < words.length ? words.slice(0, end) + "…" : words.slice(0, end);
    const text = label(321, 34 + row * 7.3, heading, 5.5, 670);
    if (heading.length > 18) {
      text.setAttribute("textLength", "78");
      text.setAttribute("lengthAdjust", "spacingAndGlyphs");
    }
    words = words.slice(end).trim();
  }
  label(321, 51, apartment ? "Apartment plan" : "Residential floor", 3.5, 500, muted);
  label(403, 51, "Option " + String(number).padStart(2, "0"), 3.5, 650, ink, "end");
  line(314, 58, 410, 58);
  const metric = (ty, key, value) => {
    label(321, ty, key, 3.4, 500, muted);
    label(403, ty, value, 3.5, 670, ink, "end");
  };
  metric(69, "Gross area", formatNumber(floor.grossArea, 2) + " m²");
  if (apartment) {
    const hall = variant.rooms.filter((r) => ["foyer", "hall"].includes(r.roomType)).reduce((total, r) => total + r.area, 0);
    metric(78, "Circulation", formatNumber(hall, 2) + " m²");
  } else {
    metric(78, "Dwellings", variant.units.length);
  }
  line(314, 86, 410, 86);
  const schedule = apartment ? variant.rooms : variant.units;
  const grouped = schedule.length > 17;
  label(321, 97, apartment ? "ROOM SCHEDULE" : "UNIT SCHEDULE", 3, 720);
  label(382, 97, grouped ? "Count" : "W × D   (m)", 2.9, 600, muted, "end");
  label(403, 97, "m²", 3, 600, muted, "end");
  const names = new Map(Array.from(plan.querySelectorAll(".room-label[data-room-ref]")).map((e) =>
    [e.getAttribute("data-room-ref"), e.querySelector("tspan")?.textContent]));
  const rows = new Map();
  schedule.forEach((s) => {
    const kind = apartment ? s.roomType : s.type;
    const key = grouped ? kind : s.id;
    const name = (!grouped && names.get(s.id)) || displayUnitType(kind).toUpperCase();
    const box = boundsOfPoints(s.polygon.points);
    const row = rows.get(key) || { name, count: 0, area: 0, dimensions: formatNumber(box.width, 2) + " × " + formatNumber(box.height, 2) };
    row.area += s.area;
    row.count++;
    rows.set(key, row);
  });
  const spacing = Math.min(9, 130 / rows.size);
  let ty = 101;
  for (const row of rows.values()) {
    line(321, ty, 403, ty, fine, 0.18);
    ty += spacing;
    label(321, ty - spacing * 0.35, row.name.slice(0, 20), 2.9, 650);
    label(382, ty - spacing * 0.35, grouped ? row.count : row.dimensions, 3, 500, muted, "end");
    label(403, ty - spacing * 0.35, formatNumber(row.area, 2), 3.15, 620, ink, "end");
  }
  line(314, 239, 410, 239);
  label(321, 249, "Dimensions follow wall axes. Areas are nominal.", 3, 500, muted);
  label(321, 255, "For design review only. Verify before use.", 3, 500, muted);
  line(314, 263, 410, 263);
  label(321, 273, "SCALE AT A3", 2.9, 680, muted);
  label(321, 281, "1 : " + scale, 4.7, 660);
  label(403, 273, "PRINT SIZE", 2.9, 680, muted, "end");
  label(403, 281, "100%", 4.7, 660, ink, "end");
  return sheet;
}
