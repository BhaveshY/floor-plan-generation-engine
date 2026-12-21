// Optional, offline browser test. Start the studio on 5127 and install Playwright + Chromium first.
// The generated downloads can be independently read back with scripts/check-exchange.py.
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { chromium } = require("playwright");

const url = process.env.FP_TEST_URL || "http://127.0.0.1:5127/index.html";
const directory = path.resolve(process.argv[2] || "outputs/qa");
const file = (name) => path.join(directory, name);
const read = (name) => JSON.parse(fs.readFileSync(file(name), "utf8"));
const rooms = (plan, kind) => plan.rooms.filter((r) => r.roomType === kind);
const sum = (items) => items.reduce((area, item) => area + item.area, 0);
const near = (a, b, delta = 0.001) => assert.ok(Math.abs(a - b) <= delta, a + " vs " + b);
const offsets = (a, b, p) => {
  const dx = Math.max(0, Math.min(a.x, b.x) - p.x, p.x - Math.max(a.x, b.x));
  const dy = Math.max(0, Math.min(a.y, b.y) - p.y, p.y - Math.max(a.y, b.y));
  return Math.hypot(dx, dy);
};

function inspect(plan, core) {
  const axes = new Map();
  for (const wall of plan.walls) {
    const { start, end } = wall.centerline;
    assert.ok(start.x === end.x || start.y === end.y, wall.id);
    axes.set(wall.id, [start, end]);
  }
  for (const opening of [...plan.doorsOpenings, ...(plan.windows || [])]) {
    const axis = axes.get(opening.hostWall);
    assert.ok(axis && offsets(...axis, opening.location) < 0.0001, opening.id);
  }
  for (const unit of plan.units) {
    near(unit.area, sum(plan.rooms.filter((r) => r.unitId === unit.id)));
  }
  for (const item of [...plan.rooms, ...plan.units, ...plan.corridors]) {
    const ring = item.polygon.points;
    assert.deepEqual(ring[0], ring.at(-1), item.id + " ring");
    if (core) {
      // The rectangular-core fixture consists of rectangular units and rooms.
      const limits = (points, axis) => [Math.min(...points.map((p) => p[axis])), Math.max(...points.map((p) => p[axis]))];
      assert.ok(["x", "y"].some((axis) => {
        const a = limits(ring, axis);
        const b = limits(core.polygon.points, axis);
        return a[1] <= b[0] + 1e-6 || b[1] <= a[0] + 1e-6;
      }), item.id + " overlaps the core");
    }
  }
}

