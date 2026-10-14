using System.Globalization;
using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;
using FloorPlan.Engine.Validation;

namespace FloorPlan.Engine.Output;

/// <summary>Converts plans to the output contract (metres).</summary>
public static class PlanWriter
{
    public const string SchemaVersion = "3.0";

    public static double M(long mm) => mm / 1000.0;

    public static PointOut Pt(long x, long y) => new(M(x), M(y));

    public static PolygonOut Polygon(Rect r) => new(new[] { Pt(r.MinX, r.MinY), Pt(r.MaxX, r.MinY), Pt(r.MaxX, r.MaxY), Pt(r.MinX, r.MaxY), Pt(r.MinX, r.MinY) });

    public static BoundsOut Bounds(Rect r) => new(M(r.MinX), M(r.MinY), M(r.MaxX), M(r.MaxY), M(r.Width), M(r.Height), Math.Round(r.Area / 1e6, 4));

    public static LineOut Line(Segment s) => new(Pt(s.PointAt(s.Lo).X, s.PointAt(s.Lo).Y), Pt(s.PointAt(s.Hi).X, s.PointAt(s.Hi).Y));

    public static DiagnosticOut Diagnostic(Diagnostic d) => new(d.Severity.ToString().ToLowerInvariant(), d.Code, d.Message, d.ElementId);

    public static SiteOut Site(Site site)
    {
        Rect b = site.Plate.Bounds!.Value;
        return new SiteOut(
            Outlines(site.Plate).Select(ring => new PolygonOut(ring)).ToList(),
            Bounds(b),
            Math.Round(site.Plate.Area / 1e6, 4),
            site.Cores.Select(c => new CoreOut(c.Id, c.Type, c.Accessible, Outlines(c.Region).Select(ring => new PolygonOut(ring)).ToList(), Bounds(c.Region.Bounds!.Value))).ToList(),
            site.Entries.Select(e => Pt(e.X, e.Y)).ToList());
    }

