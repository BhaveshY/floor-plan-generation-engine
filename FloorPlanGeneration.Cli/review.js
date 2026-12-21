"use strict";
const embedded = /*PLAN_DATA*/null;
const live = !embedded;
const $ = id => document.getElementById(id);
const paper = $("paper"), building = $("building"), floor = $("floor"), unit = $("unit");
const number = n => String(n).padStart(2, "0");
const label = id => id.replace(/^unit-/, "").replace(/[-_]/g," ").replace(/^[a-z]/, c => c.toUpperCase());
const format = (n, decimals = 1) => n == null ? "—" : n.toFixed(decimals);
const addressOf = (b, i) => b.id + "/" + number(i+1);
const options = (el, items) => el.replaceChildren(...items.map(([value, name]) => new Option(name, value)));
const pressed = id => $(id).getAttribute("aria-pressed") === "true";
const press = (id, on) => $(id).setAttribute("aria-pressed", String(on));
const optionName = value => "Option " + value.replace(/^variant-/, "");
const stack = [], future = [], moveLabels = [];
let state, data, blocks, svg, drawing, block, address, type, choice, focus, frame, pan, zoom = 1;
let selected = "", selectedZone = "", mode = "plan", listing = false, firstPoint, moves = [], pins = new Set();
let busy = false, latestMessage = 0;
const original = () => mode === "before";
const changedOption = () => drawing && choice.variantId !== drawing.current;
const target = () => onFloor() && !$("shift").hidden && $("shift").open ?
  drawing.moves[selected]?.find(g => g.target === $("direction").value) : null;
