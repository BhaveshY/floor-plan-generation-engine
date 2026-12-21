"use strict";

// Furniture footprints are in metres, with each item's back against local
// y=0. The drawing and the 3D model use the same positions and orientation.
// These are illustrative fit checks, not a clearance or accessibility rating.
function dwellingFit(room, variant) {
  const b = room.bounds;
  const items = [];
  const reserved = [];
  const windows = [];
  const pad = 0.14;
  const width = b.maxX - b.minX;
  const height = b.maxY - b.minY;
  const cx = (b.maxX + b.minX) / 2;
  const cy = (b.maxY + b.minY) / 2;
  const centered = (x, y, w, h) => ({ x0: x - w / 2, x1: x + w / 2, y0: y - h / 2, y1: y + h / 2 });
  const collide = (a, c, gap = 0.03) => a.x1 + gap > c.x0 && a.x0 < c.x1 + gap && a.y1 + gap > c.y0 && a.y0 < c.y1 + gap;

  for (const opening of [...(variant.doorsOpenings || []), ...(variant.windows || [])]) {
    const glass = Boolean(opening.roomId);
    if (glass ? opening.roomId !== room.id : !opening.connectsSpaces.includes(room.id)) { continue; }
    const wall = variant.walls.find((w) => w.id === opening.hostWall)?.centerline;
    if (!wall) { continue; }
    const { x, y } = opening.location;
    const run = opening.width + (glass ? 0 : 0.18);
    const depth = glass ? 0.22 : opening.kind === "passage" ? 0.8 : Math.max(0.85, opening.width + 0.1);
    const vertical = Math.abs(wall.start.x - wall.end.x) < 0.001;
    const area = vertical
      ? centered(x + Math.sign(cx - x) * depth / 2, y, depth, run)
      : centered(x, y + Math.sign(cy - y) * depth / 2, run, depth);
    area.passage = opening.kind === "passage";
    (glass ? windows : reserved).push(area);
  }

  const fits = (rect, tall = false, gap = 0.05) =>
    rect.x0 >= b.minX + pad - 0.001 && rect.x1 <= b.maxX - pad + 0.001 &&
    rect.y0 >= b.minY + pad - 0.001 && rect.y1 <= b.maxY - pad + 0.001 &&
    !items.some((item) => collide(rect, item, gap)) && !reserved.some((area) => collide(rect, area)) &&
    !(tall && windows.some((window) => collide(rect, window)));

  // Look for a free stretch of wall. Try both ends and the centre before
  // reducing the size. Tall storage must never cover an exterior opening.
  const place = (kind, widths, depth, options = {}) => {
    const { inset = 0, front = 0, tall = false, centered: preferCenter = true, avoidGlass = false } = options;
    let best = null;
    for (const w of widths) {
      for (let side = 0; side < 4; side++) {
        const run = side % 2 ? height : width;
        const across = side % 2 ? width : height;
        const spare = run - w - pad * 2;
        if (spare < -0.0001 || across < depth + inset + front + pad * 2) { continue; }
        for (const fraction of [0.5, 0, 1, 0.25, 0.75]) {
          const u = pad + w / 2 + spare * fraction;
          const v = pad + inset + depth / 2;
          const x = [b.minX + u, b.maxX - v, b.maxX - u, b.minX + v][side];
          const y = [b.minY + v, b.minY + u, b.maxY - v, b.maxY - u][side];
          const rect = centered(x, y, side % 2 ? depth : w, side % 2 ? w : depth);
          if (!fits(rect, tall)) { continue; }
          const area = {
            ...rect, kind, w, d: depth, side, x, y,
            angle: 90 * side
          };
          const clearance = localFootprint(area, 0, depth, w, front);
          if (front && items.some((item) => collide(item, clearance))) { continue; }
          const glass = windows.some((window) => collide(rect, window));
          const centerBias = Math.abs(0.5 - fraction) * (preferCenter ? -0.8 : 0.4);
          const score = -widths.indexOf(w) * 2 + centerBias + Math.min(across - depth, 1.8) * 0.22 - (glass && avoidGlass ? 1 : 0);
          if (!best || score > best.score) { best = { ...area, score }; }
        }
      }
    }
    if (best) { items.push(best); }
    return best;
  };
  const accessory = (base, kind, u, v, w, d) => {
    if (!base) { return; }
    const rect = localFootprint(base, u, v, w, d);
    if (!fits(rect)) { return; }
    items.push({ ...rect, kind, w, d, x: (rect.x0 + rect.x1) / 2, y: (rect.y0 + rect.y1) / 2, side: base.side, angle: base.angle });
  };
  const bed = () => {
    const base = place("bed", [1.6, 1.4, 1.2, 0.95], 2.02, { front: 0.25, avoidGlass: true });
    if (!base) { return; }
    accessory(base, "nightstand", -0.48, 0.04, 0.38, 0.38);
    accessory(base, "nightstand", base.w + 0.1, 0.04, 0.38, 0.38);
    place("wardrobe", [1.8, 1.5, 1.2, 0.9], 0.58, { tall: true, front: 0.6 });
  };
  const lounge = () => {
    const sofa = place("sofa", [2.4, 2, 1.65], 0.88, { inset: 0.18, front: 1.05 });
    if (sofa) { accessory(sofa, "table", (sofa.w - 1.05) / 2, 1.32, 1.05, 0.57); }
  };
  const dining = () => {
    const table = place("dining", [1.55, 1.28], 0.82, { inset: 0.93, front: 0.68 });
    if (table) {
      for (const u of [0.1, table.w - 0.55]) {
        accessory(table, "chair", u, -0.53, 0.45, 0.43);
        accessory(table, "chair", u, table.d + 0.1, 0.45, 0.43);
      }
    }
  };

  switch (room.roomType) {
    case "bedroom": bed(); break;
    case "living_sleeping": bed(); lounge(); break;
    case "living":
      lounge();
      if (width * height >= 20 && !variant.rooms.some((r) => r.roomType === "dining")) { dining(); }
      break;
    case "dining": dining(); break;
    case "guest_wc": case "bathroom":
      if (room.roomType === "bathroom") { place("shower", [0.93, 0.85], 0.9, { centered: false }); }
      place("wc", [0.64], 0.71, { centered: false, front: 0.45 });
      if (!place("basin", [0.78, 0.59, 0.5], 0.46, { front: 0.45 })) {
        place("basin", [0.44, 0.38, 0.35], 0.33, { front: 0.36, centered: false });
      }
      break;
    case "kitchen":
      place("kitchen", [3.6, 3.2, 2.8, 2.4, 2, 1.7], 0.65, { front: 0.9 });
      break;
    case "study": {
      const desk = place("desk", [1.55, 1.25, 1], 0.7, { front: 0.78 });
      if (desk) { accessory(desk, "chair", desk.w / 2 - 0.24, 0.85, 0.48, 0.47); }
      break;
    }
    case "utility": case "store": case "storage": case "laundry":
      place("wardrobe", [2.2, 1.6, 1.1, 0.7], 0.55, { tall: true });
      break;
  }
  return { items, reserved };
}