    public static VariantOut Variant(Plan plan, Brief brief, int rank, string strategy, IReadOnlyList<Diagnostic> findings, PlanMetrics metrics)
    {
        IReadOnlyList<Wall> walls = Walls.Derive(plan);
        bool valid = findings.All(f => f.Severity != Severity.Error);
        HashSet<string> lit = plan.Windows.Select(w => w.SpaceId).ToHashSet();

        List<UnitOut> units = plan.Units.Select(u =>
        {
            Region region = Region.From(plan.RoomsOf(u).Select(r => r.Rect));
            List<PointOut> ring = Outlines(region).FirstOrDefault() ?? new List<PointOut>();
            Door? entrance = plan.Doors.FirstOrDefault(d => d.Kind == DoorKind.Entrance && (u.RoomIds.Contains(d.To) || u.RoomIds.Contains(d.From)));
            return new UnitOut(u.Id, u.Type, u.Name, new PolygonOut(ring), Bounds(region.Bounds!.Value), Math.Round(region.Area / 1e6, 4), u.RoomIds, entrance?.Id);
        }).ToList();

        List<RoomOut> rooms = plan.Spaces
            .Where(s => !s.Type.IsCirculation())
            .Select(s => new RoomOut(s.Id, s.UnitId, s.Type.Name(), s.Name, Polygon(s.Rect), Bounds(s.Rect), Math.Round(s.Rect.Area / 1e6, 4), M(s.Rect.Width), M(s.Rect.Height), lit.Contains(s.Id)))
            .ToList();

        List<CorridorOut> corridors = plan.Spaces
            .Where(s => s.Type.IsCirculation())
            .Select(s =>
            {
                Rect r = s.Rect;
                bool alongX = r.Width >= r.Height;
                LineOut centre = alongX
                    ? new LineOut(new PointOut(M(r.MinX), r.CenterY / 1000.0), new PointOut(M(r.MaxX), r.CenterY / 1000.0))
                    : new LineOut(new PointOut(r.CenterX / 1000.0, M(r.MinY)), new PointOut(r.CenterX / 1000.0, M(r.MaxY)));
                return new CorridorOut(s.Id, s.Type.Name(), s.Name, Polygon(r), Bounds(r), Math.Round(r.Area / 1e6, 4), M(r.ShortSide), centre);
            })
            .ToList();

        List<WallOut> wallsOut = walls.Select(w => new WallOut(w.Id, Wall.LayerType(w.Kind), Line(w.Line), M(w.Thickness), new[] { w.LowSide, w.HighSide })).ToList();

        List<DoorOut> doors = plan.Doors.Select(d =>
        {
            (long x, long y) = d.Span.PointAt(d.Center);
            return new DoorOut(
                d.Id,
                d.Kind.ToString().ToLowerInvariant(),
                Pt(x, y),
                M(d.Width),
                d.Axis == Axis.X ? "x" : "y",
                Walls.Host(walls, d)?.Id,
                new[] { d.From, d.To },
                d.HingeAtLow ? "start" : "end",
                d.SwingIntoTo ? d.To : d.From,
                Line(d.Span));
        }).ToList();

        List<WindowOut> windows = plan.Windows.Select(w =>
        {
            (long x, long y) = w.Span.PointAt(w.Center);
            Wall? host = walls.FirstOrDefault(wall => wall.Line.Axis == w.Axis && wall.Line.At == w.At && wall.Line.Overlap(w.Span) > 0);
            return new WindowOut(w.Id, w.SpaceId, Pt(x, y), M(w.Width), w.Axis == Axis.X ? "x" : "y", host?.Id, Line(w.Span));
        }).ToList();

        List<LabelOut> labels = plan.Spaces
            .Where(s => s.UnitId is not null || s.Type == RoomType.Storage || s.Type == RoomType.Lobby)
            .Select(s => new LabelOut("label-" + s.Id, $"{s.Name} {(s.Rect.Area / 1e6).ToString("0.0", CultureInfo.InvariantCulture)} m²", new PointOut(s.Rect.CenterX / 1000.0, s.Rect.CenterY / 1000.0), s.Id))
            .ToList();

        List<CheckOut> checks = PlanValidator.CheckNames.Select(name =>
        {
            List<Diagnostic> group = findings.Where(f => f.Code.StartsWith(name + ".", StringComparison.Ordinal)).ToList();
            Diagnostic? worst = group.OrderByDescending(f => f.Severity).FirstOrDefault();
            return new CheckOut(name, group.All(f => f.Severity != Severity.Error), worst?.Severity.ToString().ToLowerInvariant() ?? "info", worst?.Message ?? string.Empty, worst?.ElementId);
        }).Concat(findings.Select(f => new CheckOut(f.Code, f.Severity != Severity.Error, f.Severity.ToString().ToLowerInvariant(), f.Message, f.ElementId))).ToList();

        ValidationOut validation = new(valid, findings.Count(f => f.Severity == Severity.Error), findings.Count(f => f.Severity == Severity.Warning), checks);
        MetricsOut metricsOut = new(
            Math.Round(metrics.GrossArea / 1e6, 2),
            Math.Round(metrics.NetArea / 1e6, 2),
            Math.Round(metrics.CirculationArea / 1e6, 2),
            Math.Round(metrics.CoreArea / 1e6, 2),
            Math.Round(metrics.CommonStorageArea / 1e6, 2),
            Math.Round(metrics.NetGross, 4),
            Math.Round(metrics.NetArea / 1e6, 2),
            Math.Round(metrics.CirculationArea / 1e6, 2),
            metrics.UnitCount,
            metrics.RoomCount,
            metrics.UnitMix,
            Math.Round(metrics.MixMatch, 4),
            Math.Round(metrics.UnitQuality, 4),
            Math.Round(metrics.Daylight, 4),
            Math.Round(metrics.Efficiency, 4),
            metrics.Score);

        return new VariantOut(
            plan.Id,
            rank,
            valid ? "valid" : "invalid",
            strategy,
            metrics.Score,
            units,
            rooms,
            corridors,
            wallsOut,
            doors,
            windows,
            labels,
            metricsOut,
            validation,
            plan.Notes.Select(Diagnostic).ToList(),
            Topology(plan));
    }

    private static TopologyOut Topology(Plan plan)
    {
        List<NodeOut> nodes = new() { new NodeOut("floorplate", "floorplate", null, null) };
        nodes.AddRange(plan.Site.Cores.Select(c => new NodeOut(c.Id, "core", c.Id, "floorplate")));
        nodes.AddRange(plan.Units.Select(u => new NodeOut(u.Id, "unit", u.Id, "floorplate")));
        nodes.AddRange(plan.Spaces.Select(s => new NodeOut(s.Id, s.Type.IsCirculation() ? s.Type.Name() : "room", s.Id, s.UnitId ?? "floorplate")));
        List<EdgeOut> edges = plan.Doors.Select(d => new EdgeOut(d.From, d.To, d.Kind.ToString().ToLowerInvariant(), d.Id)).ToList();
        return new TopologyOut(nodes, edges);
    }

