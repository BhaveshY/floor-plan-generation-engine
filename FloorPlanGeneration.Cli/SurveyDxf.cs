using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using IxMilia.Dxf;
using IxMilia.Dxf.Entities;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Polygonize;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal sealed partial class Survey
{
    private static double Scale(string units) => units switch
    {
        "m" => 1, "cm" => .01, "mm" => .001, "ft" => .3048, "in" => .0254,
        _ => throw new PlanProblem("survey.units", "Supply the confirmed drawing units with --units mm, cm, m, ft or in.")
    };

    private void ReadDxf(Stream stream, SurveyOptions options)
    {
        if (options.Storey != null) throw new PlanProblem("survey.storey", "Use --storey for IFC. Survey a single floor per DXF.");
        Source = "DXF";
        Dictionary<string, string> layers = new(StringComparer.OrdinalIgnoreCase)
        {
            ["A-SLAB"] = "outline", ["A-WALL"] = "wall", ["A-DOOR"] = "door", ["A-GLAZ"] = "window",
            ["A-SPACE"] = "space", ["A-ZONE"] = "zone", ["A-GRID"] = "grid", ["S-GRID"] = "grid", ["A-VOID"] = "void",
            ["S-CORE"] = "core", ["S-STAIR"] = "stair", ["S-LIFT"] = "lift", ["S-COLS"] = "column", ["S-SHAFT"] = "shaft",
            ["S-SERVICE"] = "service", ["A-ROUTE"] = "route", ["A-DIMS"] = "ignore", ["A-LABEL"] = "ignore"
        };
        HashSet<string> mapped = new(StringComparer.OrdinalIgnoreCase);
        foreach (string mapping in options.Layers)
        {
            string[] pair = mapping.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !layers.ContainsValue(pair[0]) || pair[1].Length == 0 || !mapped.Add(pair[1]))
                throw new PlanProblem("survey.layer", "Map each layer once with --layer kind=layer-name, e.g. --layer outline=A-FLOOR.", mapping);
            layers[pair[1]] = pair[0];
        }
        DxfFile file = DxfFile.Load(stream);
        double header = (int)file.Header.DefaultDrawingUnits switch
        {
            1 => .0254, 2 => .3048, 3 => 1609.344, 4 => .001, 5 => .01, 6 => 1, 7 => 1000, 10 => .9144,
            13 => .000001, 14 => .1, 21 => 1200d / 3937, _ => 0
        };
        if (header == 0 && options.Units == null) throw new PlanProblem("survey.units",
            "The DXF has no supported insertion units. Confirm one dimension and use --units mm, cm, m, ft or in.");
        double scale = options.Units == null ? header : Scale(options.Units);
        if (header != scale) Flag("survey.units", "$INSUNITS", "Drawing units were set explicitly. Verify a known dimension.");
        MetresPerSourceUnit = scale;
        Point2 Point(DxfPoint p) => new(R(p.X * scale), R(p.Y * scale));
        HashSet<string> unknown = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<(string Layer, string Kind), List<LineString>> edges = new();
        List<Polygon> loops = new(), holes = new();
        int n = 0;
        foreach (DxfEntity entity in file.Entities)
        {
            if (entity.IsInPaperSpace) continue;
            string id = "dxf-" + (++n).ToString(CultureInfo.InvariantCulture), layer = entity.Layer ?? "0";
            mapped.Remove(layer);
            string kind = layers.GetValueOrDefault(layer);
            if (kind == null && layer.StartsWith("PS-ROUTE-", StringComparison.OrdinalIgnoreCase))
                kind = layer.EndsWith("-EDGE", StringComparison.OrdinalIgnoreCase) ? "route-edge" : "route";
            if (kind == "ignore") continue;
            if (kind == null && unknown.Add(layer))
                Flag("survey.layer", layer, "Unmapped model layer. Assign a role with --layer kind=name or ignore it.");
            bool closed = false, curved = false;
            List<Point2> points;
            switch (entity)
            {
                case DxfLine line:
                    points = new() { Point(line.P1), Point(line.P2) };
                    break;
                case DxfLwPolyline path:
                    points = path.Vertices.Select(p => new Point2(R(p.X * scale), R(p.Y * scale))).ToList();
                    closed = path.IsClosed;
                    curved = path.Vertices.Any(p => Math.Abs(p.Bulge) > 1e-10);
                    break;
                case DxfPolyline poly:
                    points = poly.Vertices.Select(p => Point(p.Location)).ToList();
                    closed = poly.IsClosed;
                    curved = poly.Vertices.Any(p => Math.Abs(p.Bulge) > 1e-10);
                    break;
                case DxfInsert block:
                    Add(id, "block", layer, new() { Point(block.Location) }, false, "Expand block references in the source drawing.");
                    continue;
                case DxfArc when kind == "door":
                case DxfText:
                case DxfMText:
                    continue;
                default:
                    if (kind != null) Flag("survey.entity", id, $"Unsupported {entity.EntityType} on {layer}. Export flat lines or polylines.");
                    continue;
            }
            if (points.Count < 2 || points.All(p => p.EqualsWithin(points[0], .000001)))
            {
                Flag("survey.zero", id, "Degenerate path was omitted.");
                continue;
            }
            closed |= points.Count > 2 && points[0].EqualsWithin(points[^1], .000001);
            string note = curved ? "Curved segments are shown as chords and excluded from the brief." :
                kind == null ? "Layer has no confirmed role." : null;
            bool area = kind is "outline" or "void" or "core" or "stair" or "lift" or "shaft" or "column" or "service";
            if (area && !closed && !curved)
            {
                if (!edges.TryGetValue((layer, kind), out List<LineString> lines))
                    edges[(layer, kind)] = lines = new();
                lines.Add(Geo.Factory.CreateLineString(points.Select(Geo.C).ToArray()));
            }
            Add(id, note == null ? kind : "reference", layer, points, closed, note);
            if (!area || !closed || curved) continue;
            Polygon polygon = Geo.Poly(points);
            if (!polygon.IsValid)
            {
                Items[^1] = Items[^1] with { Kind = "reference", Note = "Self-intersecting or degenerate path." };
                Flag("survey.invalid", id, Items[^1].Note);
            }
            else if (kind == "outline") loops.Add(polygon);
            else if (kind == "void") holes.Add(polygon);
        }
        foreach (string layer in mapped) Flag("survey.layer", layer, "No model-space entities were found on the requested layer.");
        foreach (((string layer, string kind), List<LineString> lines) in edges)
        {
            Polygonizer join = new();
            foreach (LineString line in lines) join.Add(line);
            foreach (Polygon poly in join.GetPolygons())
            {
                Polygon shell = Geo.Poly(Geo.Outline(poly));
                Add("loop-" + (++n), kind, layer, Geo.Outline(poly), true);
                if (kind == "outline") loops.Add(shell);
                if (kind == "void") holes.Add(shell);
            }
            if (join.GetDangles().Count + join.GetCutEdges().Count + join.GetInvalidRingLines().Count > 0)
                Flag("survey.open", layer, "Some boundary lines could not form closed polygons.");
        }
        // DXF slab rings do not carry a winding convention. Contained loops alternate solid / void.
        Shape slab = Geo.Factory.CreatePolygon();
        foreach (Polygon p in loops.OrderByDescending(g => g.Area))
            slab = slab.Covers(p) ? Geo.Cut(slab, p) : Geo.Merge(new[] { slab, p });
        if (holes.Count > 0)
        {
            Shape cuts = Geo.Merge(holes);
            if (!slab.Covers(cuts)) Flag("survey.void", "", "Check voids extending beyond the floor boundary.");
            slab = Geo.Cut(slab, cuts);
        }
        _slabs.AddRange(Geo.Regions(slab));
    }
}
