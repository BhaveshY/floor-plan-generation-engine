"""Independent geometry and access checks against the running studio API.

Requires Shapely. The fixed matrix exercises 0–4 bedrooms, four entry sides,
four living exposures, translated plates, closed/open kitchens and loggias.
"""
import copy
import itertools
import json
import os
import random
import urllib.request
from collections import Counter, defaultdict

from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union

URL = os.environ.get("FP_TEST_URL", "http://127.0.0.1:5127/").rstrip("/") + "/api/"
SIDES = ("north", "east", "south", "west")
TYPES = ("studio", "one_bed", "two_bed", "three_bed", "four_bed")
EXAMPLES = (
    (6.4, 5.5, 0, 1, {}),
    (8.2, 6.8, 1, 1, {}),
    (10.1, 8.4, 2, 1, {}),
    (11, 9, 2, 2, {}),
    (12, 10, 3, 2, {}),
    (15, 11, 4, 2, {}),
    (14, 11, 3, 2, {"study": 1, "utility": 1}),
    (13, 10, 2, 2, {"balcony": 1}),
    (13, 10, 3, 2, {"ensuite": True, "guestWc": True}),
    (10, 8, 2, 2, {"ensuite": True}),
)


def call(path, body=None):
    data = json.dumps(body).encode() if body else None
    request = urllib.request.Request(URL + path, data=data, headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.load(response)


def xy(point):
    return point["x"], point["y"]


def inspect(case, variant):
    assert variant["validation"]["passed"], variant["validation"]
    brief = case["program"]["dwelling"]
    ring = list(map(xy, case["floorplate"]["outer"]["points"]))
    plate = Polygon(ring)
    sides = dict(zip(("south", "east", "north", "west"), [LineString(pair) for pair in itertools.pairwise(ring)]))
    rooms = {room["id"]: room["roomType"] for room in variant["rooms"]}
    counts = Counter(rooms.values())
    assert len(variant["units"]) == 1 and len(rooms) == len(variant["rooms"])
    assert counts["bedroom"] == brief["bedrooms"] and counts["bathroom"] == brief["bathrooms"]
    assert counts["guest_wc"] == int(brief.get("guestWc", False))
    for kind in ("study", "utility", "balcony"):
        assert counts[kind] == brief.get(kind, 0)
    polygons = {}
    for room in variant["rooms"]:
        points = list(map(xy, room["polygon"]["points"]))
        shape = Polygon(points)
        assert points[0] == points[-1] and shape.is_valid and shape.area > 0
        assert abs(room["area"] - shape.area) < 0.001
        polygons[room["id"]] = shape
    assert abs(sum(p.area for p in polygons.values()) - plate.area) < 0.001
    assert unary_union(list(polygons.values())).symmetric_difference(plate).area < 0.001

    walls = {w["id"]: LineString([xy(w["centerline"][k]) for k in ("start", "end")]) for w in variant["walls"]}
    occupied = defaultdict(list)
    for opening in variant["doorsOpenings"] + variant["windows"]:
        axis = walls[opening["hostWall"]]
        point = Point(xy(opening["location"]))
        position = axis.project(point)
        radius = opening["width"] / 2
        assert point.distance(axis) < 1e-5 and min(position, axis.length - position) > radius - 1e-5
        for other in walls.values():
            if axis != other and axis.intersects(other):
                assert axis.intersection(other).distance(point) > radius + 0.03, opening["id"]
        neighbours = occupied[opening["hostWall"]]
        assert all(abs(position - mid) >= radius + half - 1e-5 for mid, half in neighbours)
        neighbours.append((position, radius))

    links = defaultdict(set)
    for door in variant["doorsOpenings"]:
        a, b = door["connectsSpaces"]
        links[a].add(b)
        links[b].add(a)
        point = Point(xy(door["location"]))
        for room in (a, b):
            boundary = sides[brief["entrySide"]] if room == "outside" else polygons[room].boundary
            assert point.distance(boundary) < 1e-5, door["id"]
        if "kitchen" in (rooms.get(a), rooms.get(b)):
            assert (door.get("kind") == "passage") == brief["openKitchen"]
    assert len(links["outside"]) == 1
    assert rooms[next(iter(links["outside"]))] == "foyer"
    # A route to each interior room must exist without cutting through a
    # bedroom, bathroom or utility closet. A private balcony may open off a bedroom.
    reachable = {"outside"}
    pending = ["outside"]
    while pending:
        for neighbour in links[pending.pop()] - reachable:
            reachable.add(neighbour)
            if rooms[neighbour] in ("foyer", "hall", "living", "living_sleeping"):
                pending.append(neighbour)
    suites = 0
    for room, kind in rooms.items():
        if kind == "bathroom" and any(rooms[link] == "bedroom" for link in links[room]):
            assert len(links[room]) == 1
            assert next(iter(links[room])) in reachable
            suites += 1
            continue
        if kind != "balcony":
            assert room in reachable, room
        else:
            assert links[room] & reachable
        if kind not in ("bedroom", "living", "living_sleeping", "study"):
            continue
        windows = [Point(xy(w["location"])) for w in variant["windows"] if w["roomId"] == room]
        balconies = [polygons[b] for b in links[room] if rooms[b] == "balcony"]
        assert windows or balconies, ("missing exposure", room)
        if kind.startswith("living"):
            side = sides[brief["livingSide"]]
            assert any(side.distance(w) < 1e-5 for w in windows) or any(side.intersection(b).length >= 1 for b in balconies)
    assert suites == int(brief.get("ensuite", False))


def main():
    if not __debug__:
        raise RuntimeError("Enable Python assertions for the geometry checks.")
    source = call("samples/apartment-120")
    randomizer = random.Random(3107)
    count = exported = 0
    for i, (example, entry, exposure) in enumerate(itertools.product(EXAMPLES, SIDES, SIDES), 1):
        width, depth, beds, baths, extras = example
        case = copy.deepcopy(source)
        seed = randomizer.randint(1, 270)
        case["project"]["seed"] = seed
        x, y = randomizer.randint(-250, 250), randomizer.randint(-25, 25)
        corners = [(0, 0), (width, 0), (width, depth), (0, depth), (0, 0)]
        case["floorplate"]["outer"]["points"] = [dict(x=x + dx, y=y + dy) for dx, dy in corners]
        case["program"]["dwelling"].update(bedrooms=beds, bathrooms=baths, entrySide=entry,
                                           livingSide=exposure, openKitchen=seed % 2 == 0, **extras)
        case["program"]["targetUnitTypes"] = [dict(type=TYPES[beds], minArea=20, maxArea=200, targetCount=1)]
        output = call("generate", dict(input=case))["output"]
        try:
            assert output["variants"], output["diagnostics"]
            for variant in output["variants"]:
                inspect(case, variant)
                count += 1
            if seed % 3 == 0:
                selected = output["variants"][-1]
                selected.pop("topology", None)
                model = call("export/model", dict(input=case, variant=selected))
                assert model["variantId"] == selected["variantId"]
                exported += 1
        except AssertionError as error:
            raise AssertionError(f"Case {i}, {width} x {depth}, {entry} entry, {exposure} living, seed {seed}") from error
    print(f"Checked {i} briefs, {count} plans and {exported} model exports.")


if __name__ == "__main__":
    main()