    /// <summary>Outline rings of a region (counter-clockwise outer rings first), closed (first point repeated).</summary>
    public static List<List<PointOut>> Outlines(Region region)
    {
        // Directed boundary edges with the region on the left: bottom edges run +x, right +y, top -x, left -y.
        List<((long X, long Y) From, (long X, long Y) To)> edges = new();
        foreach (Segment s in region.BoundaryEdges())
        {
            foreach ((long lo, long hi) in Split(s, region))
            {
                if (s.Axis == Axis.X)
                {
                    bool regionAbove = region.ContainsPointStrictly((lo + hi) / 2.0, s.At + 0.5);
                    edges.Add(regionAbove ? ((lo, s.At), (hi, s.At)) : ((hi, s.At), (lo, s.At)));
                }
                else
                {
                    bool regionLeft = region.ContainsPointStrictly(s.At - 0.5, (lo + hi) / 2.0);
                    edges.Add(regionLeft ? ((s.At, lo), (s.At, hi)) : ((s.At, hi), (s.At, lo)));
                }
            }
        }

        Dictionary<(long, long), List<int>> outgoing = new();
        for (int i = 0; i < edges.Count; i++)
        {
            (outgoing.TryGetValue(edges[i].From, out List<int>? list) ? list : outgoing[edges[i].From] = new()).Add(i);
        }

        bool[] used = new bool[edges.Count];
        List<List<PointOut>> rings = new();
        foreach (int start in Enumerable.Range(0, edges.Count).OrderBy(i => edges[i].From.Y).ThenBy(i => edges[i].From.X))
        {
            if (used[start])
            {
                continue;
            }

            List<(long X, long Y)> points = new();
            int cur = start;
            while (!used[cur])
            {
                used[cur] = true;
                points.Add(edges[cur].From);
                (long X, long Y) at = edges[cur].To;
                (long dx, long dy) dir = (Math.Sign(at.X - edges[cur].From.X), Math.Sign(at.Y - edges[cur].From.Y));
                List<int> options = (outgoing.GetValueOrDefault(at) ?? new()).Where(i => !used[i]).ToList();
                if (options.Count == 0)
                {
                    break;
                }

                // At a pinch point take the left-most turn so rings stay simple.
                cur = options.OrderBy(i => TurnRank(dir, (Math.Sign(edges[i].To.X - at.X), Math.Sign(edges[i].To.Y - at.Y)))).First();
            }

            List<(long X, long Y)> simplified = Simplify(points);
            if (simplified.Count >= 4)
            {
                List<PointOut> ring = simplified.Select(p => Pt(p.X, p.Y)).ToList();
                ring.Add(ring[0]);
                rings.Add(ring);
            }
        }

        return rings;
    }

    private static IEnumerable<(long Lo, long Hi)> Split(Segment s, Region region)
    {
        // Break boundary segments at every vertex lying on them so rings can turn there.
        SortedSet<long> cuts = new() { s.Lo, s.Hi };
        foreach (Segment o in region.BoundaryEdges())
        {
            if (o.Axis != s.Axis && o.Lo <= s.At && o.Hi >= s.At && o.At > s.Lo && o.At < s.Hi)
            {
                cuts.Add(o.At);
            }
        }

        long[] c = cuts.ToArray();
        for (int i = 0; i + 1 < c.Length; i++)
        {
            yield return (c[i], c[i + 1]);
        }
    }

    private static int TurnRank((long X, long Y) dir, (long X, long Y) next)
    {
        long cross = (dir.X * next.Y) - (dir.Y * next.X);
        return cross > 0 ? 0 : cross == 0 ? 1 : 2;
    }

    private static List<(long X, long Y)> Simplify(List<(long X, long Y)> points)
    {
        List<(long X, long Y)> result = new();
        for (int i = 0; i < points.Count; i++)
        {
            (long X, long Y) p = points[(i - 1 + points.Count) % points.Count], c = points[i], n = points[(i + 1) % points.Count];
            if (!((p.X == c.X && c.X == n.X) || (p.Y == c.Y && c.Y == n.Y)))
            {
                result.Add(c);
            }
        }

        return result;
    }
}