async function exercise(browser) {
  fs.mkdirSync(directory, { recursive: true });
  const errors = [];
  const page = await browser.newPage({ viewport: { width: 1512, height: 940 }, deviceScaleFactor: 1 });
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("response", (response) => {
    if (response.status() >= 500) errors.push(response.url());
  });
  page.setDefaultTimeout(15000);
  const shot = (name) => page.screenshot({ path: file(name + ".png"), animations: "disabled" });
  const wait = () => page.waitForFunction(() => !state.busy && !state.inputDirty && !els.layoutModeSelect.disabled && !!state.response);
  const plan = () => page.evaluate(() => selectedVariant(currentVisualOutput()));
  const trust = () => page.evaluate(() => planTrustState(selectedVariantRaw(currentVisualOutput())));
  const click = (selector) => page.locator(selector).first().click();
  async function save(button, name) {
    const [download] = await Promise.all([page.waitForEvent("download"), click(button)]);
    await download.saveAs(file(name));
    assert.ok(fs.statSync(file(name)).size > 200, name);
    await wait();
  }
  async function exchange(prefix) {
    await click("[data-nav=export]");
    for (const type of ["ifc", "dxf", "model"]) {
      await save("[data-export-action=download-" + type + "]", prefix + (type === "model" ? ".model.json" : "." + type));
    }
    const model = read(prefix + ".model.json");
    const selected = await plan();
    assert.equal(model.variantId, selected.variantId);
    for (const room of selected.rooms) {
      const space = model.spaces.find((s) => s.id === room.id);
      assert.equal(space.label, room.planLabel);
      near(space.area, room.area);
      assert.deepEqual(space.boundary, room.polygon.points);
    }
    return model;
  }
  async function brief(text) {
    await page.fill("#projectName", text);
    await click("#promptGenerateBtn");
    await wait();
  }
  async function printSheet(name) {
    // Replace the OS dialog only. Reattach after every navigation. The PDF
    // renderer still executes the browser's real print CSS and print events.
    await page.evaluate(() => { window.print = () => {}; });
    await click("[data-export-action=print-sheet]");
    const sheet = page.locator("#printSheet");
    assert.equal(await sheet.count(), 1);
    assert.ok(await sheet.locator("svg .room-label").count() > 0);
    assert.ok((await sheet.locator("svg").first().textContent()).includes("ROOM SCHEDULE"));
    const data = await page.pdf({ path: file(name + ".pdf"), printBackground: true, preferCSSPageSize: true });
    assert.ok(data.length > 10000);
    assert.equal(data.toString("latin1").match(/\/Type\s*\/Page\b/g)?.length, 1);
  }
  await page.goto(url, { waitUntil: "networkidle" });
  await wait();
  assert.equal(await page.inputValue("#aiProviderSelect"), "");
  const sample = "apartment-120";
  const first = await plan();
  inspect(first);
  assert.equal(first.units[0].area, 120);
  assert.equal(rooms(first, "bedroom").length, 3);
  assert.equal(rooms(first, "bathroom").length, 2);
  assert.equal(await page.locator("#variantSelect option").count(), 5);
  assert.deepEqual(await page.locator("#planSvg .room-label tspan:first-child").allTextContents(), first.rooms.map((r) => r.planLabel));
  assert.equal(await page.locator("#planSvg .door-gap").count(), first.doorsOpenings.length);
  assert.equal(await page.locator("#planSvg .door-leaf").count(), first.doorsOpenings.filter((d) => d.kind !== "passage").length);
  assert.equal(await page.locator("#planSvg .window-frame").count(), first.windows.length * 2);
  for (let index = 0; index < 5; index++) {
    await page.selectOption("#variantSelect", { index });
    const occluded = await page.evaluate(() => {
      const current = selectedVariant(currentVisualOutput());
      return [...document.querySelectorAll("#planSvg .room-label")].flatMap((label) => {
        const room = current.rooms.find((r) => r.id === label.dataset.roomRef);
        const box = label.getBBox();
        const { minX, minY, maxX, maxY } = room.bounds;
        const x = box.x, y = -box.y - box.height;
        if (x < minX || y < minY || x + box.width > maxX || y + box.height > maxY) return [room.id];
        const fit = dwellingFit(room, current);
        const conflict = [...fit.items, ...fit.reserved.filter((a) => !a.passage)].some((o) =>
          Math.min(x + box.width, o.x1) - Math.max(x, o.x0) > 0.01 && Math.min(y + box.height, o.y1) - Math.max(y, o.y0) > 0.01);
        return conflict ? [room.id] : [];
      });
    });
    assert.deepEqual(occluded, [], "Label crosses a wall, door or fixture on option " + (index + 1));
  }
  await page.selectOption("#variantSelect", { index: 0 });
  await shot("studio");
  await save("#saveProjectBtn", sample + ".plan.json");
  await save("#saveSvgBtn", sample + ".svg");
  const xml = fs.readFileSync(file(sample + ".svg"), "utf8");
  assert.ok(xml.includes("<svg") && xml.includes("door-leaf") && !xml.includes("data-geom-handle"));
  await click("[data-view-mode=model3d]");
  await page.locator("#viewerCanvasHost canvas").waitFor({ state: "visible" });
  await page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  await save("#viewerGlbBtn", sample + ".glb");
  const glb = fs.readFileSync(file(sample + ".glb"));
  assert.equal(glb.toString("ascii", 0, 4), "glTF");
  assert.equal(glb.readUInt32LE(8), glb.length);
  const scene = JSON.parse(glb.toString("utf8", 20, 20 + glb.readUInt32LE(12)));
  assert.ok(scene.meshes.length >= first.walls.length);
  await shot("model");
  await click("[data-view-mode=plan]");
  const base = await exchange(sample);
  await printSheet(sample);
  await page.selectOption("#variantSelect", { index: 1 });
  const second = await exchange("option-2");
  assert.notDeepEqual(base.spaces, second.spaces);
  await page.selectOption("#variantSelect", { index: 0 });
  console.log("Generated and downloaded two distinct alternatives and the 3D scene.");

  await click("[data-nav=edit]");
  await click("#planSvg .room-bedroom");
  const resize = async (size) => {
    await page.fill(".room-size [name=width]", size);
    await click(".room-size button");
    await wait();
    near(rooms(await plan(), "bedroom")[0].bounds.width, Number(size));
  };
  await resize("4.6");
  assert.equal((await trust()).validationPassed, false);
  assert.ok(await page.locator("[data-export-action=download-ifc]").isDisabled());
  assert.ok(await page.locator(".room-size [role=alert]").isVisible());
  await resize("3.65");
  assert.ok((await trust()).validationPassed);
  inspect(await plan());
  await click("[data-canvas-action=undo]");
  await click("[data-canvas-action=undo]");
  assert.ok(!(await trust()).hasEdits);
  const grip = page.locator("circle[data-geom-handle=e]");
  await grip.waitFor();
  const box = await grip.boundingBox();
  const x = box.x + box.width / 2;
  const y = box.y + box.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + 14, y, { steps: 10 });
  await page.mouse.up();
  const edited = await plan();
  const areas = (v) => rooms(v, "bedroom").map((r) => r.area);
  assert.notDeepEqual(areas(first), areas(edited));
  near(sum(rooms(first, "bedroom")), sum(rooms(edited, "bedroom")));
  inspect(edited);
  assert.ok((await trust()).hasEdits);
  assert.ok(await page.locator("[data-export-action=download-ifc]").isDisabled());
  await click("[data-canvas-action=undo]");
  assert.deepEqual(areas(await plan()), areas(first));
  await click("[data-canvas-action=redo]");
  assert.deepEqual(areas(await plan()), areas(edited));
  await click("#validateBtn");
  await wait();
  assert.ok((await trust()).validationPassed);
  await shot("edited");
  const checked = await exchange("edited");
  assert.notDeepEqual(base.walls, checked.walls);
  await save("#saveProjectBtn", "edited.plan.json");
  assert.equal(read("edited.plan.json").changes.length, 1);

  await page.fill("#projectName", "2BHK with 2 bathrooms, 95sqm");
  assert.equal(await page.textContent("#generateBtn"), "Apply brief");
  assert.deepEqual(areas(await plan()), areas(edited));
  await save("#saveProjectBtn", "before-new-brief.plan.json");
  assert.equal(read("before-new-brief.plan.json").brief, read(sample + ".plan.json").brief);
  await page.reload({ waitUntil: "networkidle" });
  await wait();
  assert.equal(await page.textContent("#generateBtn"), "Apply brief");
  assert.deepEqual(areas(await plan()), areas(edited));
  await click("#generateBtn");
  await wait();
  assert.equal(await page.textContent("#generateBtn"), "Generate plans");
  assert.equal(rooms(await plan(), "bedroom").length, 2);
  await page.setInputFiles("#inputFile", file("edited.plan.json"));
  await page.waitForFunction(() => !state.busy && state.input.project.id === "apartment-120");
  assert.ok((await trust()).validationPassed);
  assert.deepEqual(await exchange("reopened"), checked);
  await page.selectOption("#variantSelect", { index: 2 });
  await page.reload({ waitUntil: "networkidle" });
  await wait();
  assert.equal(await page.locator("#variantSelect").evaluate((s) => s.selectedIndex), 2);
  await page.selectOption("#layoutModeSelect", "multi_unit");
  await wait();
  const building = await plan();
  assert.ok(building.units.length > 1);
  inspect(building, await page.evaluate(() => state.input.fixedElements[0]));
  await page.selectOption("#layoutModeSelect", "single_dwelling");
  await wait();
  assert.equal(await page.locator("#variantSelect").evaluate((s) => s.selectedIndex), 2);
  await page.selectOption("#variantSelect", { index: 0 });
  assert.deepEqual(areas(await plan()), areas(edited));
  console.log("Moved a shared wall, undid and redid, checked edits, reopened identical geometry and changed layouts.");

  const english = "Design a 120 m² apartment with three bedrooms, two bathrooms, an open kitchen, south-facing living room";
  await brief(english + " and minimum wasted corridor space. Generate five alternatives.");
  const requested = await plan();
  inspect(requested);
  assert.equal(requested.units.length, 1);
  near(requested.units[0].area, 120);
  assert.equal(rooms(requested, "bedroom").length, 3);
  assert.equal(rooms(requested, "bathroom").length, 2);
  assert.equal(rooms(requested, "living")[0].bounds.minY, 0);
  assert.equal(await page.locator("#variantSelect option").count(), 5);
  assert.ok(requested.doorsOpenings.some((o) => o.kind === "passage"));
  await brief("4-Zimmer-Wohnung mit 120 m², zwei Bädern, offener Küche und Wohnzimmer nach Süden");
  const german = await plan();
  assert.equal(rooms(german, "bedroom").length, 3);
  assert.equal(rooms(german, "bathroom").length, 2);
  near(german.units[0].area, 120);
  await brief("4-Zimmer-Wohnung 110 qm, Bad und Gäste-WC");
  const guest = await plan();
  assert.equal(rooms(guest, "guest_wc").length, 1);
  assert.equal(rooms(guest, "bathroom").length, 1);
  assert.equal(rooms(guest, "bedroom").length, 3);

  await brief("Two-bed flat, 2 full baths in a residential building, 950 sf.");
  assert.equal(rooms(await plan(), "bedroom").length, 2);
  assert.equal(rooms(await plan(), "bathroom").length, 2);
  near((await plan()).units[0].area, 950 * 0.09290304, 0.01);
  await brief("3-bed apartment, 2.5 baths including one en suite, open kitchen, 120 sqm, living faces south, entry from west");
  const family = await plan();
  inspect(family);
  assert.equal(rooms(family, "bedroom").length, 3);
  assert.equal(rooms(family, "bathroom").length, 2);
  assert.equal(rooms(family, "guest_wc").length, 1);
  assert.ok(family.rooms.some((r) => r.planLabel === "EN SUITE"));
  assert.deepEqual(await page.locator("#planSvg .room-label tspan:first-child").allTextContents(), family.rooms.map((r) => r.planLabel));
  assert.equal(rooms(family, "living")[0].bounds.minY, 0);
  assert.equal(await page.inputValue("#livingSide"), "south");
  assert.equal(await page.inputValue("#entrySide"), "west");
  const roomTypes = new Map(family.rooms.map((r) => [r.id, r.roomType]));
  const links = family.doorsOpenings.map((d) => d.connectsSpaces.map((id) => roomTypes.get(id)).sort().join("/"));
  assert.equal(links.filter((s) => s === "bathroom/bedroom").length, 1);
  assert.ok(links.includes("foyer/guest_wc") || links.includes("guest_wc/hall"));
  assert.ok(await page.isChecked("#ensuite"));
  assert.ok(await page.isChecked("#guestWc"));
  await shot("family");
  await save("#saveProjectBtn", "family.plan.json");
  await exchange("family");
  await printSheet("family");
  await brief("An apartment with five bedrooms");
  assert.ok(await page.isVisible("#briefProblem"));
  assert.deepEqual(await plan(), family);

  for (const invalid of ["Building floor with 3-bedroom units", "Two-storey house with 3 bedrooms", "A studio with an en suite"]) {
    await brief(invalid);
    assert.ok(await page.isVisible("#briefProblem"), invalid);
    assert.deepEqual(await plan(), family);
  }
  await brief("6x5m apartment with four bedrooms and two bathrooms");
  assert.ok(await page.isVisible("#recoverProjectBtn"));
  await click("#recoverProjectBtn");
  await page.waitForFunction(() => document.getElementById("recoverProjectBtn").hidden && !state.busy);
  assert.deepEqual(await plan(), family);
  await brief("2BR, 2BA apartment, 30ft x 40ft with an open kitchen");
  const imperial = await plan();
  near(imperial.units[0].area, 9.144 * 12.192);
  assert.equal(rooms(imperial, "bathroom").length, 2);
  const translated = read(sample + ".plan.json").input;
  const points = translated.floorplate.outer.points;
  for (const point of points) { point.x -= 29; point.y += 17; }
  translated.access.entryPoints = [{ x: -29, y: 22 }];
  translated.program.dwelling.entrySide = "west";
  translated.project.id = "survey";
  translated.facade = { segments: points.slice(1).map((end, i) => ({ id: "edge-" + i, start: points[i], end, daylightCapable: true })) };
  await page.setInputFiles("#inputFile", { name: "translated.json", mimeType: "application/json", buffer: Buffer.from(JSON.stringify(translated)) });
  await page.waitForFunction(() => state.input.project.id === "survey" && !state.busy && !!state.lastPreviewResponse);
  await page.fill("#floorDepth", "11");
  await page.locator("#floorDepth").blur();
  await wait();
  const changed = await plan();
  assert.equal(await page.evaluate(() => state.input.project.id), "survey");
  inspect(changed);
  near(changed.units[0].area, 132);
  const entry = changed.doorsOpenings.find((d) => d.connectsSpaces.includes("outside"));
  assert.deepEqual(entry.location, { x: -29, y: 22.5 });
  assert.ok(changed.windows.some((o) => o.location.y === 28));
  await page.setViewportSize({ width: 390, height: 844 });
  await page.evaluate(() => window.scrollTo(0, 0));
  await shot("phone");
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth));
  assert.deepEqual(errors, []);
  console.log("Verified English and German briefs, impossible input, survey coordinates and mobile width.");
  await page.close();
}