const selectedId = () => target()?.feature || selected || selectedZone || unit.value;
const level = () => !block ? undefined : $("range").value || address;
const onFloor = () => drawing && mode === "plan" && !changedOption();
const toggled = () => drawing?.kept.filter(id => !pins.has(id)) || [];
const additions = () => [...pins].filter(id => !drawing?.kept.includes(id));
const pending = () => Boolean(changedOption() || additions().length || toggled().length || moves.length);
const clearDraft = () => {
  pins = new Set(drawing?.kept);
  moves = [];
  moveLabels.length = 0;
  $("shift").open = false;
};
function notice(message, sticky = false) {
  $("message").hidden = false;
  $("message").firstElementChild.textContent = message;
  const tick = ++latestMessage;
  if (!sticky) setTimeout(() => { if (tick === latestMessage) $("message").hidden = true; }, 4400);
}
$("message").lastElementChild.onclick = () => $("message").hidden = true;
function locationNow() {
  return { address, home:unit.value, room:selected, zone:selectedZone };
}
function restore(record, place) {
  state = record;
  data = state.data;
  blocks = data.buildings || [];
  document.title = data.name + " · Plan Studio by EBA";
  $("title").textContent = data.name;
  $("undo").disabled = stack.length === 0;
  $("redo").disabled = future.length === 0;
  $("example").value = "";
  options(building, [["","Site"], ...blocks.map(b => [b.id,(b.wingOf ? "Wing " : "Building ") + b.id])]);
  building.hidden = !blocks.length;
  const [id,n] = (place?.address ?? data.level ?? "").split("/");
  const start = blocks.find(b => b.id === id);
  const local = start ? data.drawings[start.levels[Number(n)-1]] : data.drawings.plan;
  openBlock(id, Number(n) || 1, place?.home ?? local?.focus, place?.room, place?.zone);
}
function openBlock(id, n = 1, home, room, zone) {
  block = blocks.find(b => b.id === id);
  building.value = block?.id || "";
  floor.hidden = !block;
  if (block) {
    let z = block.baseElevation ?? 0;
    options(floor, block.levels.map((_, i) => {
      const row = [String(i+1),"L" + number(i+1) + " · " + z.toFixed(2) + " m"];
      z += block.heights?.[i] ?? block.floorHeight;
      return row;
    }));
    floor.value = String(n);
  }
  openFloor(home, room, zone);
}
function openFloor(home, room, zone) {
  address = block ? block.id + "/" + number(floor.value) : "";
  type = block ? block.levels[Number(floor.value)-1] : data.site ? null : "plan";
  drawing = type ? data.drawings[type] : null;
  choice = drawing?.choices[0];
  selected = room || "";
  selectedZone = zone || "";
  mode = "plan";
  listing = false;
  $("fixed").open = false;
  clearDraft();
  setupScope();
  show(home || "");
}
function setupScope() {
  $("scope").hidden = !block;
  if (!block) return;
  const entries = [[address, address + " only"]];
  for (let i = Number(floor.value)+1; i <= block.levels.length; i++) {
    entries.push([address + "-" + number(i), address + " – " + number(i)]);
  }
  const copies = blocks.reduce((n, b) => n + b.levels.filter(k => k === type).length, 0);
  if (copies > 1) entries.push(["type/" + type,"Same type · " + copies + " levels"]);
  entries.push([block.id+"/*","All of " + block.id]);
  options($("range"),entries);
  scopeList();
}
function scopeList() {
  const request = level();
  const all = [];
  if (block) for (const b of blocks) b.levels.forEach((key,i) => {
    const name = addressOf(b,i);
    if (request === "type/"+key || request === b.id+"/*" || name === request ||
        b.id === block.id && request.startsWith(address+"-") && i+1 >= +floor.value && i+1 <= +request.slice(address.length+1))
      all.push(name);
  });
  $("rangeList").hidden = all.length < 2;
  $("rangeList").textContent = all.join(" · ");
  resetCopy();
}
function boxOf(el) {
  const b = el.getBBox();
  return {x:b.x, y:b.y, w:b.width, h:b.height};
}
function roomNodes(){return Array.from(svg.querySelectorAll("[data-room]"))}
function activate(el, action){
  el.setAttribute("role","button");
  el.setAttribute("tabindex","0");
  el.addEventListener("click", e => { if (!dragged && !pressed("measure")) action(e); });
  el.addEventListener("keydown", e => {
    if (e.key === "Enter" || e.key === " ") { e.preventDefault();action(e); }
  });
}
function vector() {
  if (!drawing) return data.site;
  if (original()) return drawing.previous;
  if (mode === "changes") return drawing.overlay;
  return choice.svg;
}
function show(home) {
  paper.innerHTML = vector();
  svg = paper.querySelector("svg");
  svg.setAttribute("role","group");
  svg.setAttribute("aria-label", address || data.name);
  const north = svg.querySelector("[data-north]");
  const rotation = block ? (block.angleDegrees ?? block.rotation) : choice?.rotation;
  if (north && rotation) north.setAttribute("transform",north.getAttribute("transform") + " rotate(" + rotation + ")");
  svg.classList.toggle("clean",!pressed("fittings"));
  $("fittings").hidden = !svg.querySelector("[data-symbol]");
  $("compare").hidden = $("changes").hidden = !drawing?.previous || !!changedOption();
  $("options").hidden = !drawing || mode !== "plan";
  $("options").textContent = "Options" + (drawing ? " · " + drawing.choices.length : "");
  press("options", listing);
  $("routes").hidden = mode !== "plan" || !choice?.routes.length;
  press("routes", false);
  $("measure").hidden = !drawing;
  press("measure", false);
  firstPoint = null;
  press("compare", original());
  press("changes", mode === "changes");
  $("compare").textContent = original() ? "After" : "Before";
  for (const el of svg.querySelectorAll("[data-block]")) activate(el, () => openBlock(el.dataset.block));
  for (const el of svg.querySelectorAll("[data-door]")) el.classList.toggle("revised", onFloor() && drawing.moved.includes(el.dataset.door));
  const spaces = roomNodes();
  const ids = [...new Set(spaces.map(node => node.dataset.unit).filter(Boolean))].sort();
  unit.hidden = ids.length < 2;
  options(unit,[["","All units"], ...ids.map(id => [id,label(id)])]);
  if (ids.length > 1 && ids.includes(home)) unit.value = home;
  if (selected && !spaces.some(el => el.dataset.room === selected)) selected = "";
  for (const el of spaces) {
    el.classList.toggle("revised", onFloor() && drawing.changed.includes(el.dataset.room));
    el.setAttribute("aria-label", [el.dataset.unit, el.dataset.label,el.dataset.area + " m²"].join(" · "));
    activate(el, () => {
      selected = selected === el.dataset.room ? "" : el.dataset.room;
      selectedZone = "";
      listing = false;
      if (ids.length > 1 && unit.value !== el.dataset.unit) {
        unit.value = el.dataset.unit;
        fit();
      } else describe();
    });
  }
  for (const el of svg.querySelectorAll("[data-zone]")) {
    el.setAttribute("aria-label", label(el.dataset.zone));
    activate(el, () => {
      selectedZone = selectedZone === el.dataset.zone ? "" : el.dataset.zone;
      selected = unit.value = "";
      listing = false;
      fit();
    });
  }
  const b = svg.viewBox.baseVal;
  focus = {x:b.x,y:b.y,w:b.width,h:b.height};
  updateFiles();
  fit();
}

