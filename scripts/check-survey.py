"""Exercise survey intake through the installed launcher and read the output independently.

Pass --duplex PATH to include the public Duplex A IFC example. The example stays outside this repository.
"""
import argparse
from collections import Counter
import json
import math
from pathlib import Path
import subprocess
import tempfile

import ezdxf
import ifcopenshell
import ifcopenshell.geom
from shapely.geometry import Polygon
from shapely.ops import unary_union


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def ring(points):
    return [(p["x"], p["y"]) for p in points]


def footprint(obj):
    settings = ifcopenshell.geom.settings()
    settings.set(settings.USE_WORLD_COORDS, True)
    shape = ifcopenshell.geom.create_shape(settings, obj)
    vertices = shape.geometry.verts
    faces = shape.geometry.faces
    triangles = []
    for i in range(0, len(faces), 3):
        triangle = Polygon([vertices[n * 3:n * 3 + 2] for n in faces[i:i + 3]])
        if triangle.area > 1e-8:
            triangles.append(triangle)
    return unary_union(triangles)


def external(run, source):
    model = ifcopenshell.open(str(source))
    report = run("levels", "--survey", source)
    assert len(report["levels"]) == 4 and "brief" not in report
    assert report["diagnostics"][0]["code"] == "survey.storey"
    for level in ("Level 1", "Level 2"):
        report = run(level, "--survey", source, "--storey", level)
        storey = model.by_guid(report["storey"])
        assert storey.Name == level
        belonging = [p for rel in storey.ContainsElements for p in rel.RelatedElements]
        count = Counter(p.is_a() for p in belonging)
        survey = read(Path(report["directory"]) / "survey.json")
        measured = Counter()
        for item in survey["items"]:
            role = item["kind"]
            if role not in ("outline", "door", "window", "space"):
                continue
            obj = model.by_guid(item["id"])
            if role in ("door", "window"):
                obj = obj.FillsVoids[0].RelatingOpeningElement
            region = footprint(obj)
            drawn = Polygon(ring(item["points"]))
            diff = drawn.symmetric_difference(region).area
            assert diff < .00005, (level, role, item["id"], diff, region.bounds, drawn.bounds)
            measured[role] += 1
        for role, entity in (("outline", "IfcSlab"), ("window", "IfcWindow"), ("door", "IfcDoor")):
            assert measured[role] == count[entity] > 0, (level, role, measured, count)
        assert not report.get("brief") and report["outlines"] > 1 and report["reviewCount"] > 0
        print(level, dict(measured), "matched independent IFC projections")


