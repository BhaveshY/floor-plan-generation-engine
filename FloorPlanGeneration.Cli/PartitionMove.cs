using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Cli;

// Move the complete shared partition inside one unit. The adjacent edges,
// opening centres and actual room areas must travel with it. Never drag a
// façade, a neighbouring apartment or a core to make a brief fit.
internal static class PartitionMove
{
    private const double Epsilon = 0.000001;
    private static PlanEdge Edge(WallLayout w) => new PlanEdge(w.Centerline.Start, w.Centerline.End);

    public static void Apply(LayoutVariant plan, GeometryEdits edits, string move)
    {
        int split = move.LastIndexOf('=');
        if (split <= 0 || !double.TryParse(move[(split + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double delta) ||
            !double.IsFinite(delta) || Math.Abs(delta) < 0.001 || Math.Abs(delta) > 100)
            throw new PlanProblem("move.format", "Use a signed distance in metres, e.g. --move \"Bedroom 1.east=0.30\".");
        string name = move[..split].Trim();
        DoorOpening door = plan.DoorsOpenings.Find(d => d.Id == name);
        if (door != null)
        {
            PlanEdge wall = Edge(plan.Walls.First(w => w.Id == door.HostWall));
            edits.Door[door.Id] = wall.At(wall.Along(door.Location) + delta);
            return;
        }
        int dot = name.LastIndexOf('.');
        string side = name[(dot + 1)..].ToLowerInvariant();
        if (dot < 1 || side is not ("north" or "east" or "south" or "west"))
            throw new PlanProblem("move.side", "Use roomID.north, .east, .south or .west, or a door ID.", name);
        string key = name[..dot];
        List<RoomLayout> matches = plan.Rooms.Where(r => r.Id == key || string.Equals(r.PlanLabel, key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1)
            throw new PlanProblem("move.room", "Choose a unique room ID from plan.model.json.", key);
        RoomLayout room = matches[0];
        UnitLayout unit = plan.Units.First(u => u.Id == room.UnitId);
        List<PlanEdge> sides = PlanEdge.Ring(room.Polygon).Where(e => e.OnSide(room.Bounds, side)).ToList();
        if (sides.Count != 1 || sides[0].OnSide(unit.Bounds, side))
            throw new PlanProblem("move.locked", "Only a straight interior partition can move. The unit boundary is fixed.", key);
        PlanEdge segment = sides[0];
        if (side is "west" or "south") delta = -delta;

        // Include all collinear T-junctions until the partition ends. Clip by
        // unit so a repeated wall rhythm on another floor or bay is unrelated.
        List<WallLayout> partitions = plan.Walls.Where(w => w.LayerType == "room_partition" &&
            Inside(w.Centerline.Start, unit.Bounds) && Inside(w.Centerline.End, unit.Bounds)).ToList();
        PlanEdge? run = PlanEdge.Union(partitions.Select(Edge)).Where(e => e.Shared(segment)?.Length >= segment.Length - Epsilon)
            .Select(e => (PlanEdge?)e).FirstOrDefault();
        if (run == null) throw new PlanProblem("move.locked", "This edge is not a continuous internal partition.", key);
        PlanEdge axis = run.Value;
        bool OnAxis(Point2 p) => axis.Covers(p, 0, Epsilon);
        Point2 Shift(Point2 p) => !OnAxis(p) ? p : axis.Vertical ? new Point2(p.X + delta, p.Y) : new Point2(p.X, p.Y + delta);

        int changed = 0;
        foreach (RoomLayout neighbour in unit.Rooms.Where(r => PlanEdge.Ring(r.Polygon).Any(e => e.Shared(axis).HasValue)))
        {
            Bounds2 bounds = neighbour.Bounds;
            double near = axis.Vertical ? bounds.MinX : bounds.MinY;
            double far = axis.Vertical ? bounds.MaxX : bounds.MaxY;
            double span = far - near + (Math.Abs(axis.Axis - near) < Epsilon ? -delta : delta);
            if (span < Epsilon) throw new PlanProblem("move.crossing", "This shift would remove or invert a room.", neighbour.Id);
            edits.Room[neighbour.Id] = neighbour.Polygon.Points.Select(Shift).ToList();
            changed++;
        }
        if (changed < 2) throw new PlanProblem("move.locked", "The partition must be shared between rooms.", key);

        HashSet<string> hosts = new HashSet<string>();
        foreach (WallLayout wall in partitions)
        {
            LineInput line = wall.Centerline;
            if (Edge(wall).Shared(axis).HasValue) hosts.Add(wall.Id);
            if (OnAxis(line.Start) || OnAxis(line.End))
                edits.Wall[wall.Id] = new LineInput { Id = line.Id, Start = Shift(line.Start), End = Shift(line.End) };
        }
        foreach (DoorOpening opening in plan.DoorsOpenings.Where(d => hosts.Contains(d.HostWall)))
            edits.Door[opening.Id] = Shift(opening.Location);
    }

    private static bool Inside(Point2 p, Bounds2 b) =>
        p.X >= b.MinX - Epsilon && p.X <= b.MaxX + Epsilon && p.Y >= b.MinY - Epsilon && p.Y <= b.MaxY + Epsilon;
}
