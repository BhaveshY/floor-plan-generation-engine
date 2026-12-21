"""Run a complete residential commission through the installed Plan Studio command.

No product internals are imported. Outputs are left in --output for the browser
and independent CAD readers. Run with Python 3.10+ without -O.
"""

import argparse
from collections import Counter
import hashlib
import json
import jsonschema
import math
from pathlib import Path
import subprocess
from xml.etree import ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def point(p):
    return p["x"], p["y"]


def near(value, expected):
    assert math.isclose(value, expected, abs_tol=.00001, rel_tol=0), (value, expected)


def same_geometry(a, b):
    if isinstance(a, (int, float)):
        near(a, b)
    elif isinstance(a, dict):
        assert a.keys() == b.keys(), (a, b)
        for key in a:
            same_geometry(a[key], b[key])
    elif isinstance(a, list):
        assert len(a) == len(b)
        for x, y in zip(a, b):
            same_geometry(x, y)
    else:
        assert a == b, (a, b)


def signed_off(model, homes):
    rooms = [s for s in model["spaces"] if s["unitId"] in homes]
    cores = [s for s in model["zones"] if s["kind"] == "core"]
    assert len(cores) == 2 and {s["unitId"] for s in rooms} == homes
    ids = {s["id"] for s in rooms + cores}
    openings = {o["id"]: o for o in model["openings"] if ids.intersection(o["connectsSpaces"])}
    return {"slab": model["slab"], "spaces": {s["id"]: s for s in rooms + cores}, "openings": openings}


def measure_terrace(folder):
    """Measure from entrance to nearest core via the centreline using the published model."""
    model = read(folder / "plan.model.json")
    study = read(folder / "assessment.json")["selected"]
    spaces = {r["id"]: r["unitId"] for r in model["spaces"]}
    types = {s["id"]: s["kind"] for s in model["zones"]}
    cores = {s for s, t in types.items() if t == "core"}
    hall, = [s for s in model["zones"] if s["kind"] == "corridor"]
    y = [p["y"] for p in hall["boundary"]]
    mid = (min(y) + max(y)) / 2
    stops, starts = [], {}
    for opening in model["openings"]:
        adjacent = set(opening["connectsSpaces"])
        if opening["kind"] != "door" or hall["id"] not in adjacent:
            continue
        target, = adjacent - {hall["id"]}
        if target in cores:
            stops.append(point(opening["location"]))
        elif target in spaces:
            starts[spaces[target]] = point(opening["location"])
    assert len(stops) == 2 and len(starts) == 16
    walks = {uid: min(abs(x - cx) + abs(y - mid) + abs(cy - mid) for cx, cy in stops) for uid, (x, y) in starts.items()}
    for route in study["routes"]:
        near(route["distanceM"], walks[route["unit"]])
        path = [point(p) for p in route["path"]]
        near(sum(math.dist(p, q) for p, q in zip(path, path[1:])), route["distanceM"])
    family = [distance for uid, distance in walks.items() if types[uid] in ("three_bed", "four_bed")]
    assert len(study["routes"]) == 16 and len(family) == 2
    near(study["summary"]["familyAccessM"], sum(family) / len(family))
    near(study["summary"]["accessM"], sum(walks.values()) / len(walks))
    assert all(0 < r["usableM2"] < r["areaM2"] and 0 < r["shortM"] <= r["longM"] for r in study["rooms"])
    return study["summary"]


def changes(folder):
    overlay = ET.parse(folder / "changes.svg")
    types = {el.get("data-change") for el in overlay.iter() if len(el)}
    assert {"retained", "removed", "added"} <= types
    assert (folder / "previous.svg").stat().st_size > 1000
    assert ET.parse(folder / "print.svg").getroot().get("width").endswith("mm")
    return read(folder / "changes.json")


