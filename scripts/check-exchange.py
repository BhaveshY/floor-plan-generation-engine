"""Read back the three exports independently. Run with a common file prefix.

Example: python scripts/check-exchange.py outputs/apartment
Requires ifcopenshell, pytest (for EXPRESS), ezdxf, shapely and jsonschema.
"""
import json
import math
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

import ezdxf
from ezdxf import bbox
from ezdxf.lldxf.encoding import decode_dxf_unicode
import ifcopenshell
import ifcopenshell.geom
import ifcopenshell.util.unit
import ifcopenshell.validate
import jsonschema
from shapely.geometry import LineString, Polygon, box
from shapely.ops import unary_union

from ifc_mesh import measure
from plan_evidence import verify_rooms

ROOT = Path(__file__).resolve().parents[1]


def point(p):
    return p["x"], p["y"]


def near(actual, expected, label):
    if not math.isclose(actual, expected, rel_tol=0.0, abs_tol=0.00001):
        raise AssertionError(f"{label}: got {actual}, expected {expected}")


def direction(wall):
    a, b = point(wall["start"]), point(wall["end"])
    length = math.dist(a, b)
    assert length > 0
    return (b[0] - a[0]) / length, (b[1] - a[1]) / length


def check(prefix):
    model = json.loads(Path(f"{prefix}.model.json").read_text(encoding="utf-8"))
    folder = Path(prefix).parent
    if Path(prefix).name == "plan" and (folder / "assessment.json").exists():
        verify_rooms(folder, model)
    profile = folder / "office.json"
    style = (json.loads(profile.read_text(encoding="utf-8")).get("drawing") or {}) if profile.exists() else {}
    if style:
        print_info = json.loads((folder / "print.json").read_text(encoding="utf-8"))
        svg = ET.parse(folder / "print.svg").getroot()
        assert print_info["scale"] == style["scale"]
        for dimension, span in zip(("width", "height"), svg.attrib["viewBox"].split()[2:]):
            mm = svg.attrib[dimension]
            assert mm.endswith("mm") and math.isclose(float(mm[:-2]), float(span) * 1000 / style["scale"], abs_tol=.001)
            near(float(mm[:-2]), print_info[dimension + "Mm"], dimension)
    schema = json.loads((ROOT / "schemas/building-model.schema.json").read_text(encoding="utf-8"))
    jsonschema.validate(model, schema)
    walls = {w["id"]: w for w in model["walls"]}
    openings = {o["id"]: o for o in model["openings"]}
    rooms = {s["id"]: s for s in model["spaces"]}
    assert len(walls) == len(model["walls"])
    assert len(openings) == len(model["openings"])
    assert len(rooms) == len(model["spaces"])
    slab = model["slab"]
    plate = Polygon(list(map(point, slab["outer"])), [list(map(point, hole)) for hole in slab["holes"]])
    assert plate.is_valid
    for room in rooms.values():
        ring = list(map(point, room["boundary"]))
        region = Polygon(ring)
        assert ring[0] == ring[-1] and region.is_valid
        near(region.area, room["area"], room["id"])
        assert plate.buffer(0.00001).covers(region), room["id"]
    for cut in openings.values():
        host = walls[cut["hostWall"]]
        a, b = point(host["start"]), point(host["end"])
        x, y = point(cut["location"])
        dx, dy = [v * cut["width"] / 2 for v in direction(host)]
        segment = LineString([(x - dx, y - dy), (x + dx, y + dy)])
        assert LineString([a, b]).buffer(0.00001).covers(segment), cut["id"]
        assert cut["sill"] + cut["height"] <= host["height"]
        if cut["kind"] == "window":
            assert plate.boundary.buffer(0.00001).covers(segment), cut["id"]

    dxf = ezdxf.readfile(f"{prefix}.dxf")
    audit = dxf.audit()
    assert not audit.errors and not audit.fixes, audit.errors + audit.fixes
    drawing = dxf.modelspace()
    assert dxf.units == 6
    assert all(dxf.layers.get(name).is_off() for name in ("A-SPACE", "A-ZONE", "A-SLAB"))
    assert all(dxf.layers.get(name).is_on() for name in ("A-WALL", "A-DOOR", "A-GLAZ", "A-DIMS", "A-LABEL"))
    texts = drawing.query('TEXT[layer=="A-LABEL"]')
    labels = [decode_dxf_unicode(text.dxf.text) for text in texts]
    swings = [bbox.extents([e]) for e in drawing.query('ARC[layer=="A-DOOR"]')]
    room_shapes = [Polygon(list(map(point, s["boundary"]))) for s in rooms.values()]
    for i, entity in enumerate(texts):
        frame = bbox.extents([entity])
        assert all(not frame.has_overlap(arc) for arc in swings), ("door swing", labels[i])
        bounds = box(frame.extmin.x, frame.extmin.y, frame.extmax.x, frame.extmax.y)
        assert room_shapes[i // 2].covers(bounds), ("label outside room", labels[i])
    assert len(labels) == 2 * len(rooms)
    assert labels[::2] == [style.get("roomNames", {}).get(r["kind"], r["label"]) for r in rooms.values()]
    measures = {}
    if style:
        study = json.loads((folder / "assessment.json").read_text(encoding="utf-8"))
        measures = {r["id"]: r for r in study["selected"]["rooms"]}
        for layer, key in [("A-WALL", "cutMm"), ("A-DOOR", "detailMm")]:
            nearest = min(ezdxf.lldxf.const.VALID_DXF_LINEWEIGHTS, key=lambda n: abs(n - style[key] * 100))
            assert dxf.layers.get(layer).dxf.lineweight == nearest
        dims = [t.dxf.text for t in drawing.query('TEXT[layer=="A-DIMS"]')]
        assert sum(d.endswith(" " + style["dimensions"]) for d in dims) == 2
    for room, label in zip(rooms.values(), labels[1::2]):
        measure_room = measures.get(room["id"])
        if style.get("roomStamp") == "clear":
            assert label.endswith(" m")
            short, long = map(float, label[:-2].split(" x "))
            assert abs(short - measure_room["shortM"]) <= .00501 and abs(long - measure_room["longM"]) <= .00501
        else:
            assert label.endswith(" sq m")
            area = measure_room["usableM2"] if style.get("roomStamp") == "usable" else room["area"]
            assert abs(float(label[:-5]) - area) <= .00501
    assert len(drawing.query('LWPOLYLINE[layer=="A-SPACE"]')) == len(rooms)
    arcs = drawing.query('ARC[layer=="A-DOOR"]')
    expected = 0 if style.get("doorSymbol") == "leaf" else sum(o["kind"] == "door" for o in openings.values())
    assert len(arcs) == expected
    if style.get("doorSymbol") == "dashed":
        assert "SWING" in dxf.linetypes and all(e.dxf.linetype == "SWING" for e in arcs)

    def panes(cut):
        return min(128, max(1, math.ceil(cut["width"] / 1.65 - 1e-8)))

    glazing = sum(2 + panes(o) for o in openings.values() if o["kind"] == "window")
    assert len(drawing.query('LINE[layer=="A-GLAZ"]')) == glazing
    def body_length(w):
        return math.dist(point(w["start"]), point(w["end"])) + w["startExtension"] + w["endExtension"]

    pieces = [Polygon(e.get_points("xy")) for e in drawing.query('LWPOLYLINE[layer=="A-WALL"]')]
    wall_footprint = sum(shape.area for shape in pieces)
    target_footprint = 0.0
    bodies = []
    for key, wall in walls.items():
        cuts = [o for o in openings.values() if o["hostWall"] == key]
        length = body_length(wall)
        target_footprint += (length - sum(o["width"] for o in cuts)) * wall["thickness"]
        start, end = point(wall["start"]), point(wall["end"])
        u, v = direction(wall)

        def shift(xy, distance, normal=0):
            return (xy[0] + u * distance - v * normal, xy[1] + v * distance + u * normal)

        a = shift(start, -wall["startExtension"])
        b = shift(end, wall["endExtension"])
        line = LineString([a, b])
        h = wall["thickness"] / 2
        da, db = (h * wall.get(side + "Skew", 0) for side in ["start", "end"])
        body = Polygon([shift(a, -da, -h), shift(b, -db, -h), shift(b, db, h), shift(a, da, h)])
        assert body.is_valid
        near(body.area, length * wall["thickness"], key)
        for cut in cuts:
            center, radius = point(cut["location"]), cut["width"] / 2
            span = LineString([shift(center, -radius), shift(center, radius)])
            assert line.buffer(0.00001).covers(span)
            body = body.difference(span.buffer(wall["thickness"], cap_style=2))
        bodies.append(body)
    near(wall_footprint, target_footprint, "DXF wall footprint with cuts")
    near(unary_union(pieces).area, wall_footprint, "DXF wall bodies must not double-count intersections")
    near(unary_union(pieces).symmetric_difference(unary_union(bodies)).area, 0, "DXF cut locations")

    file = ifcopenshell.open(f"{prefix}.ifc")
    logger = ifcopenshell.validate.json_logger()
    ifcopenshell.validate.validate(file, logger, express_rules=True)
    assert not logger.statements, logger.statements[:3]
    assert file.schema == "IFC2X3"
    near(ifcopenshell.util.unit.calculate_unit_scale(file), 1.0, "IFC units")
    roots = file.by_type("IfcRoot")
    assert len({obj.GlobalId for obj in roots}) == len(roots)
    assert {wall.Tag for wall in file.by_type("IfcWall")} == set(walls)
    spaces = dict(rooms)
    if any(layer.dxf.name.startswith("PS-ROUTE-") for layer in dxf.layers):
        shared = {"stair", "core", "lift", "shaft", "service", "column", "corridor", "landing", "gallery"}
        spaces.update((s["id"], s) for s in model["zones"] if s["kind"] in shared)
    assert {space.Name for space in file.by_type("IfcSpace")} == set(spaces)
    assert {void.Tag for void in file.by_type("IfcOpeningElement")} == set(openings)
    settings = ifcopenshell.geom.settings()
    settings.set(settings.USE_WORLD_COORDS, True)

    near(measure(settings, file.by_type("IfcSlab")[0])[2], plate.area * slab["depth"], "slab")
    for wall in file.by_type("IfcWall"):
        w = walls[wall.Tag]
        assert len(wall.ContainedInStructure) == 1
        length = body_length(w)
        expected = length * w["height"]
        for cut in openings.values():
            if cut["hostWall"] == wall.Tag:
                expected -= cut["width"] * cut["height"]
        u, v = direction(w)
        lo, hi, volume = measure(settings, wall, (u, v))
        near(volume, expected * w["thickness"], wall.Tag)
        h = w["thickness"] / 2
        near(lo[0], w["start"]["x"] * u + w["start"]["y"] * v - w["startExtension"] - h * abs(w.get("startSkew", 0)), wall.Tag)
        near(hi[0], w["end"]["x"] * u + w["end"]["y"] * v + w["endExtension"] + h * abs(w.get("endSkew", 0)), wall.Tag)
        near(hi[1] - lo[1], w["thickness"], wall.Tag)
    for space in file.by_type("IfcSpace"):
        assert space.LongName == spaces[space.Name].get("label", spaces[space.Name]["kind"]), space.Name
        near(measure(settings, space)[2], spaces[space.Name]["area"] * model["storeyHeight"], space.Name)
    for void in file.by_type("IfcOpeningElement"):
        cut = openings[void.Tag]
        assert void.VoidsElements[0].RelatingBuildingElement.Tag == cut["hostWall"]
        lo, hi, _ = measure(settings, void)
        for actual, expected in zip((lo + hi)[:2] * 0.5, point(cut["location"])):
            near(actual, expected, void.Tag)
        near(lo[2], cut["sill"], void.Tag)
        near(hi[2], cut["sill"] + cut["height"], void.Tag)
        if cut["kind"] == "passage":
            assert not void.HasFillings
        else:
            assert len(void.HasFillings) == 1
            fill = void.HasFillings[0].RelatedBuildingElement
            assert fill.is_a() == ("IfcDoor" if cut["kind"] == "door" else "IfcWindow")
            near(fill.OverallWidth, cut["width"], void.Tag)
            near(fill.OverallHeight, cut["height"], void.Tag)
            start, end, _ = measure(settings, fill)
            for actual, expected in zip((start + end) * 0.5, (lo + hi) * 0.5):
                near(actual, expected, void.Tag)
            left, right, _ = measure(settings, fill, direction(walls[cut["hostWall"]]))
            near(right[0] - left[0], cut["width"], void.Tag)
            near(end[2] - start[2], cut["height"], void.Tag)
            if cut["kind"] == "window":
                items = fill.Representation.Representations[0].Items
                transparent = []
                for item in items:
                    style = item.StyledByItem[0].Styles[0].Styles[0]
                    if style.Styles[0].Transparency > 0.5:
                        transparent.append(item)
                assert len(transparent) == panes(cut), void.Tag
                assert len(items) == 3 + panes(cut) * 2
                assert all(item.SweptArea.YDim <= 0.02 for item in transparent)
    print(f"{prefix} passed · {len(walls)} walls, {len(openings)} openings, {len(rooms)} spaces", flush=True)


if __name__ == "__main__":
    if not __debug__ or len(sys.argv) < 2:
        raise SystemExit("Run python scripts/check-exchange.py <prefix> [<prefix> ...] without -O")
    for file_prefix in sys.argv[1:]:
        check(file_prefix)