// Exercise the real chooser and generator without consuming a model request.
async function readers(browser) {
  const page = await browser.newPage();
  page.setDefaultTimeout(10000);
  const errors = [];
  page.on("pageerror", e => errors.push(e.message));
  const connections = ["codex", "claude"].map(name => ({ name, status: "ready" }));
  await page.route("**/api/prompt/status", route => route.fulfill({ json: { connections } }));
  const requests = [];
  await page.route("**/api/prompt/parse", route => {
    const body = route.request().postDataJSON();
    requests.push(body);
    const provider = body.provider;
    const intent = { dwelling: "single", area: 120, width: 12, depth: 10, entrySide: "west", livingSide: "south",
      bedrooms: provider === "codex" ? 3 : 2, bathrooms: 2, variants: 3, openKitchen: true };
    const json = body.brief === "incomplete" ? { ok: false, provider, error: "unresolved", message: "Unresolved" } : { ok: true, provider, intent };
    return route.fulfill({ json });
  });
  await page.goto(url, { waitUntil: "networkidle" });
  await page.waitForFunction(() => !!state.response && !state.busy);
  assert.equal(await page.inputValue("#aiProviderSelect"), "");
  const run = async (provider, text) => {
    await page.selectOption("#aiProviderSelect", provider);
    await page.fill("#projectName", text);
    await page.click("#promptGenerateBtn");
    await page.waitForFunction(() => !els.promptGenerateBtn.disabled && !state.busy);
    assert.deepEqual(requests.at(-1), { brief: text, provider });
    return page.evaluate(() => selectedVariant(currentVisualOutput()));
  };
  for (const { name } of connections) {
    const plan = await run(name, "A new residence " + requests.length);
    assert.equal(rooms(plan, "bedroom").length, name === "codex" ? 3 : 2);
    near(plan.units[0].area, 120);
    const coords = plan.units[0].polygon.points.map(p => p.x);
    near(Math.max(...coords) - Math.min(...coords), 12);
    assert.deepEqual(await run(name, "incomplete"), plan);
    assert.ok(await page.isVisible("#briefProblem"));
  }
  assert.equal(requests.length, 4);
  assert.deepEqual(errors, []);
  await page.close();
  console.log("Both provider choices generated the expected geometry and retained the plan on failure.");
}