def run_workflow(root, command):
    def project(name):
        return root / name / "design.plan.json"

    def run(name, *args, fail=None, preview=False):
        target = root / name
        assert not target.exists(), f"Choose a fresh output directory for {name}"
        files = set(root.iterdir())
        action = ["--preview"] if preview else ["--bundle", target]
        proc = subprocess.run([*command, *args, *action], cwd=root, capture_output=True, encoding="utf-8", timeout=240)
        assert proc.returncode == (2 if fail else 0), (name, proc.returncode, proc.stdout[:800], proc.stderr[-400:])
        result = json.loads(proc.stdout)
        if fail or preview:
            assert files == set(root.iterdir()), (name, "failed run or preview wrote files")
        else:
            assert result["checksPassed"] and result["status"] == "succeeded"
            assert (target / result["review"]).is_file() and (target / result["sketch"]).is_file()
            assert project(name).is_file()
        if fail:
            assert result["status"] == "failed" and result["diagnostics"][0]["code"] == fail, (name, result)
        if preview:
            assert result["status"] == "preview"
        (root / (name + ".report.json")).write_text(proc.stdout, encoding="utf-8")
        return result

    def from_agent(*args):
        return json.loads(subprocess.check_output([*command, *args], cwd=root, encoding="utf-8", timeout=180))

    manifest = from_agent("--ai-manifest")
    assert manifest["product"] == "Plan Studio by EBA"
    schemas = {key: from_agent(manifest["schemas"][key]) for key in ("floor", "site", "office", "request")}
    run("Landing original", "--sample", "landing")
    original = project("Landing original")
    snapshot = {p.name: p.read_bytes() for p in original.parent.iterdir() if p.is_file()}
    for file in ("index.html", "plan.svg", "print.svg", "plan.dxf", "plan.ifc"):
        assert b"Plan Studio by EBA" in snapshot[file], file
    bedroom = "unit-02-bedroom-1"
    east, = [g for g in read(original.parent / "moves.json")[bedroom] if g["label"] == "East wall"]
    request = dict(schemaVersion="plan-studio-request-1.0", basis=hashlib.sha256(original.read_bytes()).hexdigest().upper(),
                   focus=bedroom, moves=[f"{east['target']}={.30 * east['sign']}"], keep=[], release=[])
    jsonschema.validate(request, schemas["request"])
    ticket = root / "Bedroom change.json"
    ticket.write_text(json.dumps(request), encoding="utf-8")
    edit = ["--input", original, "--request", ticket]
    blocked = run("Access blocked", *edit, fail="move.access")
    assert blocked["diagnostics"][0]["sourceId"] == "door-unit-02-living-1"
    assert blocked["evidence"] == dict(openingM=.91, requiredM=1.05, availableM=.91,
                                       **{"from": "unit-02-foyer-1", "to": "unit-02-living-1"})
    run("Shorter edit", "--input", original, "--move", bedroom + ".east=0.10")
    run("Repeated move blocked", "--input", project("Shorter edit"), "--move", bedroom + ".east=0.20", fail="move.access")
    run("Paired edit", *edit, "--move", "unit-02-foyer-1.east=0.30", "--keep", "unit-01", "--keep", "unit-03",
        "--keep", "cores", "--keep", "facade")
    run("Reopened edit", "--input", project("Paired edit"))

    def access(model):
        return {o["id"]: [o["kind"], sorted(o["connectsSpaces"]), o["width"]]
                for o in model["openings"] if o["kind"] in ("door", "passage")}

    def windows(model):
        return {o["id"]: o for o in model["openings"] if o["kind"] == "window"}

    before = read(original.parent / "plan.model.json")
    assert len(windows(before)) == 8
    room = next(r for r in before["spaces"] if r["id"] == bedroom)
    for name, distance in [("Shorter edit", .10), ("Paired edit", .30), ("Reopened edit", .30)]:
        folder = root / name
        jsonschema.validate(read(project(name))["blueprint"], schemas["floor"])
        after = read(folder / "plan.model.json")
        same_geometry(access(before), access(after))
        same_geometry(windows(before), windows(after))
        revised = next(r for r in after["spaces"] if r["id"] == bedroom)
        near(max(p["x"] for p in revised["boundary"]) - max(p["x"] for p in room["boundary"]), distance)
        assert revised["area"] > room["area"]
        metrics = read(folder / "assessment.json")["selected"]["summary"]
        assert metrics["fitChecks"] == 15 and metrics["fitMisses"] == 0
    for filename in ("plan.model.json", "plan.ifc", "plan.dxf"):
        assert (root / "Paired edit" / filename).read_bytes() == (root / "Reopened edit" / filename).read_bytes()
    collision = ["--input", original, "--move", bedroom + ".east=-0.60"]
    window = "window-" + bedroom
    clash = run("Window conflict", *collision, fail="move.window")
    assert clash["diagnostics"][0]["sourceId"] == window and clash["evidence"]["room"] == bedroom
    run("Facade locked", *collision, "--keep", "facade", fail="protect.conflict")
    run("Explicit window move", *collision, "--move", window + "=-0.25")
    shifted = windows(read(root / "Explicit window move/plan.model.json"))
    expected = windows(before)
    expected[window]["location"]["x"] -= .25
    same_geometry(shifted, expected)
    assert snapshot == {p.name: p.read_bytes() for p in original.parent.iterdir() if p.is_file()}
    print("Landing, direct access and facade retained, conflicting partition refused, explicit window change verified")

    source = from_agent("--write-sample", "campus")
    jsonschema.validate(source, schemas["site"])
    for floor in source["plans"].values():
        jsonschema.validate(floor, schemas["floor"])
    campus_input = root / "Campus source.json"
    campus_input.write_text(json.dumps(source), encoding="utf-8")
    family = run("Family access", "--sample", "terrace", "--priority", "family-access")
    assert family["feasible"] == 20 and family["selectedVariantId"] == "variant-01"
    assert 2 <= len(family["options"]) <= 3
    shared = run("All homes", "--input", project("Family access"), "--priority", "access")
    assert shared["feasible"] == 20 and shared["selectedVariantId"] == "variant-04"
    collection = read(root / "Family access/assessment.json")["candidates"]
    for folder, metric in [("Family access", "familyAccessM"), ("All homes", "accessM")]:
        measured = measure_terrace(root / folder)
        near(measured[metric], min(c["metrics"][metric] for c in collection))
    delta = changes(root / "All homes")
    assert delta["added"] and delta["removed"]
    print("20 options, alternative goals, independent entrance distances and revision sheet")

    run("Bedroom", "--sample", "apartment-120", "--keep", "Bedroom 1")
    drawing = project("Bedroom").read_bytes()
    move = ["--move", "Bedroom 1.east=0.30"]
    run("Blocked wall", "--input", project("Bedroom"), *move, fail="protect.conflict")
    run("Larger bedroom", "--input", project("Bedroom"), "--release", "Bedroom 1", *move)
    assert project("Bedroom").read_bytes() == drawing
    assert len(changes(root / "Larger bedroom")["rooms"]) >= 2
    print("Protected partition, rejection with no partial writes and explicit release")

    profile = root / "strict.json"
    profile.write_text(json.dumps({"minimumClearM": {"bedroom": 9}}), encoding="utf-8")
    refusal = run("Too narrow", "--sample", "terrace", "--office", profile, fail="study.requirement")
    assert refusal["evidence"]["limits"][0]["limit"] == 9
    office = root / "Office standards.json"
    office.write_text(json.dumps(from_agent("--write-sample", "practice-office")), encoding="utf-8")
    run("Approved", "--sample", "terrace", "--office", office, "--approve", "unit-south-01=type-a")
    approved = read(root / "Approved/office.json")
    jsonschema.validate(approved, schemas["office"])
    assert "type-a" in approved["library"]
    assert ">SLEEP</text>" in (root / "Approved/plan.svg").read_text(encoding="utf-8")
    assert "60000 mm" in (root / "Approved/plan.dxf").read_text(encoding="ascii")
    run("Incompatible", "--input", project("Approved"), "--use", "unit-south-02=type-a", fail="library.fit")
    run("Mirrored", "--input", project("Approved"), "--use", "unit-south-01=type-a~")
    run("Reopened", "--input", project("Mirrored"))
    for name in ("plan.model.json", "plan.svg", "plan.ifc", "plan.dxf"):
        file = (root / "Mirrored" / name).read_bytes()
        assert file != (root / "Approved" / name).read_bytes()
        assert file == (root / "Reopened" / name).read_bytes(), name
    mix = ["--mix", "two_bed=0", "--mix", "three_bed=2"]
    run("Overfilled", "--sample", "terrace", *mix, fail="generation.unit_distribution")
    revised = run("Terrace mix", "--sample", "terrace", *mix, "--mix", "studio=8", "--mix", "one_bed=5")
    assert revised["units"] == 16 and revised["options"][0]["metrics"]["mix"]["three_bed"] == 2
    print("Office drawing, rejected size rule, approved type, mirror, byte-identical reopening, unit mix")

    run("Landing", "--sample", "landing", "--office", office, "--approve", "unit-01=west")
    run("Reused", "--sample", "landing", "--office", root / "Landing/office.json", "--use", "unit-01=west")
    original_floor = read(root / "Landing/plan.model.json")
    same_geometry(original_floor, read(root / "Reused/plan.model.json"))
    edited = run("Conversion", "--input", project("Landing"), "--convert", "unit-02=two_bed", "--keep", "unit-01", "--keep", "unit-03")
    assert edited["options"][0]["metrics"]["mix"] == {"one_bed": 1, "two_bed": 1, "three_bed": 1}
    after = read(root / "Conversion/plan.model.json")
    for collection in ["spaces", "zones", "openings"]:
        def neighbours(m):
            return {r["id"]: r for r in m[collection] if "unit-02" not in r["id"]}
        same_geometry(neighbours(original_floor), neighbours(after))
    run("Insufficient area", "--sample", "gallery", "--convert", "unit-02=two_bed", fail="floor.area")
    print("Approved polygon bay reused, one-home conversion with unchanged neighbours and rejection on a smaller bay")

    homes = {f"unit-south-{n:02}" for n in (1, 2, 5, 6, 7, 8)}
    protections = [arg for obj in ["cores", "facade", *sorted(homes)] for arg in ("--keep", obj)]
    first = run("District", "--sample", "garden-district", "--level", "type/terrace-typical",
                "--variants", "20", "--priority", "family-access", *protections)
    current = project("District").read_bytes()
    assert first["buildings"] == 12 and first["storeys"] == 117 and len(first["scope"]) == 35
    target = ["--input", project("District"), "--level", "B02/03-07"]
    blocked = run("Blocked option", *target, "--variant-id", "variant-04", fail="protect.conflict")
    assert blocked["evidence"]["conflict"] == "facade"
    assert blocked["evidence"]["feasibleFloorOptions"][0]["variantId"] == "variant-01"
    strict = run("All eight fixed", *target, "--priority", "access", preview=True)
    assert strict["changes"][0]["feasible"] == 1 and strict["changes"][0]["selectedVariantId"] == "variant-01"
    scoped = [*target, "--release", "facade", "--keep", "outline", "--priority", "access"]
    preview = run("Five levels", *scoped, preview=True)
    changed = run("District revised", *scoped)
    assert preview["scope"] == changed["scope"] and preview["changes"] == changed["changes"]
    assert [s["level"] for s in changed["scope"]] == [f"B02/{n:02}" for n in range(3, 8)]
    assert changed["changes"][0]["selectedVariantId"] == "variant-04"
    assert first["units"] == changed["units"] == 1856 and project("District").read_bytes() == current
    original = root / "District/plans/terrace-typical"
    revised = root / "District revised/plans" / changed["floorType"]
    assert not {r["unitId"] for r in changes(revised)["rooms"]} & homes
    same_geometry(signed_off(read(original / "plan.model.json"), homes), signed_off(read(revised / "plan.model.json"), homes))
    assert Counter(measure_terrace(original)["mix"]) == Counter(measure_terrace(revised)["mix"])
    for model in (root / "District/plans").glob("*/plan.model.json"):
        assert model.read_bytes() == (root / "District revised/plans" / model.parent.name / model.name).read_bytes()
    print("12 buildings, 117 levels, 1,856 homes, preview matched apply, two cores and six protected homes retained")

    campus = run("Campus", "--input", campus_input)
    assert campus["buildings"] == 4 and campus["storeys"] == 31 and campus["units"] == 162
    gallery = root / "Campus/plans/gallery/design.plan.json"
    run("Wall", "--input", gallery, "--move", "unit-02-bedroom-1.west=0.15", "--keep", "unit-01", "--keep", "cores")
    run("Door", "--input", project("Wall"), "--move", "door-unit-02-bedroom-1=0.20")
    guides = read(gallery.parent / "moves.json")["unit-02-bedroom-1"]
    wall = next(g["target"] for g in guides if g["label"] == "West wall")
    run("Together", "--input", gallery, "--move", wall + "=0.05", "--move", "door-unit-02-bedroom-1=0.20", "--move", wall + "=0.10")
    run("Reverse", "--input", gallery, "--move", "door-unit-02-bedroom-1=0.20", "--move", wall + "=0.15")
    same_geometry(read(root / "Together/plan.model.json"), read(root / "Door/plan.model.json"))
    assert (root / "Together/plan.model.json").read_bytes() == (root / "Reverse/plan.model.json").read_bytes()
    run("Reopen door", "--input", project("Door"))
    run("Other edit", "--input", gallery, "--move", "unit-02-bedroom-1.west=0.05")
    apply = ["--level", "B/03-07", "--apply-floor"]
    run("Campus revised", "--input", project("Campus"), *apply, project("Door"))
    run("Stale floor", "--input", project("Campus revised"), *apply, project("Other edit"), fail="site.floor_mismatch")
    for folder in ("Reopen door", "Campus revised/plans/B-03-07"):
        assert (root / folder / "plan.model.json").read_bytes() == (root / "Door/plan.model.json").read_bytes()
    print("Angled geometry, wall and door edits, linked storeys, stale floor refused")

    run("Courtyard", "--sample", "courtyard")
    wall = "unit-north-08-bedroom-3.south"
    first = run("Courtyard changed", "--input", project("Courtyard"), "--level", "A/03", "--move", wall + "=0.10")
    address = first["floorType"]
    run("Stale room", "--input", project("Courtyard/plans/typical"), "--move", wall + "=0.05")
    base = ["--input", project("Courtyard changed"), "--level", "A/03", "--apply-floor"]
    run("Stale attachment", *base, project("Stale room"), fail="site.floor_mismatch")
    run("Current room", "--input", project("Courtyard changed/plans/" + address), "--move", wall + "=0.05")
    final = run("Courtyard checked", *base, project("Current room"))
    assert (root / "Current room/plan.model.json").read_bytes() == (
        root / "Courtyard checked/plans" / final["floorType"] / "plan.model.json"
    ).read_bytes()
    print("Saved corridor floor rejects a stale edit and accepts the current geometry")

    # Keep eight approved homes through six design rounds, then attach that work to a stack.
    initial = run("Riverside", "--sample", "riverside")
    assert (initial["buildings"], initial["storeys"], initial["units"], initial["rooms"]) == (12, 117, 1856, 9516)
    assert not initial["checks"]["reviewFloorTypes"] and initial["checks"]["fitChecks"] == 7155
    assert initial["checks"]["lowestWetOverlap"] == 1
    source = "Riverside/plans/terrace-typical"
    homes = {f"unit-{n:02}" for n in range(1, 9)}
    original = signed_off(read(root / source / "plan.model.json"), homes)
    keep = [arg for key in ["cores", "grid", *sorted(homes)] for arg in ("--keep", key)]
    run("Eight approved", "--input", project(source), *keep)
    latest = "Eight approved"
    moves = ["unit-16-bedroom-1.west=0.10", "door-unit-16-bedroom-1=0.08", "window-unit-16-living-1=0.15",
             "unit-14-bedroom-1.south=0.05", "door-unit-13=0.08", "unit-15-bedroom-1.south=0.09"]
    for i, move in enumerate(moves):
        revision = f"Round {i + 1}"
        result = run(revision, "--input", project(latest), "--move", move)
        assert result["edited"] and homes.issubset(result["kept"])
        assert (root / revision / "plan.model.json").read_bytes() != (root / latest / "plan.model.json").read_bytes()
        same_geometry(original, signed_off(read(root / revision / "plan.model.json"), homes))
        latest = revision
    attach = ["--input", project("Riverside"), "--level", "B02/03-07", "--apply-floor", project(latest)]
    projected = run("Stack preview", *attach, preview=True)
    final = run("Riverside revised", *attach)
    assert projected["scope"] == final["scope"] and projected["checks"] == final["checks"]
    assert [s["level"] for s in final["scope"]] == [f"B02/{i:02}" for i in range(3, 8)]
    assert not final["checks"]["reviewFloorTypes"]
    updated = root / "Riverside revised/plans" / final["floorType"]
    assert (root / latest / "plan.model.json").read_bytes() == (updated / "plan.model.json").read_bytes()
    assert not {r["unitId"] for r in changes(updated)["rooms"]} & homes
    print("Riverside, six revisions, eight approved apartments unchanged, five storeys reattached and 7,155 furniture checks")

    # Replace the home with an earlier door move. An explicit lock blocks even a requested change of type.
    locked = run("Door locked", "--input", updated / "design.plan.json", "--keep", "door-unit-13",
                 "--convert", "unit-13=studio", fail="protect.conflict")
    assert locked["diagnostics"][0]["sourceId"] == "door-unit-13"
    resize = ["--input", project("Riverside revised"), "--level", "B02/03-07", "--convert", "unit-13=studio"]
    before = run("Mix preview", *resize, preview=True)
    mixed = run("New mix", *resize)
    assert before["scope"] == mixed["scope"] and before["checks"] == mixed["checks"]
    assert mixed["units"] == 1856 and not mixed["checks"]["reviewFloorTypes"]
    assert mixed["checks"]["mix"]["one_bed"] == final["checks"]["mix"]["one_bed"] - 5
    assert mixed["checks"]["mix"]["studio"] == final["checks"]["mix"]["studio"] + 5
    assert any(d["sourceId"] == "door-unit-13" and d["code"] == "floor.replanned_opening" for d in mixed["changes"][0]["diagnostics"])
    changed = root / "New mix/plans" / mixed["floorType"]
    assert {r["unitId"] for r in changes(changed)["rooms"]} == {"unit-13"}
    neighbours = {f"unit-{n:02}" for n in range(1, 17) if n != 13}
    same_geometry(signed_off(read(updated / "plan.model.json"), neighbours), signed_off(read(changed / "plan.model.json"), neighbours))
    print("Approved entrance blocked conversion. Unlocked conversion affected one home on each of five storeys.")


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable assertions.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--plan", type=Path, default=ROOT / ".agents/skills/plan-studio/plan")
    parser.add_argument("--output", type=Path, required=True)
    options = parser.parse_args()
    tool = options.plan.resolve()
    options.output.mkdir(parents=True, exist_ok=False)
    run_workflow(options.output.resolve(), ["dotnet", str(tool)] if tool.suffix == ".dll" else [str(tool)])
