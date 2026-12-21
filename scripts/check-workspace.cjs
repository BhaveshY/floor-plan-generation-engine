// Launch the installed browser, save a scoped change, run the same request through
// the installed agent command and compare the two projects and the exported ZIP.
"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
const { chromium } = require("playwright");

const url = process.env.FP_TEST_URL || "http://127.0.0.1:5127/";
const root = path.resolve(process.argv[2] || "outputs/live-review");
const launch = path.resolve(process.argv[3] || ".agents/skills/plan-studio/plan");
const dir = name => path.join(root,name);
const read = name => JSON.parse(fs.readFileSync(dir(name),"utf8"));
fs.mkdirSync(path.dirname(root),{recursive:true});
fs.mkdirSync(root);

function run(expected, cmd, args) {
  const result = spawnSync(cmd,args,{encoding:"utf8",cwd:root,timeout:180000,maxBuffer:16000000});
  if (result.error) throw result.error;
  assert.equal(result.status,expected, result.stdout.slice(0,600) + result.stderr.slice(-600));
  return result.stdout;
}
function tool(expected, args) {
  return JSON.parse(launch.endsWith(".dll") ? run(expected,"dotnet",[launch,...args]) : run(expected,launch,args));
}

async function exercise(browser) {
  const p = await browser.newPage({viewport:{width:1480,height:940}});
  const errors = [];
  p.on("pageerror",err => errors.push(err.message));
  p.on("request",r => { if (new URL(r.url()).origin !== new URL(url).origin) errors.push(r.url()); });
  p.on("response",r => { if (r.status() >= 400 && r.status() !== 422) errors.push([r.status(),r.url()]); });
  p.setDefaultTimeout(30000);
  const el = id => p.locator("#"+id);
  const click = id => el(id).click();
  const shot = name => p.screenshot({path:dir(name+".png"),fullPage:true});
  const ready = async () => {
    await el("loading").waitFor({state:"hidden"});
    await p.locator("#paper>svg").waitFor();
    assert.equal(await p.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),true);
  };
  const download = async (id,name) => {
    if (id !== "request") await p.locator("#save summary").click();
    const waiting = p.waitForEvent("download");
    await click(id);
    await (await waiting).saveAs(dir(name));
  };
  const apply = async (status=200) => {
    const response = p.waitForResponse(r => r.url().endsWith("/api/studio/review"));
    await click("apply");
    assert.equal((await response).status(),status);
    await ready();
  };
  await p.goto(url);
  await ready();
  assert.equal(await p.locator(".brand>span").textContent(),"Plan Studio by EBA");
  assert.ok(await p.locator(".brand img").evaluate(img => img.naturalWidth > 0));
  assert.ok((await p.title()).endsWith(" · Plan Studio by EBA"));
  await shot("landing");
  assert.equal(await p.locator("[data-room]").count(),20);
  await download("project","original.plan.json");
  tool(0,["--input","original.plan.json","--bundle","initial"]);
  await el("unit").selectOption("unit-02");
  const east = async room => {
    await p.locator('[data-room="unit-02-'+room+'-1"]').click();
    await p.locator("#shift summary").click();
    await el("direction").selectOption({label:"East wall"});
    await el("distance").fill("30");
    await click("move");
  };
  await east("bedroom");
  await download("request","blocked.json");
  await apply(422);
  await el("message").waitFor();
  const blocked = tool(2,["--input","original.plan.json","--request","blocked.json","--bundle","impossible"]);
  assert.equal(blocked.diagnostics[0].code,"move.access");
  assert.equal(await p.locator("#message span").textContent(),blocked.diagnostics[0].message);
  assert.equal(await p.locator("[data-room]").count(),20);
  await shot("access-conflict");
  await p.locator("#message button").click();
  await east("foyer");
  await download("request","coordinated.json");
  assert.equal(read("coordinated.json").moves.length,2);
  await apply();
  await download("project","coordinated.plan.json");
  tool(0,["--input","original.plan.json","--request","coordinated.json","--bundle","coordinated"]);
  assert.deepEqual(read("coordinated.plan.json"),read("coordinated/design.plan.json"));
  const windows = name => read(name+"/plan.model.json").openings.filter(o => o.kind === "window");
  assert.equal(windows("initial").length,8);
  assert.deepEqual(windows("coordinated"), windows("initial"));
  const passage = read("coordinated/plan.model.json").openings.find(o => o.id === "door-unit-02-living-1");
  assert.deepEqual(passage.connectsSpaces,["unit-02-foyer-1","unit-02-living-1"]);
  assert.ok(Math.abs(passage.width - .91) < 1e-6);
  await shot("coordinated");
  await click("undo");
  await download("project","restored.plan.json");
  assert.deepEqual(read("restored.plan.json"),read("original.plan.json"));
  await click("fit");
  console.log("Kept direct foyer access, matched the agent revision and restored the original after undo.");
  await p.locator("[data-room]").first().click();
  const kept = await p.locator("[data-room].chosen").getAttribute("data-room");
  await el("pins").getByRole("button",{name:"Keep room"}).click();
  await download("request","room.json");
  assert.deepEqual(read("room.json").keep,[kept]);
  await apply();
  await download("project","kept.plan.json");
  assert.equal(read("kept.plan.json").protected[0].id,kept);
  await click("undo");
  assert.equal(await p.locator("[data-room].kept").count(),0);
  await click("redo");
  assert.equal(await p.locator("[data-room].kept").count(),1);
  await click("fit");
  await click("routes");
  assert.ok(await p.locator("#analysis circle").count() >= 3);
  await shot("walks");
  await click("routes");
  await click("measure");
  const rect = await el("paper").boundingBox();
  for (const f of [.28,.6]) await p.mouse.click(rect.x+rect.width*f,rect.y+rect.height*.49);
  assert.match(await p.locator("#measurements text").textContent(),/^\d+\.\d\d m$/);
  await click("measure");

  await el("example").selectOption("gallery");
  await ready();
  await download("project","gallery.plan.json");
  await el("unit").selectOption("unit-02");
  const bedroom = "unit-02-bedroom-1";
  await p.locator('[data-room="'+bedroom+'"]').click();
  await p.locator("#shift summary").click();
  await el("direction").selectOption({label:"West wall"});
  await el("distance").fill("15");
  await el("hold").click();
  assert.ok(await el("move").isDisabled());
  await el("hold").click();
  await shot("guide");
  await click("move");
  assert.match(await el("pending").innerText(),/15 cm/);
  await download("request","wall.json");
  await apply();
  await download("project","wall.plan.json");
  const checked = tool(0,["--input","gallery.plan.json","--request","wall.json","--bundle","wall from agent"]);
  assert.ok(checked.delta.rooms.some(r => r.id === bedroom && r.areaM2 > r.previousAreaM2));
  assert.deepEqual(read("wall.plan.json"),read("wall from agent/design.plan.json"));
  const shift = p.locator("#shift summary");
  await shift.click();
  const door = "door-"+bedroom;
  await el("direction").selectOption(door);
  await el("distance").fill("2500");
  await click("move");
  await apply(422);
  assert.ok(await el("message").isVisible());
  await click("discard");
  await download("project","still wall.plan.json");
  assert.deepEqual(read("still wall.plan.json"),read("wall.plan.json"));
  await shift.click();
  await el("direction").selectOption(door);
  await el("distance").fill("20");
  await click("move");
  await apply();
  await download("project","door.plan.json");
  assert.ok(read("door.plan.json").blueprint.openingLocations[door]);
  await click("changes");
  await shot("door-revision");
  await click("changes");
  await el("file").setInputFiles(dir("door.plan.json"));
  await ready();
  await download("project","door reopened.plan.json");
  assert.deepEqual(read("door.plan.json"),read("door reopened.plan.json"));
  console.log("Kept room, undo, redo, measured, moved a wall and door, refused an impossible edit and reopened the project.");

  await el("example").selectOption("campus");
  await ready();
  await download("project","campus.plan.json");
  await shot("campus");
  await el("building").selectOption("B");
  await el("floor").selectOption("3");
  await el("range").selectOption("B/03-07");
  assert.equal((await el("rangeList").innerText()).split(" · ").length,5);
  await click("options");
  await shot("options");
  await el("optionList").locator('[data-variant="variant-02"]').click();
  await el("note").fill("Check the aspect of the bedrooms.");
  await download("request","range.json");
  await apply();
  await download("project","revised.plan.json");
  await click("changes");
  await shot("five-levels");
  await click("changes");
  await download("zip","drawings.zip");
  const args = ["--input","campus.plan.json","--request","range.json"];
  const preview = tool(0,[...args,"--preview"]);
  assert.equal(preview.scope.length,5);
  const result = tool(0,[...args,"--bundle","agent"]);
  assert.ok(result.agentNotePending);
  assert.deepEqual(result.scope,preview.scope);
  assert.deepEqual(read("agent/design.plan.json"),read("revised.plan.json"));
  const failure = tool(2,["--input","revised.plan.json","--request","range.json","--bundle","replay"]);
  assert.equal(failure.diagnostics[0].code,"request.stale");
  assert.equal(fs.existsSync(dir("replay")),false);
  run(0,process.env.PYTHON || "python3",["-c",[
    "from pathlib import Path",
    "import zipfile",
    "with zipfile.ZipFile('drawings.zip') as archive:",
    "    assert archive.testzip() is None",
    "    files = {f.relative_to('agent').as_posix():f for f in Path('agent').rglob('*') if f.is_file()}",
    "    assert {n for n in archive.namelist() if not n.endswith('/')} == set(files)",
    "    for name,file in files.items():",
    "        assert archive.read(name) == file.read_bytes(), name"
  ].join("\n")]);
  console.log("Five-level preview, revision, stale replay refusal, every browser ZIP file identical to the CLI.");

  const district = p.waitForResponse(r => r.url().endsWith("/api/studio/review"));
  await el("example").selectOption("riverside");
  assert.ok(["br","gzip"].includes((await district).headers()["content-encoding"]));
  await ready();
  assert.equal(await p.locator("[data-block]").count(),12);
  assert.equal(await el("issues").isVisible(),false);
  await el("building").selectOption("B02");
  await el("floor").selectOption("7");
  assert.equal(await p.locator("[data-room]").count(),90);
  assert.equal(await el("unit").locator("option").count(),17);
  await shot("riverside");
  await download("project","riverside.plan.json");
  const river = read("riverside.plan.json");
  assert.equal(river.buildings.flatMap(b => b.levels).length,117);
  console.log("Riverside, 117 storeys, opened a 16-home floor and saved the full site.");

  await p.setViewportSize({width:390,height:844});
  await el("example").selectOption("terrace");
  await ready();
  await p.locator("#issues summary").click();
  await el("issueList").getByRole("button").first().click();
  await ready();
  assert.equal(await p.locator("[data-room].chosen").count(),1);
  await shot("phone");
  await el("note").fill("Leave the entrance clear.");
  await download("request","note.json");
  assert.ok(read("note.json").focus);
  await download("project","terrace.plan.json");
  const note = tool(2,["--input","terrace.plan.json","--request","note.json","--bundle","untranslated"]);
  assert.equal(note.diagnostics[0].code,"request.intent");
  assert.deepEqual(errors,[]);
  console.log("Phone room review and note-only request routed back to the agent.");
}
(async () => {
  const browser = await chromium.launch();
  try { await exercise(browser); }
  finally { await browser.close(); }
})().catch(err => {console.error(err);process.exitCode = 1;});
