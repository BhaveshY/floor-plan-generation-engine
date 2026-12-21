using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Exchange;

// The first two points run along the back of the item. The opposite edge
// includes the approach. Drawings and the on-screen check use this same frame.
internal sealed record FitTest(string Item, double WidthM, double DepthM, double ApproachM, List<Point2>? Reserved)
{
    public bool Fits => Reserved != null;

    internal static ReadOnlySpan<double> Positions(bool cornersFirst = false) => cornersFirst
        ? [0, 1, .5, .25, .75, .125, .875, .375, .625]
        : [.5, 0, 1, .25, .75, .125, .875, .375, .625];
}

internal sealed record Glass(string Opening, double AreaM2, double BearingDegrees);
internal sealed record RoomMeasure(string Id, string? Unit, string Use, double AreaM2, double UsableM2, double ShortM, double LongM,
    List<Point2> ClearRectangle, FitTest? Fit, List<Glass> Glazing, string? Shaft, double? ShaftGapM)
{
    public double GlassM2 => Math.Round(Glazing.Sum(g => g.AreaM2), 4);
    public double GlassRatio => UsableM2 <= 0 ? 0 : Math.Round(GlassM2 / UsableM2, 5);
    public bool Habitable => Use is "bedroom" or "living" or "living_sleeping" or "study" or "dining";
}
internal sealed record PrivacyIssue(string Room, string Reason);
internal sealed record WetPair(string First, string Second, double SharedM);
internal sealed record Measures(string VariantId, double GrossM2, double UsableM2, double Efficiency, double CirculationM2,
    double? AccessM, double? FamilyAccessM, double? LongestM, int Homes, int HomesMeasured,
    int FitChecks, int FitMisses, int PrivacyConflicts, int UnlitRooms, double? LeastGlazing, double SharedWetM,
    double? ShaftGapM, double PartitionM, int WallRuns, Dictionary<string, int> Mix);

