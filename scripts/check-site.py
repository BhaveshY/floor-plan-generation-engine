"""Independent check of a generated site. Example with an isolated revision:
python scripts/check-site.py outputs/courtyard --before outputs/first --changed B/03 --express
Uses the same optional packages as check-exchange.py. No Studio or .NET code is imported.
"""
import argparse
import collections
import json
from pathlib import Path

import ifcopenshell
import ifcopenshell.geom
import ifcopenshell.util.placement
import ifcopenshell.util.unit
import ifcopenshell.validate
import numpy as np
from shapely import affinity
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union

from ifc_mesh import measure
from plan_evidence import verify_rooms


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def ring(points):
    return Polygon([(p["x"], p["y"]) for p in points])


def children(obj):
    assert len(obj.IsDecomposedBy) == 1
    return list(obj.IsDecomposedBy[0].RelatedObjects)


def by_name(items):
    result = {obj.Name: obj for obj in items}
    assert len(result) == len(items)
    return result


def by_tag(items):
    result = {obj.Tag: obj for obj in items}
    assert len(result) == len(items)
    return result


def check(directory, express):
    site = read(directory / "design.plan.json")
    coordination = read(directory / "coordination.json")
    models, tallies, wet = {}, {}, {}
    for key in {t for b in site["buildings"] for t in b["levels"]}:
        folder = directory / "plans" / key
        models[key] = model = read(folder / "plan.model.json")
        tallies[key] = verify_rooms(folder, model)
        wet[key] = unary_union([ring(s["boundary"]) for s in model["spaces"]
                                if s["kind"] in {"bathroom", "guest_wc", "kitchen", "laundry"}])
    for row in coordination["transitions"]:
        a, b = wet[row["lower"]], wet[row["upper"]]
        if b.area:
            assert abs(a.intersection(b).area / b.area - row["wetOverlap"]) < .00001
    for field in ("fitChecks", "fitMisses", "unlitRooms", "privacyConflicts", "homesMeasured"):
        assert coordination["checks"][field] == sum(tallies[k][field] for b in site["buildings"] for k in b["levels"])
    print(directory.name, "room and furniture clearances, wet overlaps and schedule verified")
    file = ifcopenshell.open(str(directory / "site.ifc"))
    if express:
        logger = ifcopenshell.validate.json_logger()
        ifcopenshell.validate.validate(file, logger, express_rules=True)
        assert not logger.statements, logger.statements[:3]
    assert file.schema == "IFC2X3"
    assert ifcopenshell.util.unit.calculate_unit_scale(file) == 1.0
    roots = file.by_type("IfcRoot")
    assert len({obj.GlobalId for obj in roots}) == len(roots)
    project, = file.by_type("IfcProject")
    plot, = children(project)
    assert plot.is_a("IfcSite")
    blocks = by_name(children(plot))
    assert set(blocks) == {b["id"] for b in site["buildings"] if not b.get("wingOf")}
    settings = ifcopenshell.geom.settings()
    settings.set(settings.USE_WORLD_COORDS, True)
    schedule, footprints = {}, {}
    total = collections.Counter()
    for b in site["buildings"]:
        building = blocks[b.get("wingOf", b["id"])]
        assert building.is_a("IfcBuilding")
        levels = by_name(children(building))
        assert len(levels) == sum(len(k["levels"]) for k in site["buildings"] if k.get("wingOf", k["id"]) == building.Name)
        angle = b.get("angleDegrees", b.get("rotation", 0))
        heights = b.get("heights", [b["floorHeight"]] * len(b["levels"]))
        cos, sin = np.cos(np.radians(angle)), np.sin(np.radians(angle))
        cores = {}
        for i, key in enumerate(b["levels"]):
            address = f"{b['id']}/{i+1:02}"
            level = levels[address.replace("/", " / ")]
            assert level.is_a("IfcBuildingStorey")
            z = b["baseElevation"] + sum(heights[:i])
            transform = ifcopenshell.util.placement.get_local_placement(level.ObjectPlacement)
            np.testing.assert_allclose(transform, [[cos, -sin, 0, b["x"]], [sin, cos, 0, b["y"]], [0, 0, 1, z], [0, 0, 0, 1]], rtol=0, atol=1e-7)
            model = models[key]
            outer = ring(model["slab"]["outer"])
            for hole in model["slab"]["holes"]:
                outer = outer.difference(ring(hole))
            world = affinity.translate(affinity.rotate(outer, angle, origin=(0, 0)), b["x"], b["y"])
            for other, shape in footprints.items():
                if other != b["id"]:
                    assert world.disjoint(shape), (address, other)
            footprints[b["id"]] = footprints.get(b["id"], world).union(world)
            above = b["levels"][min(i + 1, len(b["levels"]) - 1)]
            clear = heights[i] - models[above]["slab"]["depth"]
            inside = by_name(children(level))
            ids = {s["id"]: s for s in model["spaces"]}
            common = {"corridor", "landing", "gallery"}
            fixed = {"stair", "core", "lift", "shaft"}
            zones = {s["id"]: s for s in model["zones"] if s["kind"] in fixed | common | {"service", "column"}}
            spaces = {**ids, **zones}
            assert set(inside) == set(spaces)
            regions = {name: ring(space["boundary"]) for name, space in spaces.items()}
            assert all(p.is_valid and p.area > 0 for p in regions.values())
            assert abs(sum(p.area for p in regions.values()) - outer.area) < 1e-4
            assert unary_union(list(regions.values())).symmetric_difference(outer).area < 1e-4
            # Aggregate the actual room polygons, then compare with the exact
            # requested apartment counts and the perimeter of each home.
            beds = {"studio": 0, "one_bed": 1, "two_bed": 2, "three_bed": 3, "four_bed": 4}
            units = {unit["id"]: unit for unit in model["zones"] if unit["kind"] in beds}
            plan = site["plans"][key]
            if "blueprint" in plan:
                counts = plan["blueprint"]["mix"] or collections.Counter(u["type"] for u in plan["blueprint"]["bays"])
            else:
                counts = {t["type"]: t.get("targetCount", 0) for t in plan["input"]["program"]["targetUnitTypes"]}
            assert collections.Counter(u["kind"] for u in units.values()) == collections.Counter(counts)
            for uid, unit in units.items():
                rooms = [s for s in ids.values() if s["unitId"] == uid]
                bedrooms = sum(s["kind"] == "bedroom" for s in rooms)
                assert bedrooms == beds[unit["kind"]]
                if bedrooms >= 3:
                    assert sum(s["kind"] == "bathroom" for s in rooms) == 2
                    assert sum(s["kind"] == "hall" for s in rooms) == 1
                outline = unary_union([regions[s["id"]] for s in rooms])
                assert outline.symmetric_difference(ring(unit["boundary"])).area < 1e-4
            for name, space in zones.items():
                if space["kind"] not in fixed:
                    continue
                assert cores.setdefault(name, regions[name]).equals(regions[name])
            contained, = level.ContainsElements
            products = list(contained.RelatedElements)
            slab, = [e for e in products if e.is_a("IfcSlab")]
            walls = by_tag([e for e in products if e.is_a("IfcWall")])
            fills = by_tag([e for e in products if e.is_a("IfcDoor") or e.is_a("IfcWindow")])
            assert set(walls) == {w["id"] for w in model["walls"]}
            assert set(fills) == {o["id"] for o in model["openings"] if o["kind"] != "passage"}
            assert all(len(e.ContainedInStructure) == 1 for e in products)
            links = collections.defaultdict(set)
            for a, first in zones.items():
                if first["kind"] not in common:
                    continue
                for c, second in zones.items():
                    if a != c and second["kind"] in common and regions[a].boundary.intersection(regions[c].boundary).length > .8:
                        links[a].add(c)
            glazed = set()
            axes = {w["id"]: w for w in model["walls"]}
            for opening in model["openings"]:
                a, c = opening["connectsSpaces"]
                p = Point(opening["location"]["x"], opening["location"]["y"])
                axis = axes[opening["hostWall"]]
                span = opening["width"] / 2 + (0.09 if opening["kind"] == "door" else 0)
                vector = np.array([axis["end"][k] - axis["start"][k] for k in ("x", "y")])
                dx, dy = span * vector / np.linalg.norm(vector)
                width = LineString([(p.x - dx, p.y - dy), (p.x + dx, p.y + dy)])
                for side in (a, c):
                    boundary = (outer if side == "outside" else regions[side]).boundary
                    assert width.difference(boundary.buffer(1e-5)).length < 1e-5, (address, side, opening["id"])
                if opening["kind"] == "window":
                    glazed.add(a)
                else:
                    links[a].add(c)
                    links[c].add(a)
                if opening["kind"] != "passage":
                    fill = fills[opening["id"]]
                    void = fill.FillsVoids[0].RelatingOpeningElement
                    assert void.VoidsElements[0].RelatingBuildingElement == walls[opening["hostWall"]]
            assert bool(links["outside"]) == (i == 0)
            assert all(s["id"] in glazed for s in ids.values() if s["kind"] in ("bedroom", "living", "living_sleeping"))
            queue = ["outside"] if i == 0 else [k for k in cores if zones[k]["kind"] == "core" or zones[k]["kind"] == "stair"]
            seen = set(queue)
            while queue:
                for neighbour in links[queue.pop()] - seen:
                    seen.add(neighbour)
                    if spaces[neighbour]["kind"] not in ("bedroom", "bathroom"):
                        queue.append(neighbour)
            assert set(ids) <= seen, (address, set(ids) - seen)

            # Resolve every solid in global coordinates. Compare each storey
            # against the local drawing, including rotations and slab offsets.
            signature = {}
            def geometry(obj):
                lo, hi, volume = measure(settings, obj)
                key = "slab" if obj.is_a("IfcSlab") else obj.Name if obj.is_a("IfcSpace") else obj.Tag
                assert key not in signature, (address, key)
                signature[key] = (obj.GlobalId, obj.is_a(), *np.round(np.r_[lo, hi, volume], 6))
                return lo, hi, volume

            lo, hi, volume = geometry(slab)
            np.testing.assert_allclose([*lo[:2], *hi[:2]], world.bounds, rtol=0, atol=1e-5)
            np.testing.assert_allclose([lo[2], hi[2], volume], [z - model["slab"]["depth"], z, outer.area * model["slab"]["depth"]], rtol=0, atol=1e-5)
            for name, space in inside.items():
                assert space.is_a("IfcSpace")
                lo, hi, volume = geometry(space)
                shape = affinity.translate(affinity.rotate(regions[name], angle, origin=(0, 0)), b["x"], b["y"])
                np.testing.assert_allclose([*lo[:2], *hi[:2]], shape.bounds, rtol=0, atol=1e-5)
                np.testing.assert_allclose([lo[2], hi[2], volume], [z, z + clear, shape.area * clear], rtol=0, atol=1e-5)
            for wall in model["walls"]:
                lo, hi, volume = geometry(walls[wall["id"]])
                axis = LineString([(wall[k]["x"], wall[k]["y"]) for k in ("start", "end")])
                length = axis.length + wall["startExtension"] + wall["endExtension"]
                cuts = sum(o["width"] * o["height"] for o in model["openings"] if o["hostWall"] == wall["id"])
                height = wall["height"] if wall["kind"] == "balcony_guard" else clear
                np.testing.assert_allclose([lo[2], hi[2], volume], [z, z + height, (length * height - cuts) * wall["thickness"]], rtol=0, atol=1e-5)
            for cut in model["openings"]:
                if cut["kind"] == "passage":
                    continue
                lo, hi, _ = geometry(fills[cut["id"]])
                center = transform @ [cut["location"]["x"], cut["location"]["y"], cut["sill"] + cut["height"] / 2, 1]
                np.testing.assert_allclose((lo + hi) / 2, center[:3], rtol=0, atol=1e-5)
            schedule[address] = signature
            total.update(levels=1, units=len({s["unitId"] for s in ids.values()}), rooms=len(ids), area=outer.area, solids=len(signature))
    assert total["levels"] == len(file.by_type("IfcBuildingStorey"))
    print(f"{directory.name} passed · {len(blocks)} buildings · {dict(total)}", flush=True)
    return schedule


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable assertions.")
    parser = argparse.ArgumentParser()
    parser.add_argument("site", type=Path)
    parser.add_argument("--before", type=Path)
    parser.add_argument("--changed")
    parser.add_argument("--express", action="store_true")
    parser.add_argument("--topology", action="store_true", help="Verify expected additions and removals against both models and the revision sheet.")
    args = parser.parse_args()
    after = check(args.site, args.express)
    if args.before:
        before = check(args.before, False)
        assert before.keys() == after.keys()
        changed = [key for key, floor in before.items() if floor != after[key]]
        expected = args.changed.split(",")
        assert changed == expected, changed
        def objects(root, address):
            name, number = address.split("/")
            b, = (b for b in read(root / "design.plan.json")["buildings"] if b["id"] == name)
            folder = root / "plans" / b["levels"][int(number)-1]
            model = read(folder / "plan.model.json")
            parts = {obj["id"]: obj for kind in ("spaces", "zones", "walls", "openings") for obj in model[kind]}
            return folder, parts

        kept = added = removed = 0
        for address in expected:
            a, b = before[address], after[address]
            for obj in a.keys() & b.keys():
                assert a[obj][:2] == b[obj][:2], (address, obj, a[obj][:2], b[obj][:2])
                kept += 1
            if args.topology:
                _, was = objects(args.before, address)
                folder, now = objects(args.site, address)
                delta = read(folder / "changes.json")
                assert set(delta["added"]) == now.keys() - was.keys()
                assert set(delta["removed"]) == was.keys() - now.keys()
                # A passage is a void with no door leaf and a home zone groups rooms.
                for keys, parts, difference, reported in (
                    (b.keys() - a.keys(), now, was, "added"), (a.keys() - b.keys(), was, now, "removed")
                ):
                    for obj in keys:
                        assert obj in delta[reported] or (obj in delta["modified"] and difference[obj]["kind"] == "passage"), (address, obj)
                        assert obj in parts
                added += len(b.keys() - a.keys())
                removed += len(a.keys() - b.keys())
            else:
                assert a.keys() == b.keys(), address
        print(f"Only {args.changed} changed, {kept} stable product IDs, {added} added and {removed} removed.", flush=True)
