using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Exchange;

internal sealed record HomeRoute(string Unit, string Type, string Door, string Core, double DistanceM, List<Point2> Path);

/// Shortest walk on the nominated circulation axes. Attach each door at the nearest
/// visible point before the graph search so the result cannot cut through a flat.
internal static class WalkNetwork
{
    internal static bool Common(PlanSpace s) => s.Kind is "corridor" or "gallery" or "landing";
    internal static bool Vertical(PlanSpace s) => s.Kind is "core" or "lift" or "stair";
    internal static List<Axis2> DefaultAxes(IEnumerable<PlanSpace> halls)
    {
        List<Axis2> result = new();
        foreach (PlanSpace hall in halls)
        {
            Axis2 edge = Geo.Sides(hall.Boundary).MaxBy(e => e.Length);
            double[] u = hall.Boundary.Select(edge.Along).ToArray(), v = hall.Boundary.Select(edge.Offset).ToArray();
            double y = (v.Min() + v.Max()) / 2;
            result.Add(new Axis2(edge.At(u.Min(), y), edge.At(u.Max(), y)));
        }
        return result;
    }

    internal static List<HomeRoute> Measure(BuildingModel model, IReadOnlyList<Axis2>? axes)
    {
        List<PlanSpace> halls = model.Zones.Where(Common).ToList();
        Dictionary<string, string> doors = model.Spaces.Where(s => s.UnitId != null).ToDictionary(s => s.Id, s => s.UnitId!);
        Dictionary<string, string> kinds = model.Zones.ToDictionary(s => s.Id, s => s.Kind);
        HashSet<string> cores = model.Zones.Where(Vertical).Select(s => s.Id).ToHashSet();
        HashSet<string> hallIds = halls.Select(h => h.Id).ToHashSet();
        List<HomeRoute> result = new();
        if (halls.Count == 0 || cores.Count == 0) return result;
        Shape region = Geo.Merge(halls.Select(h => Geo.Poly(h.Boundary)));
        IPreparedGeometry clear = PreparedGeometryFactory.Prepare(region.Buffer(.00005));
        axes ??= DefaultAxes(halls);
        List<Point2> vertices = new();
        List<List<(int To, double Metres)>> edges = new();
        Dictionary<(long, long), int> byPoint = new();
        int Add(Point2 p)
        {
            (long, long) key = ((long)Math.Round(p.X * 10000), (long)Math.Round(p.Y * 10000));
            if (byPoint.TryGetValue(key, out int index)) return index;
            byPoint.Add(key, vertices.Count);
            edges.Add(new());
            vertices.Add(p);
            return vertices.Count - 1;
        }
        void Link(int a, int b)
        {
            if (a == b) return;
            Point2 p = vertices[a], q = vertices[b];
            if (!clear.Covers(Geo.Line(p, q))) return;
            edges[a].Add((b, p.DistanceTo(q)));
            edges[b].Add((a, p.DistanceTo(q)));
        }

        for (int i = 0; i < axes.Count; i++)
        {
            Axis2 a = axes[i];
            Add(a.A);
            Add(a.B);
            for (int j = 0; j < i; j++)
            {
                Axis2 b = axes[j];
                double k = a.Offset(b.B) - a.Offset(b.A);
                if (Math.Abs(k) < 1e-8) continue;
                Point2 cross = b.At(-a.Offset(b.A) / k * b.Length);
                if (a.Contains(cross) && b.Contains(cross)) Add(cross);
            }
        }
        Dictionary<int, string> goals = new();
        List<(string Unit, string Door, int Node)> starts = new();
        foreach (ModelOpening o in model.Openings.Where(o => o.Kind != "window" && o.ConnectsSpaces.Any(hallIds.Contains)))
        {
            string? other = o.ConnectsSpaces.FirstOrDefault(id => !hallIds.Contains(id));
            if (other == null || !cores.Contains(other) && !doors.ContainsKey(other)) continue;
            Point2 p = o.Location;
            Point2? foot = axes.Select(a => a.Nearest(p)).OrderBy(q => p.DistanceTo(q))
                .FirstOrDefault(q => p.DistanceTo(q) < Geo.Eps || clear.Covers(Geo.Line(p, q)));
            if (foot == null) continue;
            int node = Add(p);
            Link(node, Add(foot));
            if (cores.Contains(other)) goals[node] = other;
            else starts.Add((doors[other], o.Id, node));
        }
        foreach (Axis2 axis in axes)
        {
            int[] line = Enumerable.Range(0, vertices.Count).Where(i => axis.Contains(vertices[i], 0, .00012))
                .OrderBy(i => axis.Along(vertices[i])).ToArray();
            for (int i = 1; i < line.Length; i++) Link(line[i - 1], line[i]);
        }

        PriorityQueue<int, (double, int)> open = new();
        double[] distance = Enumerable.Repeat(double.PositiveInfinity, vertices.Count).ToArray();
        int[] next = Enumerable.Repeat(-1, vertices.Count).ToArray();
        foreach (int i in goals.Keys)
        {
            distance[i] = 0;
            open.Enqueue(i, (0, i));
        }
        while (open.TryDequeue(out int current, out (double Length, int Index) cost))
        {
            if (cost.Length > distance[current]) continue;
            foreach ((int to, double metres) in edges[current])
            {
                double d = cost.Length + metres;
                if (d >= distance[to] - 1e-8) continue;
                distance[to] = d;
                next[to] = current;
                open.Enqueue(to, (d, to));
            }
        }
        foreach ((string unit, string door, int node) in starts.Where(s => double.IsFinite(distance[s.Node]))
            .OrderBy(s => distance[s.Node]).DistinctBy(s => s.Unit))
        {
            List<Point2> path = new();
            int goal = node;
            for (int i = node; i >= 0; i = next[i])
            {
                if (path.Count >= 2 && new Axis2(path[^2], vertices[i]).Contains(path[^1])) path.RemoveAt(path.Count - 1);
                path.Add(vertices[i]);
                goal = i;
            }
            result.Add(new HomeRoute(unit, kinds.GetValueOrDefault(unit, "home"), door, goals[goal], Math.Round(distance[node], 6), path));
        }
        return result.OrderBy(r => r.Unit, StringComparer.Ordinal).ToList();
    }
}