function isolate(rooms,x,y,w,h,nodes){
  const layer = document.createElementNS(svg.namespaceURI,"g");
  layer.id = "detail";
  svg.append(layer);
  const item = (kind, attrs) => {
    const node = document.createElementNS(svg.namespaceURI,kind);
    for (const [k,v] of Object.entries(attrs)) node.setAttribute(k, v);
    layer.append(node);
    return node;
  };
  layer.setAttribute("pointer-events","none");
  const area = nodes.reduce((n, r) => n + Number(r.dataset.area), 0);
  if (Math.abs(w*h-area) > .01*nodes.length || nodes.some((n,i) => Math.abs(rooms[i].w*rooms[i].h-Number(n.dataset.area))>.01)) {
    const region = {x:focus.x-1,y:focus.y-1,width:focus.w+2,height:focus.h+2};
    const mask = item("mask",{id:"unit-shape",maskUnits:"userSpaceOnUse",...region});
    mask.append(item("rect",{...region,fill:"white"}));
    for (const n of nodes) mask.append(item("path",{d:n.getAttribute("d"),stroke:"black","stroke-width":.28,fill:"black"}));
    item("rect",{...region,mask:"url(#unit-shape)",fill:"white"});
    rooms = [{x,y,w,h}];
  } else {
    const path = "M-100000 -100000h200000v200000h-200000Z M" + (x-.09) + " " + (y-.09) + "h" + (w+.18) + "v" + (h+.18) + "h-" + (w+.18) + "Z";
    item("path",{d:path,fill:"white","fill-rule":"evenodd"});
  }
  const line = (x1,y1,x2,y2,weight=.012) => item("line",{x1,y1,x2,y2,stroke:"#415452","stroke-width":weight});
  for (const horizontal of [true,false]) for (const far of [false,true]) {
    const at = horizontal ? y + (far ? h : 0) : x + (far ? w : 0);
    const offset = far ? 1 : -1;
    const cuts = new Set();
    for(const r of rooms){
      const edge = horizontal ? r.y + (far ? r.h : 0) : r.x + (far ? r.w : 0);
      if(Math.abs(edge-at) > .0001) continue;
      const start = horizontal ? r.x : r.y;
      cuts.add(+start.toFixed(5));
      cuts.add(+(start + (horizontal ? r.w : r.h)).toFixed(5));
    }
    const marks = [...cuts].sort((a,b)=>a-b);
    const point = (v, s=0) => horizontal ? [v, at + offset*s] : [at + offset*s,v];
    if(marks.length < 2) continue;
    line(...point(marks[0]-.06,.46),...point(marks.at(-1)+.06,.46));
    marks.forEach((v,i)=>{
      line(...point(v,.17),...point(v,.55));
      line(...point(v-.05,.46+.05*offset),...point(v+.05,.46-.05*offset),.021);
      if(!i) return;
      const [tx,ty] = point((marks[i-1]+v)/2,.46);
      const transform = "translate(" + tx + " " + ty + ") rotate(" + (horizontal ? 0 : -90) + ")";
      const size = v - marks[i-1];
      const text = drawing.dimensions === "mm" ? String(Math.round(size * 1000)) :
        drawing.dimensions === "cm" ? String(Math.round(size * 1000)/10) : size.toFixed(2);
      if (size > .105 * text.length) item("text",{transform,y:-.055,"font-size":.155,"text-anchor":"middle",fill:"#20322f"}).textContent=text;
    });
  }
}
function fit(){
  zoom = 1;
  svg.querySelector("#detail")?.remove();
  svg.querySelector("#measurements")?.remove();
  firstPoint = null;
  let b = focus;
  if (unit.value && !pressed("routes")) {
    const nodes = roomNodes().filter(el => el.dataset.unit === unit.value);
    const rooms = nodes.map(boxOf);
    const x = Math.min(...rooms.map(r => r.x)), y = Math.min(...rooms.map(r => r.y));
    const w = Math.max(...rooms.map(r => r.x+r.w))-x, h = Math.max(...rooms.map(r => r.y+r.h))-y;
    isolate(rooms,x,y,w,h,nodes);
    b = {x:x-.83,y:y-.83,w:w+1.66,h:h+1.66};
  }
  svg.setAttribute("width", "1600");
  svg.setAttribute("height", String(1600 * b.h / b.w));
  frame = b;
  pan = {...b};
  view();
  describe();
}
function view(){
  svg.setAttribute("viewBox",[pan.x,pan.y,pan.w,pan.h].join(" "));
  $("out").disabled = zoom <= 1;
  $("in").disabled = zoom >= 32;
  svg.classList.toggle("zoomed", zoom > 1);
}
function magnify(factor){
  paper.scrollIntoView({block:"nearest"});
  const next = Math.min(32,Math.max(1,zoom * factor));
  if (next === 1) { fit();return; }
  const scale = zoom / next;
  pan.x += (1-scale)*pan.w/2;
  pan.y += (1-scale)*pan.h/2;
  pan.w *= scale;
  pan.h *= scale;
  zoom = next;
  view();
}
let drag = null, dragged = false;
paper.addEventListener("pointerdown",e => {
  dragged = false;
  if (svg && zoom > 1) drag = {x:e.clientX,y:e.clientY,view:{...pan},scale:svg.getScreenCTM().a};
});
paper.addEventListener("pointermove",e => {
  if (!drag) return;
  const dx = e.clientX-drag.x, dy = e.clientY-drag.y;
  if (!dragged && Math.hypot(dx,dy) < 5) return;
  dragged = true;
  paper.setPointerCapture(e.pointerId);
  const bound = (v,a,l) => Math.min(a + l*zoom - l, Math.max(a, v));
  pan.x = bound(drag.view.x - dx/drag.scale, frame.x, pan.w);
  pan.y = bound(drag.view.y - dy/drag.scale, frame.y, pan.h);
  view();
});
for (const name of ["pointerup","pointercancel","lostpointercapture"]) paper.addEventListener(name,() => drag = null);