async function openAgentFloor(browser, folder, name) {
  const page = await browser.newPage();
  page.setDefaultTimeout(10000);
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  const model = JSON.parse(fs.readFileSync(path.join(folder, "plan.model.json"), "utf8"));
  await page.goto(url, { waitUntil: "networkidle" });
  await page.waitForFunction(() => !state.busy && !!state.response);
  await page.setInputFiles("#inputFile", path.join(folder, "design.plan.json"));
  await page.waitForFunction(id => !state.busy && state.input?.project?.id === id &&
    planTrustState(selectedVariantRaw(currentVisualOutput())).validationPassed, model.projectId);
  const plan = await page.evaluate(() => selectedVariant(currentVisualOutput()));
  assert.equal(plan.variantId, model.variantId);
  assert.equal(plan.rooms.length, model.spaces.length);
  const swings = await page.evaluate(() => {
    const v = selectedVariant(currentVisualOutput());
    const walls = new Map(v.walls.map(w => [w.id, doorDirection(w)]));
    return Object.fromEntries(v.doorsOpenings.map(d => [d.id, doorSwingSign(d, walls.get(d.hostWall), v.units[0].bounds, v)]));
  });
  for (const cut of model.openings.filter(o => o.kind === "door")) assert.equal(swings[cut.id], cut.swing, cut.id);
  for (const space of model.spaces) {
    const room = plan.rooms.find(r => r.id === space.id);
    near(room.area, space.area);
    assert.deepEqual(room.polygon.points, space.boundary);
  }
  const [download] = await Promise.all([page.waitForEvent("download"), page.click("#saveProjectBtn")]);
  await download.saveAs(file(name + ".plan.json"));
  const before = await page.evaluate(() => state.input);
  const count = before.generationSettings.variantCount === 1 ? 2 : 1;
  await page.fill("#variantInput", String(count));
  await page.press("#variantInput", "Tab");
  const after = await page.evaluate(() => state.input);
  assert.equal(after.generationSettings.variantCount, count);
  for (const key of ["access", "fixedElements", "floorplate", "facade", "program", "rules"]) {
    assert.deepEqual(after[key], before[key], "Changing the alternative count changed " + key);
  }
  await page.waitForFunction(count => !state.busy && !state.inputDirty && state.response?.output?.variants?.length === count &&
    state.response.output.variants.every(v => v.validation.passed), count);
  const updated = await page.evaluate(() => selectedVariant(currentVisualOutput()));
  if (updated.variantId === plan.variantId) {
    assert.deepEqual(updated.rooms.map(r => r.polygon.points), plan.rooms.map(r => r.polygon.points), "Room changes disappeared");
    assert.deepEqual(updated.doorsOpenings.map(d => d.location), plan.doorsOpenings.map(d => d.location), "Door changes disappeared");
    assert.ok(await page.evaluate(() => planTrustState(selectedVariantRaw(currentVisualOutput())).validationPassed));
  }
  await page.fill("#minUnitArea", String(before.rules.minUnitArea + 1));
  await page.press("#minUnitArea", "Tab");
  const constrained = await page.evaluate(() => state.input);
  for (const key of ["access", "fixedElements", "floorplate", "facade", "program"]) {
    assert.deepEqual(constrained[key], before[key], "Adjusting unit area changed " + key);
  }
  assert.equal(constrained.rules.minUnitArea, before.rules.minUnitArea + 1);
  assert.equal(constrained.rules.gridModule, before.rules.gridModule);
  assert.deepEqual(errors, []);
  await page.close();
  console.log("Reopened " + model.spaces.length + " rooms from an agent project and saved the selection and edits.");
}

(async () => {
  const args = process.platform === "darwin" ? ["--use-angle=metal", "--enable-gpu", "--ignore-gpu-blocklist"] : [];
  const browser = await chromium.launch({ args });
  try {
    fs.mkdirSync(directory, { recursive: true });
    await readers(browser);
    if (process.argv[3]) await openAgentFloor(browser, path.resolve(process.argv[3]), "agent-floor");
    if (process.argv[4]) await openAgentFloor(browser, path.resolve(process.argv[4]), "mixed-floor");
    await exercise(browser);
  }
  finally { await browser.close(); }
})().catch((e) => { console.error(e); process.exitCode = 1; });
