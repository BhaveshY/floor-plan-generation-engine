using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using Xbim.Common.Configuration;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal sealed partial class Survey
{
    // Compose IFC local placements in model units. Work in the storey frame to
    // preserve a rotated building's orthogonal axes and keep site offsets out.
    private readonly record struct Pose(double X, double Y, double Z, double Angle, bool Flipped = false)
    {
        internal Pose Then(Pose p)
        {
            double c = Math.Cos(Angle), s = Math.Sin(Angle);
            double sign = Flipped ? -1 : 1;
            return new(X + c * p.X - sign * s * p.Y, Y + s * p.X + sign * c * p.Y,
                Z + sign * p.Z, Angle + sign * p.Angle, Flipped != p.Flipped);
        }
        internal Pose Inverse() => new Pose(0, 0, 0, Flipped ? Angle : -Angle, Flipped).Then(new(-X, -Y, -Z, 0));
        internal Point2 Apply(double x, double y, double scale)
        {
            Pose p = Then(new(x, y, 0, 0));
            return new(R(p.X * scale), R(p.Y * scale));
        }

        internal static Pose Frame(object placement)
        {
            if (placement == null) return default;
            bool flipped = false;
            IIfcCartesianPoint origin;
            IIfcDirection direction;
            if (placement is IIfcAxis2Placement3D axis)
            {
                origin = axis.Location;
                direction = axis.RefDirection;
                if (axis.Axis != null && !Vertical(axis.Axis)) throw new NotSupportedException();
                flipped = axis.Axis?.DirectionRatios[2] < 0;
            }
            else if (placement is IIfcAxis2Placement2D flat)
            {
                origin = flat.Location;
                direction = flat.RefDirection;
            }
            else throw new NotSupportedException();
            if (direction?.DirectionRatios.Count >= 3 && Math.Abs(direction.DirectionRatios[2]) > 1e-8)
                throw new NotSupportedException();
            double a = direction == null ? 0 : Math.Atan2(direction.DirectionRatios[1], direction.DirectionRatios[0]);
            return new(origin.Coordinates[0], origin.Coordinates[1], origin.Coordinates.Count < 3 ? 0 : (double)origin.Coordinates[2], a, flipped);
        }

        internal static bool Vertical(IIfcDirection d) => d?.DirectionRatios.Count == 3 && Math.Abs(d.DirectionRatios[0]) < 1e-8 &&
            Math.Abs(d.DirectionRatios[1]) < 1e-8 && Math.Abs(d.DirectionRatios[2]) > 1e-8;

        internal static Pose At(IIfcObjectPlacement value, int depth = 0)
        {
            if (value == null) return default;
            if (value is not IIfcLocalPlacement local || depth > 80) throw new NotSupportedException();
            return At(local.PlacementRelTo, depth + 1).Then(Frame(local.RelativePlacement));
        }
    }

    private List<Point2> Trace(IIfcCurve line, Pose pose)
    {
        if (line is IIfcPolyline poly)
            return poly.Points.Select(p => pose.Apply(p.Coordinates[0], p.Coordinates[1], MetresPerSourceUnit)).ToList();
        if (line is IIfcIndexedPolyCurve indexed && indexed.Segments.Count == 0)
        {
            if (indexed.Points is IIfcCartesianPointList2D points)
                return points.CoordList.Select(p => pose.Apply(p[0], p[1], MetresPerSourceUnit)).ToList();
            if (indexed.Points is IIfcCartesianPointList3D xyz)
                return xyz.CoordList.Select(p => pose.Apply(p[0], p[1], MetresPerSourceUnit)).ToList();
        }
        throw new NotSupportedException();
    }

    // A window reveal is often exported as an upright profile swept horizontally.
    // Its exact projection is the convex hull of the eight corners of the prism.
    private Polygon Reveal(IIfcExtrudedAreaSolid solid, Pose pose)
    {
        if (solid.SweptArea is not IIfcRectangleProfileDef rect || solid.Position?.RefDirection == null) throw new NotSupportedException();
        IIfcAxis2Placement3D axis = solid.Position;
        double[] Vector(IIfcDirection d)
        {
            double[] v = d.DirectionRatios.Select(n => (double)n).ToArray();
            double len = Math.Sqrt(v.Sum(n => n * n));
            if (v.Length != 3 || len < 1e-10) throw new NotSupportedException();
            return v.Select(n => n / len).ToArray();
        }
        double[] z = Vector(axis.Axis), x = Vector(axis.RefDirection);
        if (Math.Abs(z[2]) > 1e-8 || Math.Abs(x.Zip(z, (a, b) => a * b).Sum()) > 1e-8) throw new NotSupportedException();
        double vx = z[1] * x[2], vy = -z[0] * x[2];
        Pose profile = Pose.Frame(rect.Position);
        List<Coordinate> projected = new();
        foreach (double u in new[] { -rect.XDim / 2, rect.XDim / 2 })
        foreach (double v in new[] { -rect.YDim / 2, rect.YDim / 2 })
        foreach (double w in new[] { 0, (double)solid.Depth * Math.Sign(solid.ExtrudedDirection.DirectionRatios[2]) })
        {
            Pose p = profile.Then(new(u, v, 0, 0));
            double a = axis.Location.Coordinates[0] + x[0] * p.X + vx * p.Y + z[0] * w;
            double b = axis.Location.Coordinates[1] + x[1] * p.X + vy * p.Y + z[1] * w;
            projected.Add(Geo.C(pose.Apply(a, b, MetresPerSourceUnit)));
        }
        return Geo.Factory.CreateMultiPointFromCoords(projected.ToArray()).ConvexHull() as Polygon ?? throw new NotSupportedException();
    }

    private Polygon Footprint(IIfcExtrudedAreaSolid solid, Pose pose)
    {
        if (!Pose.Vertical(solid.ExtrudedDirection)) throw new NotSupportedException();
        if (solid.Position?.Axis != null && !Pose.Vertical(solid.Position.Axis)) return Reveal(solid, pose);
        Pose at = pose.Then(Pose.Frame(solid.Position));
        Polygon result;
        if (solid.SweptArea is IIfcRectangleProfileDef rectangle)
        {
            Pose r = at.Then(Pose.Frame(rectangle.Position));
            double x = rectangle.XDim / 2, y = rectangle.YDim / 2;
            Point2 P(double u, double v) => r.Apply(u, v, MetresPerSourceUnit);
            result = Geo.Poly(new[] { P(-x, -y), P(x, -y), P(x, y), P(-x, y) });
        }
        else if (solid.SweptArea is IIfcArbitraryClosedProfileDef boundary)
        {
            LinearRing Ring(IIfcCurve curve) => Geo.Ring(Trace(curve, at));
            LinearRing[] voids = boundary is IIfcArbitraryProfileDefWithVoids holes
                ? holes.InnerCurves.Select(Ring).ToArray() : Array.Empty<LinearRing>();
            result = Geo.Factory.CreatePolygon(Ring(boundary.OuterCurve), voids);
        }
        else throw new NotSupportedException();
        if (!result.IsValid || result.Area < 1e-7) throw new NotSupportedException();
        return result;
    }

    private static IEnumerable<IIfcRepresentationItem> Parts(IIfcProduct item, string name) =>
        item.Representation?.Representations.Where(r =>
            string.Equals(r.RepresentationIdentifier?.ToString(), name, StringComparison.OrdinalIgnoreCase)).SelectMany(r => r.Items)
            ?? Enumerable.Empty<IIfcRepresentationItem>();

    private Shape Body(IIfcProduct item, Pose relative)
    {
        if (item.ObjectPlacement == null) throw new NotSupportedException();
        Pose frame = relative.Then(Pose.At(item.ObjectPlacement));
        List<Polygon> regions = new();
        foreach (IIfcRepresentationItem part in Parts(item, "Body"))
        {
            if (part is not IIfcExtrudedAreaSolid solid) throw new NotSupportedException();
            regions.Add(Footprint(solid, frame));
        }
        if (regions.Count == 0) throw new NotSupportedException();
        return Geo.Merge(regions);
    }

    private void ReadProduct(IIfcProduct item, Pose relative)
    {
        string id = item.GlobalId.ToString(), label = item.Name?.ToString() ?? item.GetType().Name;
        string role = item.ObjectType?.ToString()?.ToLowerInvariant();
        string kind = item switch
        {
            IIfcSlab slab when slab.PredefinedType?.ToString() is not ("ROOF" or "LANDING") => "outline",
            IIfcWall => "wall", IIfcDoor => "door", IIfcWindow => "window", IIfcColumn => "column",
            IIfcStair => "stair", IIfcGrid => "grid", IIfcTransportElement => "transport",
            IIfcSpace when role is "core" or "stair" or "lift" or "shaft" or "column" or "service" or "corridor" or "landing" or "gallery" => role,
            IIfcAnnotation when role == "ps-grid" => "grid",
            IIfcAnnotation when role?.StartsWith("ps-route-", StringComparison.Ordinal) == true =>
                role.EndsWith("-edge", StringComparison.Ordinal) ? "route-edge" : "route",
            IIfcSpace => "space", _ => null
        };
        if (kind == null) return;
        try
        {
            Pose at = relative.Then(Pose.At(item.ObjectPlacement));
            if (item is IIfcAnnotation)
            {
                int n = 0;
                foreach (IIfcGeometricCurveSet curves in Parts(item, "Annotation").OfType<IIfcGeometricCurveSet>())
                    foreach (IIfcCurve line in curves.Elements.OfType<IIfcCurve>())
                        Add(id + "-" + (++n), kind, role, Trace(line, at), kind == "route-edge");
                if (n == 0) throw new NotSupportedException();
                return;
            }
            if (item is IIfcGrid grid)
            {
                int n = 0;
                foreach (IIfcGridAxis axis in grid.UAxes.Concat(grid.VAxes).Concat(grid.WAxes))
                {
                    List<Point2> line = Trace(axis.AxisCurve, at);
                    Add(id + "-" + (++n), line.Count == 2 ? "grid" : "reference", label, line, false,
                        line.Count != 2 ? "Check curved or compound grid axis." : null);
                }
                return;
            }
            if (item is IIfcWall && Parts(item, "Axis").OfType<IIfcPolyline>().FirstOrDefault() is IIfcCurve path)
            {
                Add(id, kind, label, Trace(path, at), false);
                return;
            }
            // Trace the host opening once, not every frame member, handle and pane.
            IIfcProduct shape = item;
            if (kind is "door" or "window" && item is IIfcElement filling)
                shape = filling.FillsVoids.FirstOrDefault()?.RelatingOpeningElement ?? item;
            Shape body = Body(shape, relative);
            if (item is IIfcSlab slab)
            {
                foreach (IIfcRelVoidsElement relation in slab.HasOpenings)
                {
                    try { body = Geo.Cut(body, Body(relation.RelatedOpeningElement, relative)); }
                    catch (NotSupportedException) { Flag("survey.void", id, "Slab opening needs manual tracing."); }
                }
            }
            foreach (Polygon poly in Geo.Regions(body))
            {
                Add(id, kind, label, Geo.Outline(poly), true);
                if (kind == "outline") _slabs.Add(poly);
                foreach (LineString hole in poly.InteriorRings)
                    Add(id, kind == "outline" ? "void" : "reference", label, hole.Coordinates.Select(Geo.P).ToList(), true);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or ExchangeException or ArgumentException or TopologyException)
        {
            const string note = "No reliable flat profile. Verify the placement and trace this object manually.";
            if (item.ObjectPlacement == null) { Flag("survey.unsupported", id, note); return; }
            try
            {
                Point2 position = relative.Then(Pose.At(item.ObjectPlacement)).Apply(0, 0, MetresPerSourceUnit);
                Add(id, "reference", kind + " · " + label, new() { position }, false, note);
            }
            catch (NotSupportedException) { Flag("survey.unsupported", id, note); }
        }
    }

    private static readonly Lazy<bool> Toolkit = new(() =>
    {
        XbimServices.Current.ConfigureServices(s => s.AddXbimToolkit());
        return true;
    });

    private void ReadIfc(Stream stream, SurveyOptions options)
    {
        if (options.Layers.Count != 0) throw new PlanProblem("survey.layer", "Use --layer with a DXF drawing.");
        _ = Toolkit.Value;
        using MemoryModel model = MemoryModel.OpenReadStep21(stream);
        Source = model.SchemaVersion.ToString().ToUpperInvariant();
        IIfcProject project = model.Instances.OfType<IIfcProject>().SingleOrDefault();
        bool length = project?.UnitsInContext?.Units.OfType<IIfcNamedUnit>().Any(u => u.UnitType == IfcUnitEnum.LENGTHUNIT) == true;
        double scale = length ? 1 / model.ModelFactors.OneMetre : 0;
        if (options.Units != null)
        {
            if (Math.Abs(Scale(options.Units) - scale) > 1e-10)
                Flag("survey.units", "", "Overriding IFC length units. Verify a known dimension.");
            scale = Scale(options.Units);
        }
        if (scale <= 0 || !double.IsFinite(scale)) throw new PlanProblem("survey.units", "Confirm IFC units and pass --units mm, cm, m, ft or in.");
        MetresPerSourceUnit = scale;
        List<IIfcBuildingStorey> choices = model.Instances.OfType<IIfcBuildingStorey>().OrderBy(s => (double?)s.Elevation)
            .ThenBy(s => s.EntityLabel).ToList();
        foreach (IIfcBuildingStorey s in choices)
            Levels.Add(new(s.GlobalId.ToString(), s.Name?.ToString() ?? "", s.Elevation.HasValue ? R(s.Elevation.Value * scale) : null));
        if (choices.Count == 0) throw new PlanProblem("survey.storey", "Export an IFC containing building storeys.");
        if (options.Storey != null)
            choices = choices.Where(s => s.GlobalId.ToString() == options.Storey ||
                string.Equals(s.Name?.ToString()?.Replace(" / ", "/"), options.Storey.Replace(" / ", "/"), StringComparison.OrdinalIgnoreCase)).ToList();
        if (choices.Count != 1)
        {
            Flag("survey.storey", "", "Rerun with --storey and one unique storey name or IFC GlobalId from the list.");
            return;
        }
        IIfcBuildingStorey level = choices[0];
        Storey = level.GlobalId.ToString();
        Pose frame;
        try { frame = Pose.At(level.ObjectPlacement); }
        catch (NotSupportedException) { throw new PlanProblem("survey.placement", "Provide a storey with a horizontal local placement."); }
        if (frame.Flipped) Flag("survey.placement", Storey, "The storey uses a downward local Z axis. Check orientation and north.");
        Origin = frame.Apply(0, 0, scale);
        Rotation = R(Math.IEEERemainder(frame.Angle * 180 / Math.PI, 360));
        IEnumerable<IIfcProduct> contained = level.ContainsElements.SelectMany(r => r.RelatedElements);
        IEnumerable<IIfcProduct> spaces = level.IsDecomposedBy.SelectMany(r => r.RelatedObjects).OfType<IIfcProduct>();
        foreach (IIfcProduct item in contained.Concat(spaces).DistinctBy(p => p.EntityLabel).OrderBy(p => p.EntityLabel))
            ReadProduct(item, frame.Inverse());
    }
}