function layer(id) {
  svg.querySelector("#"+id)?.remove();
  const group = document.createElementNS(svg.namespaceURI,"g");
  group.id = id;
  group.setAttribute("pointer-events","none");
  svg.append(group);
  return (tag, attributes) => {
    const node = document.createElementNS(svg.namespaceURI,tag);
    for(const [key,value] of Object.entries(attributes)) node.setAttribute(key,value);
    group.append(node);
    return node;
  };
}
const onSheet = p => [p.x-drawing.minX, drawing.maxY-p.y];
const pathOf = points => "M" + points.map(p => onSheet(p).join(" ")).join("L");
function evidence(room){
  svg.querySelector("#analysis")?.remove();
  if (!choice || mode !== "plan") return;
  const draw = layer("analysis");
  if (pressed("routes")) {
    for (const route of choice.routes) {
      const match = route.unit === unit.value;
      const color = match ? "#b94819" : "#126f5d";
      const d = pathOf(route.path);
      draw("path",{d,fill:"none",stroke:"white","stroke-width":.12,"stroke-linejoin":"round"});
      draw("path",{d,fill:"none",stroke:color,"stroke-width":.065,"stroke-linejoin":"round","stroke-linecap":"round"});
      const [cx,cy] = onSheet(route.path[0]);
      draw("circle",{cx,cy,r:.105,fill:color,stroke:"white","stroke-width":.025});
    }
  } else if (room && room.clearRectangle?.length) {
    if (room.reserved && pressed("fittings") && !target()) {
      draw("path",{d:pathOf(room.reserved)+"Z",fill:"#137361","fill-opacity":.08,stroke:"#137361","stroke-width":.017,"stroke-dasharray":".045 .04"});
    }
    draw("path",{d:pathOf(room.clearRectangle)+"Z",fill:"none",stroke:"#137361","stroke-width":.026,"stroke-dasharray":".095 .07"});
  }
}
function measure(on){
  press("measure", on);
  svg.classList.toggle("measuring", on);
  svg.querySelector("#measurements")?.remove();
  firstPoint = null;
  if (on) notice("Choose two points on the drawing.");
  else $("message").hidden = true;
}
paper.addEventListener("click", e => {
  if (!svg || !pressed("measure") || dragged) return;
  const pt = new DOMPoint(e.clientX,e.clientY).matrixTransform(svg.getScreenCTM().inverse());
  const s = 1/svg.getScreenCTM().a;
  const draw = layer("measurements");
  const marker = p => draw("circle",{cx:p.x,cy:p.y,r:s*4,stroke:"white","stroke-width":s*1.5,fill:"#984015"});
  marker(pt);
  if (!firstPoint) { firstPoint = pt; $("message").hidden = true; return; }
  const a = firstPoint;
  firstPoint = null;
  const dist = Math.hypot(a.x-pt.x,a.y-pt.y);
  draw("line",{x1:a.x,x2:pt.x,y1:a.y,y2:pt.y,stroke:"#984015","stroke-width":s*2});
  marker(a);
  const x = (a.x + pt.x)/2, y = (a.y + pt.y)/2 - 12*s;
  draw("text",{x,y,"font-size":s*14,"font-family":"system-ui","font-weight":600,"text-anchor":"middle",
    "paint-order":"stroke",stroke:"white","stroke-width":4*s,fill:"#843914"}).textContent = dist.toFixed(2)+" m";
});
function element(type, value) {
  const node = document.createElement(type);
  if (value != null) node.textContent = value;
  return node;
}
function stat(name, value, warn = false) {
  const row = element("div");
  row.className = "stat" + (warn ? " warn" : "");
  row.append(element("span",name),element("strong",value));
  $("facts").append(row);
}
function action(text, handler, active) {
  const button = element("button",text);
  button.onclick = handler;
  if (active != null) button.setAttribute("aria-pressed", String(active));
  return button;
}
function describe() {
  const nodes = roomNodes();
  for (const el of nodes) {
    el.classList.toggle("chosen",el.dataset.room === selected);
    el.classList.toggle("kept",onFloor() && (pins.has(el.dataset.room) || pins.has(el.dataset.unit)));
    const visible = !unit.value || pressed("routes") || unit.value === el.dataset.unit;
    el.setAttribute("tabindex",visible ? "0" : "-1");
    el.style.pointerEvents = visible ? "" : "none";
  }
  for(const el of svg.querySelectorAll("[data-zone]")) {
    el.classList.toggle("chosen",el.dataset.zone === selectedZone);
    el.classList.toggle("kept",onFloor() && pins.has(el.dataset.zone));
    el.setAttribute("tabindex",unit.value ? "-1" : "0");
    el.style.pointerEvents = unit.value && !pressed("routes") ? "none" : "";
  }
  const room = nodes.find(el => el.dataset.room === selected);
  const detail = choice?.rooms.find(r => r.id === selected);
  const zone = choice?.zones.find(z => z.id === selectedZone);
  const route = choice?.routes.find(r => r.unit === unit.value);
  const parts = [];
  if (address) parts.push(address);
  if (original()) parts.push("Before");
  if (mode === "changes") parts.push("Changes");
  if (unit.value) parts.push(label(unit.value));
  if (room) parts.push(room.dataset.label,room.dataset.area + " m²");
  else if (zone) parts.push(label(zone.id),zone.area + " m²");
  else if (unit.value) {
    const area = nodes.filter(el => el.dataset.unit === unit.value).reduce((a,el) => a + Number(el.dataset.area),0);
    parts.push(area.toFixed(1) + " m²");
  } else if (!drawing) parts.push("Select a building");
  else parts.push(unit.hidden ? "Select a room" : "Select an apartment");
  $("readout").textContent = parts.join("  ·  ");
  $("subject").textContent = !drawing ? "Site overview" : mode === "changes" ? "Revision" : room ? label(room.dataset.label.toLowerCase()) :
    zone ? label(zone.kind) : unit.value ? "Apartment" : optionName(choice.variantId);
  $("facts").replaceChildren();
  $("insight").hidden = true;
  $("clear").hidden = !selectedId();
  if (!drawing) {
    const rows = blocks.flatMap(b => b.levels.map(k => data.drawings[k].choices[0].metrics));
    stat("Buildings",blocks.filter(b=>!b.wingOf).length);
    if (blocks.some(b=>b.wingOf)) stat("Additional wings",blocks.filter(b=>b.wingOf).length);
    stat("Storeys",rows.length);
    stat("Apartments",rows.reduce((n,r) => n+r.homes,0).toLocaleString());
    stat("Gross floor area",Math.round(rows.reduce((n,r) => n+r.grossM2,0)).toLocaleString()+" m²");
    if (data.scope?.length) stat("Revised levels",data.scope.length);
  } else if (mode === "changes") {
    stat("Objects added",drawing.added);
    stat("Modified",drawing.modified);
    stat("Removed",drawing.removed);
    insight("Black shows new work. Dashed lines show removals. Grey shows retained geometry.");
  } else if (original()) {
    insight("Previous drawing. Choose After to prepare edits on the current design.");
  } else if (detail) {
    stat("Usable area",format(detail.usableM2,2)+" m²");
    stat("Clear rectangle",format(detail.shortM,2)+" × "+format(detail.longM,2)+" m");
    if (detail.glassM2) {
      const turn = block ? block.angleDegrees ?? block.rotation : 0;
      const bearings = detail.orientation.map(d => ["N","NE","E","SE","S","SW","W","NW"][Math.round((d-turn+360)/45)%8]);
      stat("Glazing",format(detail.glassM2,2)+" m² · "+[...new Set(bearings)].join(", "));
    } else if (detail.habitable) stat("Glazing","None",true);
    if (detail.item) {
      stat(label(detail.item)+" fit",detail.fits ? "Fits" : "Review",!detail.fits);
      const size = format(detail.widthM,2)+" × "+format(detail.depthM,2)+" m";
      insight((detail.fits ? "Space for " : "No clear fit found for ")+size+" with "+format(detail.approachM,2)+" m approach.");
    }
    if (detail.privacy) stat("Access",detail.privacy,true);
    if (detail.shaftGapM != null) stat("Shaft gap",format(detail.shaftGapM,2)+" m");
    if (route) stat("Walk to core",format(route.distanceM,2)+" m");
  } else if (zone) {
    stat("Reference", zone.id);
  } else if (unit.value) {
    const rooms = choice.rooms.filter(r => nodes.some(el => el.dataset.room === r.id && el.dataset.unit === unit.value));
    stat("Usable area",format(rooms.reduce((sum,r) => sum+r.usableM2,0),2)+" m²");
    stat("Rooms",rooms.length);
    stat("Bedrooms",rooms.filter(r => r.use === "bedroom").length);
    if (route) stat("Walk to core",format(route.distanceM,2)+" m");
  } else {
    const m = choice.metrics;
    stat("Apartments",m.homes);
    stat("Gross floor area",format(m.grossM2)+" m²");
    stat("Usable rooms",format(m.usableM2)+" m²");
    if (m.accessM != null) stat("Mean walk to core",format(m.accessM,2)+" m");
    if (m.familyAccessM != null) stat("Three bedrooms or more",format(m.familyAccessM,2)+" m");
    if (onFloor() && drawing.print.smallLabels) stat("Small print labels",drawing.print.smallLabels,true);
    if (listing) insight(drawing.feasible+" of "+drawing.tested+" feasible · "+drawing.choices.length+" distinct options shown");
    else if (data.scope?.length > 1 && data.scope.includes(address)) insight("Revised together · " + data.scope.join(", "));
  }
  if (pressed("routes")) insight("Along the shared circulation axes from each front door to the nearest core door.");
  drawOptions();
  reviewIssues();
  protections(room,zone);
  evidence(detail);
  showTarget();
  resetCopy();
}
function reviewIssues() {
  const panel = $("issues");
  panel.hidden = true;
  if (mode !== "plan" || listing || selectedZone) return;
  const flagged = r => r.fits === false || r.privacy || r.habitable && !r.glassM2;
  if (!drawing) {
    // Repeated levels use identical drawings. Show one link per affected plan, with the number of copies.
    const groups = new Map();
    for (const b of blocks) b.levels.forEach((key,i) => {
      if (!groups.has(key)) groups.set(key,{b,i,copies:0,count:data.drawings[key].choices[0].rooms.filter(flagged).length});
      groups.get(key).copies++;
    });
    const affected = [...groups.values()].filter(g => g.count);
    if (!affected.length) return;
    panel.hidden = false;
    $("issueTitle").textContent = affected.length + (affected.length === 1 ? " floor type" : " floor types") + " to review";
    $("issueList").replaceChildren(...affected.map(({b,i,copies,count}) => {
      const levels = copies === 1 ? "" : " · " + copies + " levels";
      return action(addressOf(b,i) + " · " + count + (count === 1 ? " room" : " rooms") + levels, () => {
        openBlock(b.id,i+1);
        panel.open = true;
      });
    }));
    return;
  }
  const rows = choice.rooms.filter(r => (!unit.value || r.unit === unit.value) && flagged(r));
  if (!rows.length) return;
  panel.hidden = false;
  $("issueTitle").textContent = rows.length + (rows.length === 1 ? " room" : " rooms") + " to review";
  $("issueList").replaceChildren();
  for (const r of rows) {
    const reason = r.privacy || (r.fits === false ? label(r.item)+" fit" : "No glazing");
    const button = action([label(r.id),reason].join(" · "), () => {
      selected = r.id;
      selectedZone = "";
      if (!unit.hidden) unit.value = r.unit;
      panel.open = false;
      fit();
      paper.scrollIntoView({block:"nearest"});
    });
    $("issueList").append(button);
  }
}
function insight(value) {
  $("insight").textContent = value;
  $("insight").hidden = false;
}
function drawOptions() {
  press("options", listing);
  $("optionList").hidden = !listing;
  $("optionList").replaceChildren();
  if (!listing) return;
  for(const entry of drawing.choices) {
    const m = entry.metrics;
    const button = action(optionName(entry.variantId)+(entry.variantId === drawing.current ? " · Current" : ""), () => {
      choice = entry;
      selected = selectedZone = "";
      show("");
    }, entry === choice);
    button.dataset.variant = entry.variantId;
    const facts = [format(m.usableM2,1)+" m² usable"];
    if (m.accessM != null) facts.push(format(m.accessM,2)+" m mean walk");
    if (m.familyAccessM != null) facts.push(format(m.familyAccessM,2)+" m for larger homes");
    button.append(element("span",entry.reason),element("span",facts.join(" · ")));
    $("optionList").append(button);
  }
}
function protections(room,zone) {
  $("actions").hidden = !onFloor();
  if (!onFloor()) { $("shift").open = false;return; }
  $("pins").replaceChildren();
  $("selections").replaceChildren();
  const toggle = id => {
    if (pins.has(id)) pins.delete(id);
    else pins.add(id);
    describe();
  };
  const button = (key,noun) => action((pins.has(key) ? "Release " : "Keep ") + noun,() => toggle(key), pins.has(key));
  if (room) $("pins").append(button(selected,"room"));
  if (zone) $("pins").append(button(selectedZone,zone.kind));
  if (unit.value) $("pins").append(button(unit.value,"apartment"));
  $("fixedTitle").textContent = pins.size ? "Kept fixed · "+pins.size : "Keep fixed";
  const list = new Map([["outline","Outline"],["facade","Façade"]]);
  if (drawing.grid) list.set("grid","Grid");
  if (choice.zones.some(z => ["core","stair","lift","shaft"].includes(z.kind))) list.set("cores","Cores");
  if (choice.zones.some(z => ["corridor","landing","gallery"].includes(z.kind))) list.set("circulation","Circulation");
  for (const id of pins) if (!list.has(id)) list.set(id,label(id));
  for (const [id,name] of list) {
    const row = element("div");
    row.className = "stat";
    const change = action(pins.has(id) ? "Release" : "Keep", () => toggle(id), pins.has(id));
    change.setAttribute("aria-label",change.textContent + " " + name);
    row.append(element("span",name),change);
    $("selections").append(row);
  }
  const guides = drawing.moves[selected] || [];
  const previous = $("direction").value;
  $("shift").hidden = !room || !guides.length || pins.has(selected) || pins.has(unit.value);
  if ($("shift").hidden) $("shift").open = false;
  options($("direction"),guides.map(g => [g.target,g.label]));
  if (guides.some(g => g.target === previous)) $("direction").value = previous;
  $("hold").onclick = () => { const guide = target(); if (guide) toggle(guide.feature); };
}

