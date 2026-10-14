# Tests for the Grasshopper component without Rhino: a minimal Rhino.Geometry shim stands in for
# RhinoCommon. Offline tests always run; live tests need a running studio server.
#
#   python test_fp_generate.py
#   FP_URL=http://127.0.0.1:5127 python test_fp_generate.py

import json
import math
import os
import unittest


class Point3d(object):
    def __init__(self, x, y=None, z=None):
        if y is None:
            x, y, z = x.X, x.Y, x.Z
        self.X, self.Y, self.Z = float(x), float(y), float(z or 0.0)

    def DistanceTo(self, other):
        return math.sqrt((self.X - other.X) ** 2 + (self.Y - other.Y) ** 2 + (self.Z - other.Z) ** 2)


class PolylineCurve(object):
    def __init__(self, points):
        self.points = list(points)

    def TryGetPolyline(self):
        return True, self.points


class LineCurve(object):
    def __init__(self, start, end):
        self.start, self.end = start, end

    def length(self):
        return self.start.DistanceTo(self.end)


class _RG(object):
    Point3d = Point3d
    PolylineCurve = PolylineCurve
    LineCurve = LineCurve


import fp_generate  # noqa: E402

fp_generate.rg = _RG


def rect(x0, y0, x1, y1):
    return PolylineCurve([Point3d(x0, y0), Point3d(x1, y0), Point3d(x1, y1), Point3d(x0, y1), Point3d(x0, y0)])


class Offline(unittest.TestCase):
    def test_curve_points_drop_the_closing_point(self):
        self.assertEqual(fp_generate.curve_points(rect(0, 0, 10, 5)), [(0, 0), (10, 0), (10, 5), (0, 5)])

    def test_ring_closes_and_rounds(self):
        ring = fp_generate.ring([(0, 0), (1.23456, 0), (1, 1)])
        self.assertEqual(ring[1], {"x": 1.235, "y": 0.0})
        self.assertEqual(ring[0], ring[-1])

    def test_geometry_replaces_plate_cores_and_entry(self):
        base = {"floorplate": {"outer": {"points": []}}, "fixedElements": [{"id": "old"}],
                "access": {"entryPoints": [{"x": 1, "y": 1}], "verticalCoreAccess": [{"x": 2, "y": 2}]}}
        doc = fp_generate.with_geometry(base, [(0, 0), (30, 0), (30, 18), (0, 18)],
                                        [[(12, 6), (18, 6), (18, 12), (12, 12)]], (15, 0))
        self.assertEqual(len(doc["floorplate"]["outer"]["points"]), 5)
        self.assertEqual([f["id"] for f in doc["fixedElements"]], ["core-01"])
        self.assertEqual(doc["access"]["entryPoints"], [{"x": 15.0, "y": 0.0}])
        self.assertEqual(doc["access"]["verticalCoreAccess"], [])
        self.assertEqual(base["fixedElements"], [{"id": "old"}], "the input must not be mutated")

    def test_read_input_accepts_plan_documents(self):
        self.assertEqual(fp_generate.read_input('{"input": {"a": 1}, "variant": {}}'), {"a": 1})
        self.assertEqual(fp_generate.read_input('{"project": {}}'), {"project": {}})
        self.assertIsNone(fp_generate.read_input("  "))

    def test_not_running_returns_empty_outputs(self):
        result = fp_generate.run_component(brief="x", run=False)
        self.assertIn("run", result["status"])
        self.assertEqual(result["rooms"], [])


@unittest.skipUnless(os.environ.get("FP_URL"), "set FP_URL to a running studio to run the live tests")
class Live(unittest.TestCase):
    url = os.environ.get("FP_URL")

    def check_variant(self, result):
        self.assertTrue(result["status"].startswith(("succeeded", "partial")), result["status"])
        self.assertTrue(result["rooms"])
        self.assertEqual(len(result["rooms"]), len(result["room_names"]))
        for curve in result["rooms"] + result["units"]:
            self.assertGreaterEqual(len(curve.points), 4)
            self.assertLess(curve.points[0].DistanceTo(curve.points[-1]), 1e-9)
        self.assertTrue(result["walls"])
        self.assertEqual(len(result["walls"]), len(result["wall_widths"]))
        self.assertTrue(all(d.length() > 0.5 for d in result["doors"]))
        self.assertTrue(result["windows"])

    def test_dwelling_brief(self):
        result = fp_generate.run_component(brief="2 BHK apartment with a study", run=True, base_url=self.url)
        self.check_variant(result)
        self.assertIn("Bedroom", result["room_names"])

    def test_floor_brief(self):
        result = fp_generate.run_component(brief="40 x 20 m floor, mostly one-beds", run=True, variants=2, base_url=self.url)
        self.check_variant(result)
        self.assertTrue(result["units"])

    def test_plate_and_core_from_rhino(self):
        result = fp_generate.run_component(brief="apartment floor", plate=rect(0, 0, 36, 18), cores=[rect(15, 6, 21, 12)],
                                           entry=Point3d(18, 0), run=True, variants=2, base_url=self.url)
        self.check_variant(result)
        self.assertLessEqual(max(p.X for c in result["rooms"] for p in c.points), 36.0 + 1e-6)

    def test_sample_input_document(self):
        sample = fp_generate.http_json(self.url.rstrip("/") + "/api/samples/l-shaped-core")
        result = fp_generate.run_component(input_text=json.dumps(sample), run=True, variant=1, base_url=self.url)
        self.check_variant(result)
        self.assertIn("variant-02", result["status"])

    def test_bad_input_is_reported(self):
        result = fp_generate.run_component(input_text='{"nonsense": true}', run=True, base_url=self.url)
        self.assertTrue(result["status"].startswith("Failed"), result["status"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
