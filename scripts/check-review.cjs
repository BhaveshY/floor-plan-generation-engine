// Run against the revised courtyard bundle described in docs/plan-handoff.md.
// Opens the local file directly. External requests and script errors fail the test.
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { pathToFileURL } = require("node:url");
const { chromium } = require("playwright");

async function review(browser, directory, width) {
  const page = await browser.newPage({ viewport: { width, height: 920 }, offline: true });
  const errors = [];
  page.on("pageerror", e => errors.push(e.message));
  page.on("request", r => { if (!r.url().startsWith("file:")) errors.push(r.url()); });
  page.on("console", m => { if (m.type() === "error") errors.push(m.text()); });
  page.setDefaultTimeout(5000);
  await page.addInitScript(() => {
    Object.defineProperty(navigator, "clipboard", {
      value: { async writeText(text) {
        if (innerWidth < 600) throw new Error("Clipboard unavailable");
        window.lastRequest = text;
      } }
    });
  });
  await page.goto(pathToFileURL(path.resolve(directory, "index.html")).href);
  const el = id => page.locator("#" + id);
  const button = id => el(id).click();
  const readout = () => el("readout").innerText();
  const fits = async () => assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), true);
  await fits();
  assert.equal(await el("building").inputValue(), "B");
  assert.equal(await el("floor").inputValue(), "3");
  assert.equal(await el("unit").inputValue(), "unit-north-08");
  assert.equal(await page.locator("[data-room].revised").count(), 2);
  assert.ok(await page.locator("#detail text").count() > 5);
  const bedroom = "unit-north-08-bedroom-3";
  const room = page.locator('[data-room="' + bedroom + '"]');
  await room.click();
  assert.ok((await readout()).includes("16.12 m²"), await readout());
  await button("compare");
  assert.ok((await readout()).includes("14.56 m²"), await readout());
  assert.equal(await page.locator("[data-room].revised").count(), 0);
  await button("compare");
  assert.ok((await readout()).includes("16.12 m²"));
  const fitting = page.locator('[data-fit="' + bedroom + '"][data-symbol="bed"]');
  assert.equal(await fitting.isVisible(), true);
  // Read the displayed bed and its dashed clearance after returning from Before.
  // Compare SVG geometry, excluding the different pen widths on the two outlines.
  const bounds = node => node.getBoundingClientRect().toJSON();
  const item = await fitting.locator("rect").first().evaluate(bounds);
  const mark = page.locator("#analysis path[fill-opacity]");
  const space = await mark.evaluate(bounds);
  assert.ok(item.x >= space.x - .1 && item.y >= space.y - .1);
  assert.ok(item.x + item.width <= space.x + space.width + .1);
  assert.ok(item.y + item.height <= space.y + space.height + .1);
  assert.ok(Math.abs((space.width * space.height) / (item.width * item.height) - 2.6 / 2) < .001);
  await button("fittings");
  assert.equal(await fitting.isVisible(), false);
  assert.equal(await mark.count(), 0);
  await button("fittings");
  assert.equal(await mark.isVisible(), true);
  await el("note").fill("Keep the wardrobe on the west wall.");
  if (width === 1440) {
    const originalUrl = page.url();
    await page.locator("#save summary").click();
    const opened = Promise.race([page.context().waitForEvent("page"), page.waitForEvent("download")]);
    await button("project");
    const project = await opened;
    if (project.suggestedFilename) assert.equal(project.suggestedFilename(), "design.plan.json");
    else {
      await project.waitForLoadState();
      assert.equal(project.url(), new URL("design.plan.json", originalUrl).href);
      await project.close();
    }
    assert.equal(page.url(), originalUrl);
    assert.equal(await el("note").inputValue(), "Keep the wardrobe on the west wall.");
  }
  await button("copy");
  const request = width < 600 ? await el("manual").inputValue() : await page.evaluate(() => window.lastRequest);
  for (const token of ["B/03", bedroom, "Keep the wardrobe on the west wall."]) assert.ok(request.includes(token), request);
  await el("note").fill("");
  const box = () => page.locator("#paper > svg").getAttribute("viewBox");
  const original = await box();
  await button("in");
  const enlarged = await box();
  assert.notEqual(enlarged, original);
  const frame = await page.locator("#paper > svg").boundingBox();
  await page.mouse.move(frame.x + frame.width / 2, frame.y + frame.height / 2);
  await page.mouse.down();
  await page.mouse.move(frame.x + frame.width / 2 + 25, frame.y + frame.height / 2 - 25, { steps: 4 });
  await page.mouse.up();
  assert.notEqual(await box(), enlarged);
  await button("out");
  assert.equal(await box(), original);
  await button("fit");
  assert.equal(await el("unit").inputValue(), "");
  assert.equal(await page.locator("#detail").count(), 0);
  await el("floor").selectOption("4");
  assert.equal(await el("compare").isVisible(), false);
  assert.ok((await readout()).includes("B/04"));
  await el("unit").selectOption("unit-north-08");
  await room.press("Enter");
  assert.ok((await readout()).includes("14.56 m²"));
  await el("building").selectOption("");
  assert.equal(await page.locator("[data-block]").count(), 4);
  await page.locator('[data-block="C"]').click();
  assert.equal(await el("building").inputValue(), "C");
  assert.equal(await el("floor").inputValue(), "1");
  assert.equal(await el("unit").locator("option").count(), 17);
  await fits();
  assert.deepEqual(errors, []);
  await page.close();
  console.log("Offline review passed at " + width + " px.");
}

