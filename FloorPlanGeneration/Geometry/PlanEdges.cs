using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Geometry
{
    // One representation for a straight run, independent of edge winding. Used
    // for shared walls, openings, façade contact and post-edit checks.
    internal readonly struct PlanEdge
    {
        public PlanEdge(bool vertical, double axis, double start, double end)
        {
            Vertical = vertical;
            Axis = axis;
            Lo = Math.Min(start, end);
            Hi = Math.Max(start, end);
        }

        public PlanEdge(Point2 a, Point2 b)
            : this(Math.Abs(a.X - b.X) < Math.Abs(a.Y - b.Y), a, b) { }

        private PlanEdge(bool vertical, Point2 a, Point2 b)
            : this(vertical, vertical ? a.X : a.Y, vertical ? a.Y : a.X, vertical ? b.Y : b.X) { }

        public bool Vertical { get; }
        public double Axis { get; }
        public double Lo { get; }
        public double Hi { get; }
        public double Length => Hi - Lo;
        public double Mid => (Hi + Lo) * 0.5;
        public Point2 At(double along) => Vertical ? new Point2(Axis, along) : new Point2(along, Axis);
        public double Along(Point2 point) => Vertical ? point.Y : point.X;
        public double Offset(Point2 point) => Math.Abs(Axis - (Vertical ? point.X : point.Y));

        public bool Covers(Point2 point, double width, double tolerance)
        {
            return Offset(point) <= tolerance && Along(point) - width * 0.5 >= Lo - tolerance && Along(point) + width * 0.5 <= Hi + tolerance;
        }

        public PlanEdge? Shared(PlanEdge other, double tolerance = 0.000001)
        {
            if (Vertical != other.Vertical || Math.Abs(Axis - other.Axis) > tolerance) return null;
            double lo = Math.Max(Lo, other.Lo);
            double hi = Math.Min(Hi, other.Hi);
            return hi - lo > tolerance ? new PlanEdge(Vertical, Axis, lo, hi) : (PlanEdge?)null;
        }

        public static PlanEdge? Between(Bounds2 a, Bounds2 b)
        {
            const double tolerance = 0.000001;
            if (Math.Abs(a.MaxY - b.MinY) < tolerance || Math.Abs(b.MaxY - a.MinY) < tolerance)
            {
                double y = Math.Max(a.MinY, b.MinY);
                return new PlanEdge(false, y, a.MinX, a.MaxX).Shared(new PlanEdge(false, y, b.MinX, b.MaxX));
            }
            if (Math.Abs(a.MaxX - b.MinX) < tolerance || Math.Abs(b.MaxX - a.MinX) < tolerance)
            {
                double x = Math.Max(a.MinX, b.MinX);
                return new PlanEdge(true, x, a.MinY, a.MaxY).Shared(new PlanEdge(true, x, b.MinY, b.MaxY));
            }
            return null;
        }

        public static IEnumerable<PlanEdge> Ring(PolygonInput polygon)
        {
            List<Point2> points = polygon.Points;
            for (int i = 0; i < points.Count; i++)
            {
                Point2 a = points[i];
                Point2 b = points[(i + 1) % points.Count];
                if (a.DistanceTo(b) > 0.000001) yield return new PlanEdge(a, b);
            }
        }

        // Adjacent rooms often split one wall into several different edges.
        // Merge the entire line, allowing disjoint intervals on the same axis.
        public static IEnumerable<PlanEdge> Union(IEnumerable<PlanEdge> edges)
        {
            PlanEdge? run = null;
            foreach (PlanEdge edge in edges.OrderBy(e => e.Vertical).ThenBy(e => e.Axis).ThenBy(e => e.Lo))
            {
                if (run.HasValue)
                {
                    PlanEdge last = run.Value;
                    if (last.Vertical == edge.Vertical && Math.Abs(last.Axis - edge.Axis) < 0.000001 && edge.Lo <= last.Hi + 0.000001)
                    {
                        run = new PlanEdge(last.Vertical, last.Axis, last.Lo, Math.Max(last.Hi, edge.Hi));
                        continue;
                    }
                    yield return last;
                }
                run = edge;
            }
            if (run.HasValue) yield return run.Value;
        }

        public bool OnSide(Bounds2 bounds, string side, double tolerance = 0.000001)
        {
            switch (side)
            {
                case "north": return !Vertical && Math.Abs(Axis - bounds.MaxY) <= tolerance;
                case "south": return !Vertical && Math.Abs(Axis - bounds.MinY) <= tolerance;
                case "east": return Vertical && Math.Abs(Axis - bounds.MaxX) <= tolerance;
                case "west": return Vertical && Math.Abs(Axis - bounds.MinX) <= tolerance;
                default: return false;
            }
        }
    }
}