function showTarget() {
  if (!svg) return;
  svg.querySelector("#guide")?.remove();
  const guide = target();
  if (!guide) return;
  const draw = layer("guide"), locked = pins.has(guide.feature);
  const color = locked ? "#364f93" : "#b94819";
  const length = Number($("distance").value)/100;
  const offset = p => ({x:p.x + guide.direction.x*length, y:p.y + guide.direction.y*length});
  const segment = [guide.start,guide.end];
  draw("path",{d:pathOf(segment),stroke:color,"stroke-width":.085,"stroke-linecap":"round",fill:"none"});
  $("hold").textContent = locked ? "Release" : "Keep fixed";
  $("move").disabled = locked;
  $("distance").disabled = locked;
  const along = !guide.label.endsWith(" wall");
  $("moveHint").textContent = locked ? "This element is fixed." : along ?
    "The arrow follows the host wall. Use a negative value to reverse it." : "Positive grows the room. Negative shrinks it.";
  if (locked || !length || !$("distance").checkValidity()) return;
  draw("path",{d:pathOf(segment.map(offset)),stroke:color,"stroke-width":.046,"stroke-dasharray":".06 .065",fill:"none"});
  const [a,b] = segment.map(onSheet);
  const x = (a[0]+b[0])/2, y = (a[1]+b[1])/2;
  const angle = Math.atan2(-guide.direction.y,guide.direction.x)*180/Math.PI + (length < 0 ? 180 : 0);
  const size = Math.min(.13,Math.max(.035,5/svg.getScreenCTM().a));
  draw("path",{transform:"translate("+x+" "+y+") rotate("+angle+") scale("+size+")",
    d:"M0 -0.5H3V-1.6L5 0 3 1.6V.5H0Z",fill:color,stroke:"white","stroke-width":.2});
}
$("direction").onchange = $("distance").oninput = showTarget;
$("shift").ontoggle = () => {
  if (!svg) return;
  evidence(choice?.rooms.find(r => r.id === selected));
  showTarget();
};
function requestData() {
  return {
    schemaVersion:"plan-studio-request-1.0", basis:data.basis, level:level(), focus:selectedId() || undefined,
    variantId:changedOption() ? choice.variantId : undefined, moves, keep:additions(), release:toggled(),
    comment:$("note").value.trim() || undefined
  };
}
function resetCopy() {
  const hasChanges = Boolean(pending());
  $("manual").hidden = true;
  $("copy").textContent = "Copy request";
  $("copy").disabled = $("request").disabled = !hasChanges && !$("note").value.trim();
  $("queue").hidden = !hasChanges;
  $("apply").hidden = !live || !hasChanges;
  $("pending").textContent = [
    ...(changedOption() ? ["Choose " + optionName(choice.variantId)] : []),
    ...additions().map(id => "Keep " + label(id)), ...toggled().map(id => "Release " + label(id)),
    ...moveLabels
  ].join("\n");
  building.disabled = floor.disabled = hasChanges;
  $("options").disabled = moves.length > 0;
  $("compare").disabled = $("changes").disabled = hasChanges;
  $("example").disabled = $("open").disabled = hasChanges;
}
$("copy").onclick = async () => {
  const detail = [data.name,address,unit.value,selected || selectedZone,target()?.feature].filter(Boolean).join(" / ");
  const context = original() ? " I am looking at the previous sketch." : "";
  const intent = requestData();
  const commands = [];
  if (intent.level) commands.push("--level "+intent.level);
  if (intent.variantId) commands.push("--variant-id "+intent.variantId);
  for(const arg of intent.keep) commands.push("--keep "+JSON.stringify(arg));
  for(const arg of intent.release) commands.push("--release "+JSON.stringify(arg));
  for(const arg of intent.moves) commands.push("--move "+JSON.stringify(arg));
  const request = ["Use Plan Studio to revise " + detail + "." + context, intent.comment,
    ...commands, "Use the matching design.plan.json. Keep unrelated geometry unchanged and show the revised sketch.",
    "Review basis " + intent.basis].filter(Boolean).join("\n");
  try {
    await navigator.clipboard.writeText(request);
    $("copy").textContent = "Copied";
  } catch {
    $("manual").hidden = false;
    $("manual").value = request;
    $("manual").focus();
    $("manual").select();
  }
};
$("note").oninput = resetCopy;
building.onchange = () => openBlock(building.value);
floor.onchange = () => openFloor();
$("range").onchange = scopeList;
unit.onchange = () => {
  selected = selectedZone = "";
  listing = false;
  fit();
};
$("fit").onclick = $("clear").onclick = () => { selected = selectedZone = unit.value = ""; fit(); };
$("in").onclick = () => magnify(1.6);
$("out").onclick = () => magnify(.625);
$("fittings").onclick = () => { press("fittings",!svg.classList.toggle("clean"));describe(); };
$("routes").onclick = () => { press("routes", !pressed("routes")); fit(); };
$("measure").onclick = () => measure(!pressed("measure"));
function viewMode(next) {
  mode = mode === next ? "plan" : next;
  listing = false;
  show(unit.value);
}
$("compare").onclick = () => viewMode("before");
$("changes").onclick = () => viewMode("changes");
$("options").onclick = () => {
  listing = !listing;
  selected = selectedZone = unit.value = "";
  fit();
  if (listing) $("optionList").scrollIntoView({block:"nearest"});
};
$("move").onclick = () => {
  const cm = Number($("distance").value);
  if (!cm || !$("distance").checkValidity()) { notice("Use a non-zero whole number of centimetres."); return; }
  if (moves.length >= 32) { notice("Finish the current revision first."); return; }
  const guide = target();
  if (!guide || pins.has(guide.feature)) return;
  const room = roomNodes().find(el => el.dataset.room === selected);
  const name = [unit.value && label(unit.value),room?.dataset.label,guide.label].filter(Boolean).join(" · ");
  const angle = Math.atan2(guide.direction.y*cm,guide.direction.x*cm);
  const way = ["right","up right","up","up left","left","down left","down","down right"][(Math.round(angle*4/Math.PI)+8)%8];
  moveLabels.push(name + " · " + Math.abs(cm) + " cm " + way);
  moves.push(guide.target+"="+(cm*guide.sign)/100);
  $("shift").open = false;
  resetCopy();
  $("pending").scrollIntoView({block:"nearest"});
};
$("discard").onclick = () => {
  clearDraft();
  choice = drawing.choices[0];
  $("message").hidden = true;
  show(unit.value);
};
function download(name, text, mime = "application/json") {
  const file = text instanceof Blob ? text : new Blob([text],{type:mime});
  const url = URL.createObjectURL(file);
  const a = element("a");
  a.href = url;
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url),30000);
}
function relative(name) {
  const a = element("a");
  linkFile(a,name);
  a.click();
}
function linkFile(a,name) {
  a.href = name;
  a.download = name.split("/").at(-1);
  // Browsers can open adjacent file: URLs instead of downloading them. Never
  // navigate away from the drawing and discard the user's pending changes.
  if (location.protocol === "file:") {
    a.target = "_blank";
    a.rel = "noopener";
  }
}
function updateFiles() {
  const base = block ? "plans/" + encodeURIComponent(type) + "/" : "";
  $("sheet").hidden = $("dxf").hidden = live || !drawing || !onFloor();
  linkFile($("sheet"),base + "print.svg");
  linkFile($("dxf"),base + "plan.dxf");
  $("ifc").hidden = live;
  linkFile($("ifc"),data.site ? "site.ifc" : "plan.ifc");
  $("ifc").textContent = data.site ? "Whole site · IFC" : "Model · IFC";
  $("zip").hidden = !live;
}
$("project").onclick = () => {
  if (pending()) notice("The saved project excludes pending changes. Save the request separately.");
  if (live) download("design.plan.json",state.document);
  else relative("design.plan.json");
};
$("vector").onclick = () => download(!drawing ? "site.svg" : mode === "plan" ? choice.variantId+".svg" : mode+".svg",vector(),"image/svg+xml");
$("request").onclick = () => download("request.json",JSON.stringify(requestData(),null,2));
document.addEventListener("click", e => {
  if (!e.target.closest("#save>summary")) $("save").open = false;
});
document.addEventListener("keydown", e => {
  if (e.key === "Escape") {
    if ($("save").open) $("save").open = false;
    else if (pressed("measure")) measure(false);
    else if (listing) $("options").click();
    else if (svg) $("clear").click();
    $("message").hidden = true;
  }
});
function loading(on, text) {
  busy = on;
  $("loading").hidden = !on;
  $("loading").textContent = text || "";
  document.querySelector("main").inert = on;
  document.querySelector("header").inert = on;
  if (on) $("message").hidden = true;
}
async function post(operation, body) {
  const response = await fetch("/api/studio/"+operation,{
    method:"POST", headers:{"Content-Type":"application/json"}, body:JSON.stringify(body)
  });
  if (!response.ok) {
    const f = await response.json().catch(() => ({}));
    const problem = f.diagnostics?.[0];
    throw new Error(problem?.message || f.message || f.detail ||
      (response.status === 413 ? "This file is too large." : "Could not open this design."));
  }
  return operation === "bundle" ? response.blob() : response.json();
}
function snapshot() {
  return {state, place:locationNow(), note:$("note").value};
}
async function openProject(body, edit = false) {
  if (busy) return;
  loading(true,edit ? "Checking changes…" : "Preparing drawing…");
  try {
    const result = await post("review",body);
    const previous = state ? snapshot() : null;
    if (previous) stack.push(previous);
    if (stack.length > 12) stack.shift();
    future.length = 0;
    if (!edit) $("note").value = "";
    restore({...result,source:body},edit ? previous.place : null);
    if (edit) notice($("note").value.trim() ? "Applied the queued changes. Your note is still for the agent." :
      "Revision checked. Save the project to keep it.");
  } catch (error) {
    notice(error.message,true);
  } finally { loading(false); $("example").value = ""; }
}
function travel(from, to) {
  if (!from.length || busy) return;
  if (pending()) { notice("Finish or discard pending changes first.");return; }
  to.push(snapshot());
  const record = from.pop();
  $("note").value = record.note;
  restore(record.state,record.place);
  $("message").hidden = true;
}
async function openFile(file) {
  if (!file || busy) return;
  if (pending()) {notice("Finish or discard pending changes first.");return;}
  if (file.size > 16*1024*1024 || !file.name.toLowerCase().endsWith(".json")) {
    notice("Choose a Plan Studio project or JSON brief up to 16 MB."); return;
  }
  try { await openProject({document:await file.text()}); }
  catch { notice("Could not read the file."); }
}
function connect() {
  $("live").hidden = false;
  $("open").onclick = () => $("file").click();
  $("file").onchange = e => { openFile(e.target.files[0]); e.target.value = ""; };
  $("example").onchange = e => { if (e.target.value) openProject({sample:e.target.value}); };
  $("undo").onclick = () => travel(stack,future);
  $("redo").onclick = () => travel(future,stack);
  $("apply").onclick = () => {
    const change = requestData();
    delete change.comment;
    openProject({document:state.document,change},true);
  };
  $("zip").onclick = async () => {
    if (pending()) {notice("Finish or discard pending changes first.");return;}
    loading(true,"Preparing drawings and model…");
    try { download("plan-studio.zip",await post("bundle",state.source)); }
    catch (error) { notice(error.message,true); }
    finally { loading(false); }
  };
  window.addEventListener("dragover",e => {
    e.preventDefault();
    if(e.dataTransfer.types.includes("Files")) document.body.classList.add("drop");
  });
  window.addEventListener("dragleave",e => { if(!e.relatedTarget) document.body.classList.remove("drop"); });
  window.addEventListener("drop",e => {
    e.preventDefault();
    document.body.classList.remove("drop");
    openFile(e.dataTransfer.files[0]);
  });
  openProject({sample:"landing"});
}
if (live) connect();
else restore({data:embedded});