def exercise(run, folder):
    for name in ("landing", "gallery", "bent", "court"):
        src = run(name, "--sample", name)
        first = Path(src["directory"])
        original = read(first / "design.plan.json")["blueprint"]
        for extension in ("dxf", "ifc"):
            tag = name + " " + extension
            survey = run(tag + " survey", "--survey", first / ("plan." + extension))
            base = Path(survey["directory"])
            assert survey["reviewCount"] == 0, (name, survey["diagnostics"])
            assert (base / "index.html").is_file() and (base / "survey.svg").is_file()
            brief = read(base / "brief.json")
            assert not brief["mix"] and len(original["fixed"]) == len(brief["fixed"])
            assert len(brief["voids"]) == len(original.get("voids", []))
            assert Polygon(ring(original["outline"])).equals(Polygon(ring(brief["outline"])))
            for key in ("axis", "kind", "width"):
                assert [p[key] for p in original["circulation"]] == [p[key] for p in brief["circulation"]]
            for key in ("x", "y"):
                assert sorted(original["grid"].get(key, [])) == brief.get("grid", {}).get(key, [])
            counts = [v for k, n in original["mix"].items() for v in ("--mix", f"{k}={n}")]
            new = run(tag + " regenerated", "--input", base / "brief.json", *counts)
            assert new["units"] == src["units"] and math.isclose(new["areaM2"], src["areaM2"], abs_tol=1e-5)
            assert new["checksPassed"] and Path(new["directory"], "plan.ifc").stat().st_size > 10000
            print(name, extension.upper(), "back to a checked plan,", new["units"], "homes")
    # Replan a corridor building from measured exports. Preserve the programme, cores and slab while resolving the fit warnings.
    terrace = run("Terrace", "--sample", "terrace")
    metrics = terrace["options"][0]["metrics"]
    assert metrics["fitMisses"] > 0
    counts = [v for k, n in metrics["mix"].items() for v in ("--mix", f"{k}={n}")]
    for extension in ("dxf", "ifc"):
        survey = run("Measured " + extension, "--survey", Path(terrace["directory"]) / ("plan." + extension))
        brief = Path(survey["directory"]) / "brief.json"
        assert not survey["reviewCount"] and survey["objects"]["core"] == 2
        assert read(brief)["circulation"][0]["width"] == 2
        revised = run("Replanned " + extension, "--input", brief, "--priority", "furniture", *counts)
        fitted = revised["options"][0]["metrics"]
        assert fitted["mix"] == metrics["mix"] and revised["areaM2"] == terrace["areaM2"]
        assert fitted["fitChecks"] >= 65 and not (fitted["fitMisses"] or fitted["privacyConflicts"] or fitted["unlitRooms"])
        print("Terrace", extension.upper(), "replanned with two fixed cores and the same mix. All furniture checks passed.")
    # Unrelated CAD file. Lines may arrive in different orders, units can be absent, and a curved object must stay flagged.
    raw = folder / "existing plate.dxf"
    cad = ezdxf.new("R2010")
    cad.units = 0
    art = cad.modelspace()
    for a, b in [((0, 0), (18000, 0)), ((0, 14000), (18000, 14000)), ((0, 14000), (0, 0)), ((18000, 0), (18000, 14000))]:
        art.add_line(a, b, dxfattribs={"layer": "BOUNDARY"})
    art.add_lwpolyline([(7000, 0), (11000, 0), (11000, 5000), (7000, 5000)], close=True, dxfattribs={"layer": "STAIR"})
    art.add_line((7000, 6000), (11000, 6000), dxfattribs={"layer": "HALL"})
    art.add_lwpolyline([(0, 0, .35), (4000, 0, 0)], format="xyb", dxfattribs={"layer": "A-WALL"})
    cad.saveas(raw)
    failure = run("unconfirmed", "--survey", raw, fail=True)
    assert failure["diagnostics"][0]["code"] == "survey.units"
    found = run("confirmed", "--survey", raw, "--units", "mm", "--layer", "outline=BOUNDARY",
                "--layer", "core=STAIR", "--layer", "route=HALL")
    assert found["reviewCount"] >= 3 and found["metresPerSourceUnit"] == .001
    result = run("existing floor", "--input", Path(found["directory"]) / "brief.json", "--mix", "one_bed=2", "--mix", "three_bed=1")
    assert result["checksPassed"] and result["areaM2"] == 252
    print("Millimetre DXF, refused assumption, verified scale, recovered linework and completed design")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--duplex", type=Path)
    parser.add_argument("--plan", type=Path, default=Path(".agents/skills/plan-studio/plan"))
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    tool = args.plan.resolve()
    command = ["dotnet", str(tool)] if tool.suffix == ".dll" else [str(tool)]
    with tempfile.TemporaryDirectory() as temporary:
        root = (args.output or Path(temporary)).resolve()
        root.mkdir(exist_ok=True, parents=True)

        def run(name, *options, fail=False):
            destination = root / name
            assert not destination.exists()
            result = subprocess.run([*command, *options, "--bundle", destination], capture_output=True, encoding="utf-8", cwd=root, timeout=180)
            assert result.returncode == (2 if fail else 0), (name, result.stdout[:1000], result.stderr[-400:])
            assert destination.is_dir() != fail
            return json.loads(result.stdout)

        if args.duplex:
            external(run, args.duplex.resolve())
        exercise(run, root)


if __name__ == "__main__":
    main()