function localFootprint(base, u, v, width, depth) {
  const x = u - base.w / 2 + width / 2;
  const y = v - base.d / 2 + depth / 2;
  const cx = base.x + [x, -y, -x, y][base.side];
  const cy = base.y + [y, x, -y, -x][base.side];
  const dx = (base.side % 2 ? depth : width) / 2;
  const dy = (base.side % 2 ? width : depth) / 2;
  return { x0: cx - dx, y0: cy - dy, x1: cx + dx, y1: cy + dy };
}

// Place labels in model space so the screen, SVG and printed sheet agree.
// Try the largest type first. In a tight room, drop the secondary area line
// before obscuring a fixture or the swing of a door.
function dwellingLabelPosition(room, fit, name, size, showArea) {
  const b = room.bounds;
  const cx = (b.maxX + b.minX) / 2;
  const cy = (b.maxY + b.minY) / 2;
  const obstacles = [...fit.items, ...fit.reserved.filter((area) => !area.passage)];
  let best = null;
  for (const meta of showArea ? [true, false] : [false]) {
    for (const scale of [1, 0.9, 0.8, 0.7]) {
      const font = size * scale;
      const titleWidth = name.length * font * 0.69;
      const halfWidth = Math.max(titleWidth / 2, meta ? font * 1.75 : 0) + 0.07;
      const halfHeight = font * (meta ? 1.12 : 0.48) + 0.07;
      const rangeX = Math.max(0, (b.maxX - b.minX) / 2 - halfWidth - 0.11);
      const rangeY = Math.max(0, (b.maxY - b.minY) / 2 - halfHeight - 0.11);
      // The centre or an obstacle boundary always gives a nearest feasible
      // coordinate. Include both sides when the drawing is very crowded.
      const positions = (c, range, half, axis) => {
        const values = new Set([c, c - range, c + range]);
        for (const item of obstacles) {
          for (const v of [item[axis + "0"] - half, item[axis + "1"] + half]) {
            if (Math.abs(v - c) <= range) { values.add(v); }
          }
        }
        return values;
      };
      const xs = positions(cx, rangeX, halfWidth, "x");
      const ys = positions(cy, rangeY, halfHeight, "y");
      for (const x of xs) {
        for (const y of ys) {
          let cost = Math.hypot(x - cx, y - cy) * 0.25 + 2.7 * (1 - scale) + (showArea && !meta ? 0.52 : 0);
          for (const item of obstacles) {
            const dx = Math.min(x + halfWidth, item.x1) - Math.max(x - halfWidth, item.x0);
            const dy = Math.min(y + halfHeight, item.y1) - Math.max(y - halfHeight, item.y0);
            if (dx > 0.00001 && dy > 0.00001) { cost += 2 + 20 * dx * dy; }
          }
          if (!best || cost < best.cost) {
            best = { x, y: y + (meta ? font * 0.58 : 0), font, titleWidth, meta, cost };
          }
        }
      }
    }
  }
  return best;
}