internal sealed record FloorMeasures(Measures Summary, List<RoomMeasure> Rooms, List<HomeRoute> Routes,
    List<PrivacyIssue> Privacy, List<WetPair> WetWalls, double Rotation)
{
    internal static bool Wet(string kind) => kind is "bathroom" or "guest_wc" or "kitchen" or "laundry";
    internal static bool Family(string kind) => kind is "three_bed" or "four_bed" or "five_bed";
    private static double R(double n) => Math.Round(n, 5);
    private static double? Mean(IEnumerable<double> numbers) => numbers.Any() ? R(numbers.Average()) : null;

    internal static FloorMeasures Evaluate(BuildingModel model, IReadOnlyList<Axis2>? axes = null, double rotation = 0)
    {
        Dictionary<string, Axis2> hosts = model.Walls.ToDictionary(w => w.Id, w => w.Frame());
        STRtree<Polygon> material = new();
        foreach (ModelWall wall in model.Walls)
        {
            Polygon poly = wall.Material();
            material.Insert(poly.EnvelopeInternal, poly);
        }
        ILookup<string, ModelOpening> cuts = model.Openings.SelectMany(o => o.ConnectsSpaces.Select(s => (Id: s, Opening: o)))
            .ToLookup(pair => pair.Id, pair => pair.Opening);
        List<(string Id, Polygon Region)> shafts = model.Zones.Where(z => z.Kind == "shaft").Select(z => (z.Id, Geo.Poly(z.Boundary))).ToList();
        List<RoomMeasure> rooms = new();
        List<(string Id, Polygon Poly)> wet = new();
        List<WetPair> pairs = new();
        foreach (PlanSpace room in model.Spaces)
        {
            Polygon shape = Geo.Poly(room.Boundary);
            if (!shape.IsValid) throw new ExchangeException("Repair the room boundary of " + room.Id + ".");
            Shape clear = shape;
            foreach (Polygon strip in material.Query(shape.EnvelopeInternal))
                if (clear.EnvelopeInternal.Intersects(strip.EnvelopeInternal)) clear = Geo.Cut(clear, strip);
            Polygon? inside = Geo.Regions(clear).MaxBy(p => p.Area);
            if (inside == null) throw new ExchangeException("The walls use all of " + room.Id + ".");
            (double w, double d, List<Point2> outline) = ClearRectangle(inside);
            List<Glass> glass = new();
            List<Polygon> blocked = new();
            List<Polygon> windows = new();
            foreach (ModelOpening opening in cuts[room.Id])
            {
                Axis2 wall = hosts[opening.HostWall];
                double u = wall.Along(opening.Location), half = opening.Width / 2;
                if (opening.Kind == "window")
                {
                    windows.Add(wall.Strip(u - half, u + half, -.25, .25));
                    int sign = shape.Covers(Geo.Pt(wall.At(u, .02))) ? -1 : 1;
                    double azimuth = Math.Atan2(-sign * wall.Y, sign * wall.X) * 180 / Math.PI;
                    glass.Add(new Glass(opening.Id, R(opening.Width * opening.Height), R((azimuth - rotation % 360 + 720) % 360)));
                }
                else
                {
                    double reach = opening.Kind == "door" ? opening.Width : .75;
                    // Reserve the entire swing square as well as an approach on the pull/push side.
                    blocked.Add(wall.Strip(u - half - .04, u + half + .04, -Math.Max(.75, reach), Math.Max(.75, reach)));
                }
            }
            double? gap = null;
            string? shaft = null;
            if (Wet(room.Kind))
            {
                foreach ((string id, Polygon adjacent) in wet)
                {
                    if (!shape.EnvelopeInternal.Intersects(adjacent.EnvelopeInternal)) continue;
                    double shared = Geo.Clip(shape.Boundary, adjacent.Boundary).Length;
                    if (shared > .01) pairs.Add(new WetPair(id, room.Id, R(shared)));
                }
                wet.Add((room.Id, shape));
                foreach ((string id, Polygon region) in shafts)
                {
                    double distance = R(region.Distance(shape));
                    if (gap != null && distance >= gap) continue;
                    (gap, shaft) = (distance, id);
                }
            }
            rooms.Add(new RoomMeasure(room.Id, room.UnitId, room.Kind, R(shape.Area), R(clear.Area), R(w), R(d),
                outline, Fit(room.Kind, inside, blocked, windows), glass, shaft, gap));
        }
        List<PrivacyIssue> privacy = Access(model, cuts);
        List<HomeRoute> routes = WalkNetwork.Measure(model, axes);
        double usable = R(rooms.Sum(r => r.UsableM2)), gross = R(Geo.Slab(model.Slab).Area);
        double hall = model.Zones.Where(WalkNetwork.Common).Sum(s => s.Area) + rooms.Where(s => s.Use is "foyer" or "hall").Sum(s => s.UsableM2);
        HashSet<string> unitIds = model.Spaces.Select(s => s.UnitId ?? "").ToHashSet();
        Dictionary<string, int> mix = model.Zones.Where(z => unitIds.Contains(z.Id)).GroupBy(s => s.Kind).ToDictionary(g => g.Key, g => g.Count());
        int homes = mix.Values.Sum();
        bool complete = routes.Count == homes && homes > 0;
        List<RoomMeasure> habitable = rooms.Where(r => r.Habitable).ToList();
        List<ModelWall> partitions = model.Walls.Where(w => w.Kind is "room_partition" or "partition").ToList();
        Measures summary = new(model.VariantId, gross, usable, R(usable / gross), R(hall),
            complete ? Mean(routes.Select(r => r.DistanceM)) : null, complete ? Mean(routes.Where(r => Family(r.Type)).Select(r => r.DistanceM)) : null,
            complete ? R(routes.Max(r => r.DistanceM)) : null, homes, routes.Count, rooms.Count(r => r.Fit != null),
            rooms.Count(r => r.Fit?.Fits == false), privacy.Count, habitable.Count(r => r.GlassM2 == 0),
            habitable.Count == 0 ? null : habitable.Min(r => r.GlassRatio), R(pairs.Sum(p => p.SharedM)),
            Mean(rooms.Where(r => r.ShaftGapM != null).Select(r => r.ShaftGapM!.Value)),
            R(partitions.Sum(w => w.Frame().Length)), model.Walls.Count, mix);
        return new FloorMeasures(summary, rooms, routes, privacy, pairs, rotation);
    }

    // A witnessed, inscribed rectangle. For stepped or angled rooms it is a
    // conservative sample, never the outer bounding box presented as clear size.
    private static (double, double, List<Point2>) ClearRectangle(Polygon p)
    {
        List<Point2> outline = Geo.Outline(p);
        Envelope box = p.EnvelopeInternal;
        if (p.IsRectangle) return (Math.Min(box.Width, box.Height), Math.Max(box.Width, box.Height), outline);
        IPreparedGeometry clear = PreparedGeometryFactory.Prepare(p);
        List<Point2> best = new();
        double width = 0, depth = 0;
        foreach (Axis2 basis in Geo.Sides(outline).OrderByDescending(e => e.Length).DistinctBy(e => Math.Round((e.Angle + 360) % 90, 2)).Take(4))
        {
            double[] us = outline.Select(basis.Along).ToArray(), vs = outline.Select(basis.Offset).ToArray();
            double min = us.Min(), max = us.Max(), low = vs.Min(), high = vs.Max();
            foreach (Point2 anchor in new[] { basis.At((min + max) / 2, (low + high) / 2), Geo.P(p.InteriorPoint.Coordinate), Geo.P(p.Centroid.Coordinate) })
            {
                double x = basis.Along(anchor), y = basis.Offset(anchor);
                double a = Math.Min(x - min, max - x) - .00005, b = Math.Min(y - low, high - y) - .00005;
                if (a <= 0 || b <= 0 || 4 * a * b < width * depth) continue;
                foreach ((double f, double g) in new[] { (1.0, 1.0), (.9, 1.0), (1.0, .9), (.75, 1.0), (1.0, .75), (.5, 1.0), (1.0, .5) })
                {
                    if (4 * a * b * f * g <= width * depth) continue;
                    double lo = 0, hi = 1;
                    for (int i = 0; i < 13; i++)
                    {
                        double t = i == 0 ? 1 : (lo + hi) / 2;
                        if (4 * a * b * f * g * hi * hi <= width * depth) break;
                        Polygon sample = basis.Strip(x - a * t * f, x + a * t * f, y - b * t * g, y + b * t * g);
                        if (!clear.Covers(sample)) hi = t;
                        else
                        {
                            lo = t;
                            double w = 2 * a * t * f, d = 2 * b * t * g;
                            if (w * d > width * depth) (width, depth, best) = (Math.Min(w, d), Math.Max(w, d), Geo.Outline(sample));
                            if (t == 1) break;
                        }
                    }
                }
            }
        }
        return (width, depth, best);
    }

    internal static FitTest? Fit(string kind, Polygon p, List<Polygon> obstacles, List<Polygon>? windows = null)
    {
        (string item, double w, double d, double front) = kind switch
        {
            "bedroom" or "living_sleeping" => ("bed", 1.4, 2.0, .60),
            "living" => ("sofa", 1.9, .9, .65),
            "dining" => ("table", 1.6, .9, .75),
            "kitchen" => ("worktop", 2.4, .60, 1.0),
            "bathroom" => ("shower", .9, .9, .6),
            "study" => ("desk", 1.4, .75, .7),
            _ => ("", 0, 0, 0)
        };
        if (item == "") return null;
        IPreparedGeometry clear = PreparedGeometryFactory.Prepare(p);
        var positions = FitTest.Positions(kind is "bathroom" or "living_sleeping");
        Polygon? atWindow = null;
        foreach (Axis2 edge in Geo.Sides(Geo.Outline(p)).OrderByDescending(e => e.Length))
        {
            double extra = edge.Length - w - .002;
            if (extra < 0) continue;
            int sign = p.Covers(Geo.Pt(edge.At(edge.Length / 2, .001))) ? 1 : -1;
            foreach (double f in positions)
            {
                double start = .001 + f * extra, reach = d + front + .001;
                Polygon full = edge.Strip(start, start + w, sign * .001, sign * reach);
                if (!clear.Covers(full) || obstacles.Any(o => o.Intersects(full))) continue;
                // Prefer a solid wall for the back of a bed or sofa when possible.
                if (windows is { Count: > 0 } && item is "bed" or "sofa")
                {
                    LineString back = Geo.Line(edge.At(start, sign * .001), edge.At(start + w, sign * .001));
                    if (windows.Any(g => g.Intersects(back)))
                    {
                        atWindow ??= full;
                        continue;
                    }
                }
                return new FitTest(item, w, d, front, Geo.Outline(full));
            }
        }
        return new FitTest(item, w, d, front, atWindow == null ? null : Geo.Outline(atWindow));
    }

    private static List<PrivacyIssue> Access(BuildingModel model, ILookup<string, ModelOpening> cuts)
    {
        List<PrivacyIssue> issues = new();
        HashSet<string> shared = model.Zones.Where(WalkNetwork.Common).Select(s => s.Id).Append("outside").ToHashSet();
        foreach (IGrouping<string?, PlanSpace> home in model.Spaces.GroupBy(r => r.UnitId))
        {
            Dictionary<string, PlanSpace> rooms = home.ToDictionary(s => s.Id);
            HashSet<string> reached = new();
            Queue<PlanSpace> queue = new();
            foreach (PlanSpace entry in home.Where(r => cuts[r.Id].Any(o => o.Kind != "window" && o.ConnectsSpaces.Any(shared.Contains))))
            {
                if (entry.Kind is "bedroom" or "bathroom" or "guest_wc") issues.Add(new(entry.Id, "Entry opens into a private room"));
                if (reached.Add(entry.Id)) queue.Enqueue(entry);
            }
            if (queue.Count == 0) continue;
            while (queue.TryDequeue(out PlanSpace? room))
            {
                if (room.Kind is "bedroom" or "bathroom" or "guest_wc") continue;
                foreach (string id in cuts[room.Id].Where(o => o.Kind != "window").SelectMany(o => o.ConnectsSpaces))
                    if (rooms.TryGetValue(id, out PlanSpace? linked) && reached.Add(id)) queue.Enqueue(linked);
            }
            foreach (PlanSpace room in home.Where(r => !reached.Contains(r.Id) && r.Kind is not ("store" or "closet")))
                issues.Add(new(room.Id, "No route from the entrance that avoids private rooms"));
        }
        return issues;
    }
}
