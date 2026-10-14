# EBA Floor Plan Engine - Grasshopper component
#
# Calls the local Floor Plan Studio server (scripts/run-web.ps1 or .sh) and returns a ranked variant
# as Rhino geometry, ready to preview or bake. Works in Rhino 7 (GhPython, IronPython 2.7) and
# Rhino 8 (GhPython or the Python 3 Script component). No packages to install.
#
# Inputs (type hint, access):
#   brief     (str,     item) - e.g. "2 BHK apartment with a study" or "40 x 22 m floor, mostly one-beds"
#   plate     (Curve,   item) - optional: closed polyline, the floor plate (replaces the brief's plate)
#   cores     (Curve,   list) - optional: closed polylines, stair/lift cores inside the plate
#   entry     (Point3d, item) - optional: main entrance on the plate edge
#   input     (str,     item) - optional: an engine input document (JSON text or a .json path); wins over brief
#   run       (bool,    item) - generate when True
#   bake      (bool,    item) - bake the shown variant to Rhino layers FP::*
#   variant   (int,     item) - ranked variant to show, 0 = best
#   seed      (int,     item) - optional layout seed
#   variants  (int,     item) - optional number of variants (1-12)
#   base_url  (str,     item) - optional server URL, default http://127.0.0.1:5127
#
# Outputs:
#   status, rooms, room_names, room_areas, units, unit_names, walls, wall_widths,
#   doors, windows, corridors, labels_text, labels_pts
#   Doors and windows are LineCurves across their opening span. Units are metres in world XY.

import json
import os

try:  # Rhino 8 Python 3 / CPython
    from urllib.request import Request, urlopen
    from urllib.error import HTTPError
except ImportError:  # Rhino 7 IronPython 2.7
    from urllib2 import Request, urlopen, HTTPError

try:
    import Rhino
    import Rhino.Geometry as rg
    import scriptcontext as sc
    import System
    IN_RHINO = True
except ImportError:
    Rhino = rg = sc = System = None
    IN_RHINO = False

DEFAULT_URL = "http://127.0.0.1:5127"
OUTPUTS = ("status", "rooms", "room_names", "room_areas", "units", "unit_names", "walls", "wall_widths",
           "doors", "windows", "corridors", "labels_text", "labels_pts")
LAYERS = {
    "units": ("FP::Units", (250, 100, 0)),
    "rooms": ("FP::Rooms", (90, 90, 90)),
    "corridors": ("FP::Circulation", (120, 160, 200)),
    "walls": ("FP::Walls", (20, 20, 20)),
    "doors": ("FP::Doors", (200, 80, 40)),
    "windows": ("FP::Windows", (40, 140, 200)),
    "labels": ("FP::Labels", (90, 90, 90)),
}


def http_json(url, payload=None, timeout=120):
    request = Request(url)
    request.add_header("Accept", "application/json")
    data = None
    if payload is not None:
        data = json.dumps(payload).encode("utf-8")
        request.add_header("Content-Type", "application/json")
    try:
        body = urlopen(request, data, timeout).read()
    except HTTPError as error:
        body = error.read()
        if isinstance(body, bytes):
            body = body.decode("utf-8", "replace")
        try:
            detail = json.loads(body).get("detail") or body
        except ValueError:
            detail = body
        raise RuntimeError("HTTP {0}: {1}".format(error.code, detail))
    if isinstance(body, bytes):
        body = body.decode("utf-8")
    return json.loads(body)


def ring(points):
    """[(x, y), ...] -> closed engine ring in metres, rounded to the millimetre."""
    pts = [{"x": round(float(x), 3), "y": round(float(y), 3)} for x, y in points]
    if pts and (pts[0]["x"] != pts[-1]["x"] or pts[0]["y"] != pts[-1]["y"]):
        pts.append(dict(pts[0]))
    return pts


def curve_points(curve):
    """Corner points of a closed polyline curve (in metres; set the Rhino document to metres)."""
    ok, polyline = curve.TryGetPolyline()
    if not ok:
        raise ValueError("Plate and cores must be closed polylines (no arcs or splines).")
    pts = [(p.X, p.Y) for p in polyline]
    if len(pts) > 1 and abs(pts[0][0] - pts[-1][0]) < 1e-9 and abs(pts[0][1] - pts[-1][1]) < 1e-9:
        pts = pts[:-1]
    if len(pts) < 3:
        raise ValueError("A closed polyline needs at least 3 corners.")
    return pts