// Walk the full schedule through the shipped review controls. On a repeated
// level, use the referenced model to verify room and apartment identities.
async function district(browser, directory) {
  const load = (...parts) => JSON.parse(fs.readFileSync(path.join(directory, ...parts), "utf8"));
  const site = load("design.plan.json");
  const plans = new Map(Object.keys(site.plans).map(key => [key, load("plans", key, "plan.model.json")]));
  const page = await browser.newPage({ viewport: { width: 728, height: 900 }, offline: true });
  const errors = [];
  page.on("pageerror", e => errors.push(e.message));
  page.on("request", r => { if (!r.url().startsWith("file:")) errors.push(r.url()); });
  await page.goto(pathToFileURL(path.resolve(directory, "index.html")).href);
  if (await page.locator("#building").inputValue()) await page.locator("#building").selectOption("");
  assert.equal(await page.locator("[data-block]").count(), site.buildings.length);
  const summaries = Array.from(plans.keys(),key => load("plans",key,"assessment.json").selected.summary);
  const flagged = summaries.filter(m => m.fitMisses + m.privacyConflicts + m.unlitRooms > 0);
  if (flagged.length) {
    await page.locator("#issues summary").click();
    const visit = page.locator("#issueList").getByRole("button");
    assert.equal(await visit.count(),flagged.length);
    await visit.first().click();
    await visit.first().click();
    assert.equal(await page.locator("[data-room].chosen").count(),1);
    await page.locator("#building").selectOption("");
  } else assert.equal(await page.locator("#issues").isVisible(),false);
  let levels = 0, homes = 0, rooms = 0;
  for (const b of site.buildings) {
    await page.selectOption("#building", b.id);
    assert.equal(await page.locator("#floor option").count(), b.levels.length);
    for (const [i, key] of b.levels.entries()) {
      await page.selectOption("#floor", String(i + 1));
      const expected = plans.get(key).spaces;
      const units = [...new Set(expected.map(s => s.unitId))].sort();
      const values = await page.evaluate(() => ({
        rooms: [...document.querySelectorAll("[data-room]")].map(r => r.dataset.room).sort(),
        units: [...document.getElementById("unit").options].slice(1).map(o => o.value),
        address: document.getElementById("readout").textContent
      }));
      assert.deepEqual(values.rooms, expected.map(s => s.id).sort());
      assert.deepEqual(values.units, units);
      assert.ok(values.address.startsWith(b.id + "/" + String(i + 1).padStart(2, "0")));
      levels++;
      rooms += expected.length;
      homes += units.length;
    }
  }
  await page.selectOption("#building", "B02");
  const ground = plans.get(site.buildings.find(b => b.id === "B02").levels[0]);
  const home = ground.zones.find(z => z.kind === "four_bed").id;
  await page.selectOption("#unit", home);
  const beds = page.locator(`[data-unit="${home}"][data-label^="BEDROOM"]`);
  assert.equal(await beds.count(), 4);
  await beds.last().click();
  assert.match(await page.locator("#readout").innerText(), /B02\/01.*BEDROOM [1-4]/);
  assert.deepEqual(errors, []);
  await page.close();
  console.log("Browsed " + levels + " levels, " + homes + " homes, " + rooms + " rooms offline.");
}

(async () => {
  const browser = await chromium.launch();
  try {
    for (const width of [1440, 728, 390]) await review(browser, process.argv[2], width);
    if (process.argv[3]) await district(browser, process.argv[3]);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
