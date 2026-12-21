"""Independent geometric readback shared by the exported-floor and site workflows."""
import json
import math
import xml.etree.ElementTree as ET
from collections import defaultdict

from shapely.geometry import Polygon
from shapely.ops import unary_union


def xy(point):
    return point["x"], point["y"]


def profile(wall):
    a, b = xy(wall["start"]), xy(wall["end"])
    length = math.dist(a, b)
    dx, dy = [(q - p) / length for p, q in zip(a, b)]
    radius = wall["thickness"] / 2

    def endpoint(end, v):
        distance = length + wall["endExtension"] if end == "end" else -wall["startExtension"]
        distance += v * wall.get(end + "Skew", 0)
        return a[0] + distance * dx - v * dy, a[1] + distance * dy + v * dx

    return Polygon([endpoint("start", -radius), endpoint("end", -radius), endpoint("end", radius), endpoint("start", radius)])


def verify_furniture(directory, model, study):
    """Project the actual screen and print symbols back into the floor coordinates."""
    origin = list(map(xy, model["slab"]["outer"]))
    west, north = min(x for x, _ in origin), max(y for _, y in origin)
    profile = directory / "office.json"
    style = json.loads(profile.read_text(encoding="utf-8")).get("drawing") if profile.exists() else None
    expected = {r["id"]: r["fit"] for r in study["rooms"] if (r.get("fit") or {}).get("fits")}
    for file in ("plan.svg", "print.svg"):
        root = ET.parse(directory / file)
        if (style or {}).get("furniture") is False:
            assert not root.findall(".//*[@data-symbol]")
            continue
        drawn = root.findall(".//*[@data-fit]")
        assert sorted(g.get("data-fit") for g in drawn) == sorted(expected), (directory, file, "missing or repeated symbol")
        for g in drawn:
            key = g.get("data-fit")
            fit = expected[key]
            assert g.get("data-symbol") == ("counter" if fit["item"] == "worktop" else fit["item"])
            a, b, c, d, x, y = map(float, g.get("transform").removeprefix("matrix(").removesuffix(")").split())
            item = g.find("{http://www.w3.org/2000/svg}rect")
            width, depth = float(item.get("width")), float(item.get("height"))
            assert (width, depth) == (fit["widthM"], fit["depthM"]), key
            start = float(item.get("x")), float(item.get("y"))
            reach = depth + fit["approachM"]
            for i, (u, v) in enumerate(((0, 0), (width, 0), (width, reach), (0, reach))):
                target = fit["reserved"][i]
                u, v = u + start[0], v + start[1]
                projected = west + x + a * u + c * v, north - y - b * u - d * v
                assert math.dist(projected, xy(target)) < .00004, (file, key, projected, target)


def verify_rooms(directory, model):
    # Rebuild the usable room directly from exported wall solids, including angled end cuts.
    study = json.loads((directory / "assessment.json").read_text(encoding="utf-8"))["selected"]
    verify_furniture(directory, model, study)
    walls = {w["id"]: w for w in model["walls"]}
    materials = unary_union([profile(wall) for wall in walls.values()])
    rooms = {r["id"]: Polygon(list(map(xy, r["boundary"]))) for r in model["spaces"]}
    obstacles = defaultdict(list)
    glass = defaultdict(float)
    for opening in model["openings"]:
        if opening["kind"] == "window":
            for key in opening["connectsSpaces"]:
                glass[key] += opening["width"] * opening["height"]
            continue
        wall = walls[opening["hostWall"]]
        a, b = xy(wall["start"]), xy(wall["end"])
        dx, dy = [(q - p) / math.dist(a, b) for p, q in zip(a, b)]
        x, y = xy(opening["location"])
        reach = max(.75, opening["width"]) if opening["kind"] == "door" else .75
        half = opening["width"] / 2 + .04
        swing = Polygon([(x + dx * u - dy * v, y + dy * u + dx * v)
                         for u, v in [(-half, -reach), (half, -reach), (half, reach), (-half, reach)]])
        for room in opening["connectsSpaces"]:
            obstacles[room].append(swing)

    summary = study["summary"]
    assert {room["id"] for room in study["rooms"]} == set(rooms)
    checks = failed = 0
    for room in study["rooms"]:
        key = room["id"]
        clear = rooms[key].difference(materials)
        assert abs(clear.area - room["usableM2"]) < .00004, key
        assert abs(glass[key] - room["glassM2"]) < .0003, key
        allowed = clear.buffer(.00001)
        rectangle = Polygon(list(map(xy, room["clearRectangle"])))
        assert allowed.covers(rectangle), key
        assert abs(rectangle.area - room["shortM"] * room["longM"]) < .001, key
        fit = room.get("fit")
        if fit is None:
            continue
        checks += 1
        if not fit["fits"]:
            failed += 1
            assert not fit.get("reserved")
            continue
        area = Polygon(list(map(xy, fit["reserved"])))
        assert allowed.covers(area), (key, "furniture outside room")
        assert abs(area.area - fit["widthM"] * (fit["depthM"] + fit["approachM"])) < .00001, key
        assert all(area.intersection(o).area < .000001 for o in obstacles[key]), (key, "door clearance")
    assert checks == summary["fitChecks"] and failed == summary["fitMisses"]
    return summary