def with_geometry(engine_input, plate_pts=None, core_pts=None, entry=None):
    """A copy of an engine input with the plate, cores and entry replaced by geometry drawn in Rhino."""
    doc = json.loads(json.dumps(engine_input))
    access = doc.setdefault("access", {})
    if plate_pts:
        doc["floorplate"] = {"outer": {"id": "plate", "points": ring(plate_pts)}, "holes": []}
        doc["fixedElements"] = []
        for key in ("entryPoints", "verticalCoreAccess", "corridorStartPoints", "corridorEndPoints", "corridorCenterlines"):
            access[key] = []
        doc["facade"] = {"segments": [], "daylightCapableEdges": [], "nonDaylightEdges": []}
    if core_pts:
        doc["fixedElements"] = [
            {"id": "core-{0:02d}".format(i + 1), "type": "core", "blocksGeneration": True,
             "polygon": {"id": "core-{0:02d}".format(i + 1), "points": ring(pts)}}
            for i, pts in enumerate(core_pts)
        ]
        access["verticalCoreAccess"] = []
    if entry is not None:
        access["entryPoints"] = [{"x": round(float(entry[0]), 3), "y": round(float(entry[1]), 3)}]
    return doc


def read_input(text):
    """An engine input from JSON text or a file path; a studio plan document yields its input."""
    text = (text or "").strip()
    if not text:
        return None
    if not text.startswith("{") and os.path.isfile(text):
        with open(text, "rb") as handle:
            text = handle.read().decode("utf-8-sig")
    doc = json.loads(text)
    return doc["input"] if isinstance(doc, dict) and "variant" in doc and "input" in doc else doc


def generate(base_url, brief=None, engine_input=None, plate_pts=None, core_pts=None, entry=None, seed=None, variants=None):
    """Builds the request and calls /api/generate; returns the response."""
    base = (base_url or DEFAULT_URL).rstrip("/")
    if engine_input is None and (plate_pts or core_pts or entry is not None):
        # Geometry from Rhino, program from the brief: the server turns the brief into an input first.
        engine_input = http_json(base + "/api/brief", {"text": brief or ""})["input"]
    request = {}
    if engine_input is not None:
        request["input"] = with_geometry(engine_input, plate_pts, core_pts, entry)
    elif (brief or "").strip():
        request["brief"] = brief.strip()
    else:
        raise ValueError("Give a brief, an input document or a plate curve.")
    if seed:
        request["seed"] = int(seed)
    if variants:
        request["variants"] = max(1, min(12, int(variants)))
    return http_json(base + "/api/generate", request)


def pick(response, index):
    ranked = (response.get("output") or {}).get("variants") or []
    if not ranked:
        return None
    return ranked[max(0, min(len(ranked) - 1, int(index or 0)))]


def pretty(name):
    return " ".join(part.capitalize() for part in str(name or "").replace("_", " ").split())


def _pt(p):
    return rg.Point3d(float(p["x"]), float(p["y"]), 0.0)


def _poly(points):
    pts = [_pt(p) for p in points or []]
    if len(pts) >= 3 and pts[0].DistanceTo(pts[-1]) > 1e-9:
        pts.append(rg.Point3d(pts[0]))
    return rg.PolylineCurve(pts)


def _line(seg):
    return rg.LineCurve(_pt(seg["start"]), _pt(seg["end"]))


def geometry(variant):
    """The variant as Rhino geometry, one list per output."""
    out = dict((name, []) for name in OUTPUTS if name != "status")
    for room in variant.get("rooms") or []:
        out["rooms"].append(_poly(room["polygon"]["points"]))
        out["room_names"].append(room.get("name") or pretty(room.get("roomType")))
        out["room_areas"].append(float(room.get("area") or 0))
    for unit in variant.get("units") or []:
        out["units"].append(_poly(unit["polygon"]["points"]))
        out["unit_names"].append(unit.get("name") or pretty(unit.get("type")))
    for corridor in variant.get("corridors") or []:
        out["corridors"].append(_poly(corridor["polygon"]["points"]))
    for wall in variant.get("walls") or []:
        out["walls"].append(_line(wall["centerline"]))
        out["wall_widths"].append(float(wall.get("thickness") or 0))
    for door in variant.get("doorsOpenings") or []:
        out["doors"].append(_line(door["span"]))
    for window in variant.get("windows") or []:
        out["windows"].append(_line(window["span"]))
    for label in variant.get("labels") or []:
        out["labels_text"].append(label.get("text") or "")
        out["labels_pts"].append(_pt(label["location"]))
    return out


