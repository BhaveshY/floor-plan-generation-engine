using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;

namespace FloorPlanGeneration.Cli;

internal sealed partial class StudioProject
{
    private void MovePolygon(BuildingModel source, List<string> moves)
    {
        if (moves.Count == 0) return;
        Dictionary<string, double> distances = new();
        foreach (string move in moves)
        {
            int split = move.LastIndexOf('=');
            if (split <= 0 || !double.TryParse(move[(split + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double delta) ||
                !double.IsFinite(delta) || Math.Abs(delta) < .001 || Math.Abs(delta) > 25)
                throw new PlanProblem("move.format", "Give a signed distance in metres.", move);
            string name = move[..split].Trim();
            distances[name] = distances.GetValueOrDefault(name) + delta;
        }
        // All arrows in a request refer to the displayed drawing. Locate doors on the original hosts,
        // then carry their pins with the moving walls. Repeated nudges use the same original reference.
        HashSet<string> cuts = source.Openings.Select(o => o.Id).ToHashSet();
        foreach ((string name, double delta) in distances.OrderByDescending(item => cuts.Contains(item.Key)))
        {
            if (Math.Abs(delta) > 25) throw new PlanProblem("move.format", "Keep each combined displacement within 25 m.", name);
            if (Math.Abs(delta) > Geo.Eps) MoveFeature(source, name, delta);
        }
    }

    private void MoveFeature(BuildingModel source, string name, double delta)
    {
        if (source.Openings.Find(o => o.Id == name) is ModelOpening cut)
        {
            Axis2 host = source.Walls.First(w => w.Id == cut.HostWall).Frame();
            Blueprint.OpeningLocations ??= new();
            Point2 at = Blueprint.OpeningLocations.GetValueOrDefault(name) ?? cut.Location;
            Point2 to = host.At(host.Along(at) + delta);
            if (!host.Contains(to, cut.Width / 2 + OpeningPlan.ReturnM))
                throw new PlanProblem("move.opening", "Keep both ends of this opening on its original host wall.", name);
            Blueprint.OpeningLocations[name] = to;
            for (int i = 0; i < Blueprint.Bays.Count; i++)
            {
                BaySpec bay = Blueprint.Bays[i];
                if ("door-" + bay.Id == name) Blueprint.Bays[i] = bay with { Entry = to };
            }
            return;
        }
        if (source.Walls.Find(w => w.Id == name) is ModelWall wall)
        {
            if (wall.Kind != "room_partition")
                throw new PlanProblem("move.locked", "Only an interior apartment partition can move.", name);
            List<BaySpec> matches = Blueprint.Bays.Where(b => b.Rooms?.Any(r =>
                Geo.Sides(r.Outline).Any(e => e.Shared(wall.Frame()).HasValue)) == true).ToList();
            if (matches.Count != 1)
                throw new PlanProblem("move.wall", "Select one interior wall on the latest room drawing.", name);
            Translate(matches[0], wall.Frame(), delta, name);
            return;
        }
        int dot = name.LastIndexOf('.');
        if (dot <= 0) throw new PlanProblem("move.room", "Use room-id.east=0.15, wall-id=0.15 or opening-id=0.15.", name);
        string id = Locked.Resolve(source, name[..dot]);
        BaySpec home = Blueprint.Bays.Find(b => b.Rooms?.Any(r => r.Id == id) == true);
        if (home == null) throw new PlanProblem("move.room", "Choose a unique room on the selected floor.", id);
        (double x, double y) = name[(dot + 1)..] switch
        {
            "north" => (0d, 1d), "south" => (0d, -1d), "east" => (1d, 0d), "west" => (-1d, 0d),
            _ => throw new PlanProblem("move.side", "Use north, south, east or west.", name)
        };
        FixedZone room = home.Rooms.Find(r => r.Id == id);
        Polygon shape = Geo.Poly(room.Outline);
        List<(Axis2 Axis, int Sign)> candidates = new();
        foreach (Axis2 axis in Geo.Sides(room.Outline))
        {
            int outward = shape.Covers(Geo.Pt(axis.At(axis.Length / 2, .001))) ? -1 : 1;
            if (outward * (axis.X * y - axis.Y * x) >= Math.Sqrt(.5) - 1e-8) candidates.Add((axis, outward));
        }
        if (candidates.Count != 1)
            throw new PlanProblem("move.edge", "That side is ambiguous. Use the interior wall ID from plan.model.json.", name);
        (Axis2 edge, int sign) = candidates[0];
        Translate(home, edge, sign * delta, name);
    }

    private void Translate(BaySpec home, Axis2 axis, double step, string name)
    {
        // Follow a partition through T junctions, stopping at a gap or the
        // apartment envelope. Disconnected collinear walls must stay put.
        List<Axis2> edges = home.Rooms.SelectMany(r => Geo.Sides(r.Outline)).ToList();
        bool On(Point2 p) => Math.Abs(axis.Offset(p)) < Geo.Eps;
        List<Axis2> aligned = edges.Where(e => On(e.A) && On(e.B)).ToList();
        double lo = 0, hi = axis.Length;
        bool grew;
        do
        {
            grew = false;
            foreach (Axis2 edge in aligned)
            {
                double a = axis.Along(edge.A), b = axis.Along(edge.B);
                if (Math.Max(a, b) < lo - Geo.Eps || Math.Min(a, b) > hi + Geo.Eps) continue;
                if (Math.Min(a, b) < lo) { lo = Math.Min(a, b); grew = true; }
                if (Math.Max(a, b) > hi) { hi = Math.Max(a, b); grew = true; }
            }
        } while (grew);
        Axis2 full = new(axis.At(lo), axis.At(hi));
        if (Geo.Sides(home.Outline).Any(e => e.Shared(full).HasValue))
            throw new PlanProblem("move.locked", "Choose an interior partition clear of the apartment perimeter.", name);

        Point2 Shift(Point2 p)
        {
            if (!full.Contains(p)) return p;
            Point2 moved = null;
            foreach (Axis2 adjacent in edges.Where(e => e.Contains(p)))
            {
                double cross = axis.X * adjacent.Y - axis.Y * adjacent.X;
                if (Math.Abs(cross) < .00001) continue;
                Point2 q = adjacent.At(adjacent.Along(p) + step / cross);
                if (moved != null && !q.EqualsWithin(moved, .0001))
                    throw new PlanProblem("move.junction", "A corner or skew junction fixes that wall in place.", name);
                moved = q;
            }
            return moved ?? axis.At(axis.Along(p), step);
        }

        for (int i = 0; i < home.Rooms.Count; i++)
        {
            FixedZone room = home.Rooms[i];
            List<Point2> next = room.Outline.Select(Shift).ToList();
            foreach (Axis2 edge in Geo.Sides(room.Outline))
                if (edge.Along(Shift(edge.B)) - edge.Along(Shift(edge.A)) < .05)
                    throw new PlanProblem("move.crossing", "This move collapses a wall or crosses a room corner.", room.Id);
            home.Rooms[i] = room with { Outline = next };
        }
        if (Blueprint.OpeningLocations == null) return;
        foreach ((string id, Point2 point) in Blueprint.OpeningLocations.ToArray())
            if (full.Contains(point)) Blueprint.OpeningLocations[id] = axis.At(axis.Along(point), step);
    }
}
