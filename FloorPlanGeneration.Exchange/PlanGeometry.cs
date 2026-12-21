using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using Shape = NetTopologySuite.Geometries.Geometry;

[assembly: InternalsVisibleTo("FloorPlanGeneration.Cli")]
[assembly: InternalsVisibleTo("FloorPlanGeneration.Tests")]

namespace FloorPlanGeneration.Exchange;

// Metric coordinates on the wall axis. Offsets point left when travelling from A to B.
internal readonly record struct Axis2(Point2 A, Point2 B)
{
    internal double Length => A.DistanceTo(B);
    internal double X => (B.X - A.X) / Length;
    internal double Y => (B.Y - A.Y) / Length;
    internal double Angle => Math.Atan2(Y, X) * 180 / Math.PI;
    internal double Along(Point2 p) => (p.X - A.X) * X + (p.Y - A.Y) * Y;
    internal double Offset(Point2 p) => (p.Y - A.Y) * X - (p.X - A.X) * Y;
    internal Point2 At(double u, double v = 0) => new(A.X + u * X - v * Y, A.Y + u * Y + v * X);
    internal Point2 Nearest(Point2 p) => At(Math.Clamp(Along(p), 0, Length));
    internal bool Contains(Point2 p, double margin = 0, double tolerance = Geo.Eps) =>
        Math.Abs(Offset(p)) < tolerance && Along(p) >= margin - tolerance && Along(p) <= Length - margin + tolerance;
    internal Axis2? Shared(Axis2 edge, double tolerance = Geo.Eps)
    {
        if (Math.Abs(Offset(edge.A)) > tolerance || Math.Abs(Offset(edge.B)) > tolerance) return null;
        double a = Along(edge.A), b = Along(edge.B);
        double lo = Math.Max(0, Math.Min(a, b)), hi = Math.Min(Length, Math.Max(a, b));
        return hi - lo > tolerance ? new Axis2(At(lo), At(hi)) : null;
    }
    internal Polygon Strip(double from, double to, double low, double high) =>
        Geo.Poly(new[] { At(from, low), At(to, low), At(to, high), At(from, high) });
}

internal static class Geo
{
    // Round at the clipping boundary, never the incoming design or DXF/IFC output.
    internal const double Eps = .00003;
    private static readonly PrecisionModel Precision = new(10000000);
    internal static readonly GeometryFactory Factory = new(Precision, 0);
    internal static Coordinate C(Point2 p) => new(Precision.MakePrecise(p.X), Precision.MakePrecise(p.Y));
    internal static Point2 P(Coordinate p) => new(p.X, p.Y);
    internal static Point Pt(Point2 p) => Factory.CreatePoint(C(p));
    internal static LineString Line(Point2 p, Point2 q) => Factory.CreateLineString(new[] { C(p), C(q) });

    internal static LinearRing Ring(IEnumerable<Point2> points)
    {
        List<Coordinate> coords = new();
        foreach (Point2 p in points)
        {
            if (p == null || !double.IsFinite(p.X) || !double.IsFinite(p.Y) || Math.Abs(p.X) > 2e6 || Math.Abs(p.Y) > 2e6)
                throw new ExchangeException("Provide finite, local project coordinates in metres.");
            Coordinate c = C(p);
            if (coords.Count == 0 || !coords[^1].Equals2D(c)) coords.Add(c);
        }
        if (coords.Count < 3) throw new ExchangeException("A boundary needs at least three different corners.");
        if (!coords[0].Equals2D(coords[^1])) coords.Add(coords[0].Copy());
        if (coords.Count < 4) throw new ExchangeException("Close each boundary with at least three distinct corners.");
        return Factory.CreateLinearRing(coords.ToArray());
    }
    internal static Polygon Poly(IEnumerable<Point2> points) => Factory.CreatePolygon(Ring(points));
    internal static Polygon Slab(FloorSlab slab) => Factory.CreatePolygon(Ring(slab.Outer), slab.Holes.Select(Ring).ToArray());
    internal static Polygon Box(double x, double y, double u, double v) => Poly(new[]
        { new Point2(x, y), new Point2(u, y), new Point2(u, v), new Point2(x, v) });
    // A tangent may leave zero-area linework. Strict overlay keeps it out
    // of the next polygon operation, which requires one geometric dimension.
    internal static Shape Cut(Shape a, Shape b) => new OverlayNG(a, b, Precision, SpatialFunction.Difference) { StrictMode = true }.GetResult();
    internal static Shape Clip(Shape a, Shape b) => new OverlayNG(a, b, Precision, SpatialFunction.Intersection) { StrictMode = true }.GetResult();
    internal static Shape Merge(IEnumerable<Shape> shapes)
    {
        List<Shape> parts = shapes.Where(g => !g.IsEmpty).ToList();
        return parts.Count switch { 0 => Factory.CreatePolygon(), 1 => parts[0], _ => UnaryUnionNG.Union(parts, Precision) };
    }
    internal static IEnumerable<Polygon> Regions(Shape geometry)
    {
        if (geometry is Polygon p && p.Area > .000001) yield return p;
        else if (geometry is GeometryCollection collection)
            foreach (Shape g in collection.Geometries)
                foreach (Polygon poly in Regions(g)) yield return poly;
    }

    internal static List<Point2> Outline(Polygon polygon) => polygon.ExteriorRing.Coordinates.Select(P).ToList();
    internal static IEnumerable<Axis2> Sides(IReadOnlyList<Point2> points)
    {
        for (int i = 0; i < points.Count; i++)
        {
            Point2 a = points[i], b = points[(i + 1) % points.Count];
            if (a.DistanceTo(b) > Eps) yield return new Axis2(a, b);
        }
    }

    internal static Point2 Label(IReadOnlyList<Point2> ring)
    {
        Point2 mid = Bounds2.FromPoints(ring).Center();
        Polygon p = Poly(ring);
        return p.Contains(Pt(mid)) ? mid : P(p.InteriorPoint.Coordinate);
    }

    internal static Axis2 Frame(this ModelWall w) => new(w.Start, w.End);
    internal static List<Point2> Profile(this ModelWall wall, double? from = null, double? to = null, bool local = false)
    {
        Axis2 edge = wall.Frame();
        double begin = -wall.StartExtension, end = edge.Length + wall.EndExtension;
        double a = from ?? begin, b = to ?? end, h = wall.Thickness / 2;
        double x = Math.Abs(a - begin) < 1e-8 ? wall.StartSkew * h : 0;
        double y = Math.Abs(b - end) < 1e-8 ? wall.EndSkew * h : 0;
        Point2 At(double u, double v) => local ? new Point2(u, v) : edge.At(u, v);
        if (a - x >= b - y || a + x >= b + y) throw new ExchangeException("Leave more space beside wall end " + wall.Id + ".");
        return new() { At(a - x, -h), At(b - y, -h), At(b + y, h), At(a + x, h), At(a - x, -h) };
    }
    internal static Polygon Material(this ModelWall w) => Poly(w.Profile());
}