function drawDwellingFit(group, fit) {
  for (const piece of fit.items) {
    const { w, d } = piece;
    const g = svgEl("g", {
      "data-piece": piece.kind,
      transform: `translate(${piece.x} ${piece.y}) rotate(${piece.angle}) translate(${-w / 2} ${-d / 2})`
    });
    const box = (name, radius = 0.045) => appendFixtureRect(g, 0, 0, w, d, "fixture-" + name, roundedAttr(radius));
    switch (piece.kind) {
      case "bed": {
        box("bed", 0.07);
        appendFixtureRect(g, 0, 0, w, 0.11, "fixture-headboard");
        const count = w >= 1.35 ? 2 : 1;
        for (let i = 0; i < count; i++) {
          appendFixtureRect(g, i * w / count + 0.09, 0.17, w / count - 0.18, 0.36, "fixture-pillow", roundedAttr(0.055));
        }
        appendFixtureLine(g, 0, 0.68, w, 0.68);
        appendFixtureLine(g, 0, 0.77, w, 0.77);
        break;
      }
      case "wardrobe":
        box("wardrobe", 0.01);
        appendDoorSplits(g, 0, 0, w, d, true, Math.max(2, Math.round(w / 0.6)));
        appendFixtureLine(g, 0, 0.07, w, 0.07);
        break;
      case "sofa":
        appendSofa(g, 0, 0, w, d, true);
        appendFixtureLine(g, 0, 0.24, w, 0.24);
        break;
      case "kitchen":
        box("counter", 0.01);
        appendDoubleSink(g, 0.12, 0.085, 0.54, 0.48, true);
        appendHob(g, w - 0.73, 0.055, 0.59, 0.54);
        if (w >= 2.8) { appendFixtureLine(g, 0.8, 0, 0.8, d); }
        break;
      case "shower": appendShower(g, 0, 0, w, d); break;
      case "wc": appendToilet(g, (w - d) / 2, 0, d); break;
      case "basin": appendBasin(g, 0, 0, w, d); break;
      case "chair":
        box("chair", 0.08);
        appendFixtureLine(g, 0.03, 0.065, w - 0.03, 0.065);
        break;
      case "nightstand": box("nightstand"); break;
      default: box("table"); break;
    }
    group.appendChild(g);
  }
}

function dwellingModelFurniture(fit) {
  const boxes = [];
  for (const piece of fit.items) {
    const { w, d } = piece;
    const part = (x, y, width, depth, z0, z1, kind = "furniture") =>
      boxes.push({ ...localFootprint(piece, x, y, width, depth), z0, z1, kind });
    const base = (z, kind) => part(0, 0, w, d, 0.05, z, kind);
    switch (piece.kind) {
      case "bed":
        base(0.38, "joinery");
        part(0, 0.05, w, d - 0.05, 0.38, 0.57);
        part(0, 0, w, 0.09, 0.38, 0.93, "joinery");
        for (let i = 0; i < (w >= 1.35 ? 2 : 1); i++) {
          const step = w >= 1.35 ? w / 2 : w;
          part(i * step + 0.08, 0.15, step - 0.16, 0.38, 0.57, 0.69);
        }
        part(0, 0.72, w, d - 0.72, 0.57, 0.62, "linen");
        break;
      case "sofa":
        base(0.42, "linen");
        part(0, 0, w, 0.19, 0.42, 0.86, "upholstery");
        for (const x of [0, w - 0.16]) { part(x, 0.19, 0.16, d - 0.19, 0.42, 0.68, "upholstery"); }
        for (let i = 0; i < 3; i++) {
          const step = (w - 0.32) / 3;
          part(0.17 + step * i, 0.19, step - 0.02, d - 0.19, 0.42, 0.52, "upholstery");
        }
        break;
      case "wardrobe": base(2.18, "joinery"); break;
      case "kitchen":
        base(0.84, "joinery");
        part(0, 0, w, d, 0.84, 0.91);
        part(0.12, 0.085, 0.54, 0.48, 0.91, 0.93, "metal");
        part(w - 0.73, 0.055, 0.59, 0.54, 0.91, 0.93, "metal");
        break;
      case "wc":
        part(0.1, 0, w - 0.2, d, 0.05, 0.43);
        part(0.1, 0, w - 0.2, 0.18, 0.43, 0.83);
        break;
      case "basin": base(0.84); break;
      case "shower": base(0.13); break;
      case "nightstand": base(0.55, "joinery"); break;
      default: {
        const h = piece.kind === "chair" ? 0.47 : piece.kind === "table" ? 0.39 : 0.77;
        for (const x of [0.04, w - 0.1]) {
          for (const y of [0.04, d - 0.1]) { part(x, y, 0.06, 0.06, 0.05, h - 0.06, "joinery"); }
        }
        part(0, 0, w, d, h - 0.06, h, "joinery");
      }
    }
  }
  return boxes;
}