def bake(variant):
    """Bakes the variant into the active Rhino document on FP::* layers; returns the object count."""
    doc = Rhino.RhinoDoc.ActiveDoc
    cache = {}

    def attributes(key, name, ident):
        layer_name, color = LAYERS[key]
        if layer_name not in cache:
            index = doc.Layers.FindByFullPath(layer_name, -1)
            if index < 0:
                parent_index = doc.Layers.FindByFullPath("FP", -1)
                if parent_index < 0:
                    parent = Rhino.DocObjects.Layer()
                    parent.Name = "FP"
                    parent_index = doc.Layers.Add(parent)
                layer = Rhino.DocObjects.Layer()
                layer.Name = layer_name.split("::")[-1]
                layer.ParentLayerId = doc.Layers[parent_index].Id
                layer.Color = System.Drawing.Color.FromArgb(*color)
                index = doc.Layers.Add(layer)
            cache[layer_name] = index
        attr = Rhino.DocObjects.ObjectAttributes()
        attr.LayerIndex = cache[layer_name]
        attr.Name = name or ""
        if ident:
            attr.SetUserString("fp.id", ident)
        return attr

    g = geometry(variant)
    count = 0
    for key, items, curves in (("units", variant.get("units"), g["units"]),
                               ("rooms", variant.get("rooms"), g["rooms"]),
                               ("corridors", variant.get("corridors"), g["corridors"]),
                               ("doors", variant.get("doorsOpenings"), g["doors"]),
                               ("windows", variant.get("windows"), g["windows"])):
        for item, curve in zip(items or [], curves):
            doc.Objects.AddCurve(curve, attributes(key, item.get("name") or item.get("kind") or key[:-1], item.get("id")))
            count += 1
    for wall, curve in zip(variant.get("walls") or [], g["walls"]):
        attr = attributes("walls", wall.get("layerType"), wall.get("id"))
        attr.SetUserString("fp.thickness", str(wall.get("thickness")))
        doc.Objects.AddCurve(curve, attr)
        count += 1
    for text, point in zip(g["labels_text"], g["labels_pts"]):
        doc.Objects.AddTextDot(text, point, attributes("labels", text, None))
        count += 1
    doc.Views.Redraw()
    return count


def summary(response, variant):
    metrics = variant.get("metrics") or {}
    text = "{0}: {1}/{2} valid - showing {3} ({4}, score {5:.3f}) - {6} units, {7:.0f} m2 net".format(
        response.get("status"), response.get("validVariantCount"), response.get("variantCount"),
        variant.get("variantId"), variant.get("status"), float(variant.get("score") or 0),
        metrics.get("unitCount", 0), float(metrics.get("netArea") or 0))
    if response.get("understood"):
        text += " - read: " + ", ".join(response["understood"])
    return text


def run_component(brief=None, plate=None, cores=None, entry=None, input_text=None, run=False, do_bake=False,
                  variant=0, seed=None, variants=None, base_url=None):
    result = dict((name, []) for name in OUTPUTS)
    if not run:
        result["status"] = "Set run to True to generate (start the server with scripts/run-web first)."
        return result
    try:
        plate_pts = curve_points(plate) if plate is not None else None
        core_pts = [curve_points(c) for c in (cores or []) if c is not None]
        entry_xy = (entry.X, entry.Y) if entry is not None else None
        response = generate(base_url, brief, read_input(input_text), plate_pts, core_pts, entry_xy, seed, variants)
    except Exception as error:  # surface everything on the canvas
        result["status"] = "Failed: {0} (server {1})".format(error, base_url or DEFAULT_URL)
        return result
    chosen = pick(response, variant)
    if chosen is None:
        errors = [d.get("message") for d in (response.get("output") or {}).get("diagnostics") or [] if d.get("severity") == "error"]
        result["status"] = "No variant ({0}): {1}".format(response.get("status"), "; ".join(errors))
        return result
    result.update(geometry(chosen))
    result["status"] = summary(response, chosen)
    if do_bake and IN_RHINO:
        previous = sc.doc
        sc.doc = Rhino.RhinoDoc.ActiveDoc
        try:
            result["status"] += " - baked {0} objects".format(bake(chosen))
        finally:
            sc.doc = previous
    return result


if IN_RHINO:
    _g = globals()
    _r = run_component(
        brief=_g.get("brief"), plate=_g.get("plate"), cores=_g.get("cores"), entry=_g.get("entry"),
        input_text=_g.get("input"), run=bool(_g.get("run")), do_bake=bool(_g.get("bake")),
        variant=_g.get("variant") or 0, seed=_g.get("seed"), variants=_g.get("variants"), base_url=_g.get("base_url"))
    (status, rooms, room_names, room_areas, units, unit_names, walls, wall_widths,
     doors, windows, corridors, labels_text, labels_pts) = [_r[name] for name in OUTPUTS]
