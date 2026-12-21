using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal sealed partial class PolygonSolver
{
    private BuildingModel Assemble(List<HomePlan> homes)
    {
        List<PlanSpace> zones = _fixed.Concat(_walks).Concat(homes.Select(h => h.Bay)).ToList();
        List<PlanSpace> spaces = homes.SelectMany(h => h.Rooms).ToList();
        List<PlanSpace> all = _fixed.Concat(_walks).Concat(spaces).ToList();
        if (all.Count > 1024 || zones.Concat(spaces).Select(s => s.Id).Distinct().Count() != zones.Count + spaces.Count)
            throw new PlanProblem("floor.identity", "Keep each ID unique and use at most 1,024 rooms and common spaces per floor.");
        Shape coverage = Geo.Merge(all.Select(s => Geo.Poly(s.Boundary)));
        double tolerance = Math.Max(.001, _plate.Area * .000002);
        if (Math.Abs(all.Sum(s => s.Area) - _plate.Area) > tolerance || Geo.Cut(_plate, coverage).Area > tolerance ||
            Geo.Cut(coverage, _plate).Area > tolerance)
            throw new PlanProblem("floor.coverage", "Reconcile rooms, circulation, fixed elements and voids with the slab.");
        BuildingModel model = new(_brief.Id, _brief.Name, "variant-" + Number(_index + 1), "multi_unit", Slab, spaces, zones, Walls(all), new());
        Bounds2 box = Bounds2.FromPoints(Slab.Outer);
        foreach (double x in _brief.Grid?.X ?? new()) model.Grid.Add(new(new(x, box.MinY), new(x, box.MaxY)));
        foreach (double y in _brief.Grid?.Y ?? new()) model.Grid.Add(new(new(box.MinX, y), new(box.MaxX, y)));
        foreach (WalkSpec walk in _brief.Circulation.Count == 0 ? new[] { DefaultWalk() }.AsEnumerable() : _brief.Circulation)
            model.Routes.Add(new(walk.Kind, walk.Width, walk.Axis, walk.Outline));
        List<OpeningPlan> cuts = homes.SelectMany(h => h.Openings).ToList();
        foreach (PlanSpace core in _fixed.Where(WalkNetwork.Vertical))
        {
            FixedZone spec = _brief.Fixed.Find(z => z.Id == core.Id);
            (PlanSpace hall, Axis2 span) = _walks.SelectMany(h => Contact(h.Boundary, Geo.Sides(core.Boundary)).Select(s => (Hall: h, Edge: s)))
                .Where(e => e.Edge.Length >= _brief.DoorM + .24 && (spec.Entry == null || e.Edge.Contains(spec.Entry, _brief.DoorM / 2)))
                .OrderByDescending(e => e.Edge.Length).FirstOrDefault();
            if (hall == null) throw new PlanProblem("floor.core", "Share a usable door edge between this core and circulation.", core.Id);
            cuts.Add(new("door-" + core.Id, "door", hall.Id, core.Id, span, _brief.DoorM, spec.Entry));
        }
        int number = 0;
        foreach (Point2 p in _brief.Entrances)
        {
            (PlanSpace hall, Axis2 span) = _walks.Concat(_fixed.Where(z => z.Kind is "core" or "stair"))
                .SelectMany(h => Contact(h.Boundary, Geo.Sides(Slab.Outer)).Select(s => (Hall: h, Edge: s)))
                .FirstOrDefault(e => e.Edge.Contains(p, _brief.DoorM / 2 + OpeningPlan.ReturnM));
            if (hall == null) throw new PlanProblem("floor.entry", "Place the entrance on a shared hall or stair and an exterior edge.", "entrances");
            cuts.Add(new("entry-" + Number(++number), "door", "outside", hall.Id, span, _brief.DoorM, p));
        }
        if (cuts.Select(c => c.Id).Distinct().Count() != cuts.Count || cuts.Count > 2048)
            throw new PlanProblem("floor.openings", "Use unique door and window IDs and at most 2,048 openings.");
        if (_brief.OpeningLocations != null)
        {
            foreach ((string id, Point2 point) in _brief.OpeningLocations)
            {
                int i = cuts.FindIndex(c => c.Id == id);
                if (i < 0 || !cuts[i].Edge.Contains(point, cuts[i].Width / 2 + OpeningPlan.ReturnM, .00015))
                    throw new PlanProblem("floor.opening", "Place this opening on its original edge with enough return at both ends.", id);
                cuts[i] = cuts[i] with { Pin = point };
            }
        }
        AddOpenings(model, all, cuts);
        // Fitted homes place pinned openings first. Keep exchange order independent of the solving order.
        model.Openings.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        if (_fixed.Any(WalkNetwork.Vertical))
        {
            List<HomeRoute> routes = WalkNetwork.Measure(model, Axes);
            if (routes.Count != homes.Count)
            {
                string missing = homes.Find(h => routes.All(r => r.Unit != h.Bay.Id))?.Bay.Id;
                throw new PlanProblem("floor.route", "Connect every home to a stair, core or lift along the common routes.", missing);
            }
            if (_brief.MaximumWalkM is double distance && routes.Any(r => r.DistanceM > distance))
            {
                HomeRoute far = routes.MaxBy(r => r.DistanceM);
                throw new PlanProblem("floor.walk", $"The longest centreline walk is {far.DistanceM:0.##} m. Limit {distance} m.", far.Unit);
            }
        }
        else if (_brief.Entrances.Count == 0 || _brief.MaximumWalkM != null)
            throw new PlanProblem("floor.exit", "Provide a core, stair, lift or ground-floor entrance. A walk limit requires a core door.");
        return model;
    }

    private sealed record Side(PlanSpace Space, Axis2 Axis);
    private sealed record Run(string Kind, Axis2 Axis, double Thickness);
    private static Envelope Box(Axis2 e)
    {
        Envelope box = new(Geo.C(e.A), Geo.C(e.B));
        box.ExpandBy(.0001);
        return box;
    }
    private static Axis2 Positive(Axis2 edge) =>
        edge.X < -.00001 || Math.Abs(edge.X) <= .00001 && edge.Y < 0 ? new(edge.B, edge.A) : edge;

    // Node both sides of each T junction. Common circulation pieces have no
    // intervening wall. Opposing room edges contribute a single assembly.
    private List<ModelWall> Walls(List<PlanSpace> cells)
    {
        List<Side> sides = cells.SelectMany(s => Geo.Sides(s.Boundary).Select(e => new Side(s, e))).ToList();
        STRtree<Side> index = new();
        foreach (Side s in sides) index.Insert(Box(s.Axis), s);
        List<Run> runs = new();
        foreach (Side s in sides)
        {
            Axis2 edge = s.Axis;
            List<Side> touching = index.Query(Box(edge)).Where(o => o.Space.Id != s.Space.Id && edge.Shared(o.Axis, .00015).HasValue).ToList();
            double[] corners = touching.SelectMany(o => new[] { edge.Along(o.Axis.A), edge.Along(o.Axis.B) })
                .Where(t => t > .0001 && t < edge.Length - .0001).Append(0).Append(edge.Length).Order().ToArray();
            for (int i = 1; i < corners.Length; i++)
            {
                double lo = corners[i - 1], hi = corners[i];
                if (hi - lo < .0001) continue;
                Point2 mid = edge.At((lo + hi) / 2);
                PlanSpace from = s.Space, to = touching.FirstOrDefault(o => o.Axis.Contains(mid, 0, .00015))?.Space;
                if (to == null && !_faces.Any(f => f.Contains(mid, 0, .00015)))
                    throw new PlanProblem("floor.seam", "Check for an unmatched room edge.", from.Id);
                if (to != null && (string.CompareOrdinal(from.Id, to.Id) > 0 || WalkNetwork.Common(from) && WalkNetwork.Common(to))) continue;
                bool inside = from.UnitId != null && from.UnitId == to?.UnitId;
                bool guard = to == null && from.Kind == "gallery" && !_brief.Entrances.Any(p => edge.Contains(p));
                string kind = guard ? "balcony_guard" : to == null ? "exterior" : inside ? "room_partition" :
                    from.UnitId == null || to.UnitId == null ? "common" : "unit_demising";
                double thickness = guard ? .08 : to == null ? _brief.ExteriorM : inside ? _brief.PartitionM : _brief.PartyM;
                Axis2 axis = Positive(new(edge.At(lo), edge.At(hi)));
                runs.Add(new(kind, axis, thickness));
            }
        }

        // Join only collinear, end-to-end runs of a common assembly. A thicker
        // crossing wall takes precedence and breaks the thinner one at its faces.
        List<Run> joined = new();
        foreach (Run run in runs)
        {
            Axis2 span = run.Axis;
            for (int i = joined.Count - 1; i >= 0; i--)
            {
                Run candidate = joined[i];
                if (candidate.Kind != run.Kind) continue;
                Axis2 previous = candidate.Axis;
                if (previous.B.DistanceTo(span.A) < .0001 && Math.Abs(previous.Offset(span.B)) < .0002)
                    span = new(previous.A, span.B);
                else if (span.B.DistanceTo(previous.A) < .0001 && Math.Abs(span.Offset(previous.B)) < .0002)
                    span = new(span.A, previous.B);
                else continue;
                joined.RemoveAt(i);
            }
            joined.Add(run with { Axis = span });
        }
        bool Wins(Run a, Run b) => (a.Thickness, -Math.Abs(a.Axis.Angle), a.Axis.Angle)
            .CompareTo((b.Thickness, -Math.Abs(b.Axis.Angle), b.Axis.Angle)) > 0;
        STRtree<Run> tree = new();
        foreach (Run r in joined) tree.Insert(Box(r.Axis), r);
        List<ModelWall> walls = new();
        Dictionary<string, int> occurrences = new();
        foreach (Run run in joined)
        {
            Axis2 axis = run.Axis;
            List<Run> touching = tree.Query(Box(axis)).Where(r => r != run).ToList();
            double Cross(Run r) => r.Axis.X * axis.Y - r.Axis.Y * axis.X;
            List<Run> neighbours = touching.Where(r => Math.Abs(Cross(r)) > .0001).ToList();
            List<double> splits = new() { 0, axis.Length };
            foreach (Run other in neighbours.Where(r => Wins(r, run)))
            {
                double start = axis.Offset(other.Axis.A), end = axis.Offset(other.Axis.B);
                if (start * end >= -.000001) continue;
                double u = axis.Along(other.Axis.At(other.Axis.Length * start / (start - end)));
                if (u > .0001 && u < axis.Length - .0001) splits.Add(u);
            }
            (double Extension, double Skew) Limit(Point2 end, double span, int sign)
            {
                List<Run> at = neighbours.Where(r => r.Axis.Contains(end, 0, .00015)).OrderByDescending(r => r.Thickness).ToList();
                if (at.Count == 0) return (0, 0);
                Run support = at[0];
                double cross = Cross(support), dot = support.Axis.X * axis.X + support.Axis.Y * axis.Y;
                bool continues = touching.Any(r => Math.Abs(Cross(r)) < .0001 && r.Axis.Contains(end, 0, .00015));
                bool through = support.Axis.Contains(end, .0002, .00015) || at.Any(r => r != support &&
                    Math.Abs(support.Axis.X * r.Axis.Y - support.Axis.Y * r.Axis.X) < .0001);
                if (continues && (!through || Wins(run, support) && !support.Axis.Contains(end, .0002, .00015))) return (0, 0);
                double half = Math.Min(span * .4, support.Thickness / 2 / Math.Max(.35, Math.Abs(cross)));
                double slope = Math.Abs(dot) < .00001 ? 0 : -dot / cross;
                if (through) return (-half, slope);
                if (slope == 0) return (Wins(run, support) ? half : -half, 0);
                // Both walls stop along the line through their two offset-face intersections.
                int facing = support.Axis.A.DistanceTo(end) < .0002 ? 1 : -1;
                return (0, (-sign * facing * support.Thickness / run.Thickness - dot) / cross);
            }
            splits.Sort();
            for (int i = 1; i < splits.Count; i++)
            {
                double length = splits[i] - splits[i - 1];
                if (length < .0001) continue;
                Point2 a = axis.At(splits[i - 1]), b = axis.At(splits[i]);
                Axis2 segment = new(a, b);
                string[] adjacent = index.Query(Box(segment)).Where(side => segment.Shared(side.Axis, .00015).HasValue)
                    .Select(side => side.Space.Id).Distinct().Order(StringComparer.Ordinal).ToArray();
                // Keep partition identities tied to the rooms they separate when
                // the wall moves. Exterior and core walls keep the shell's IDs.
                string key = run.Kind == "room_partition" && adjacent.Length > 1 ? string.Join("/", adjacent) :
                    FormattableString.Invariant($"{run.Kind}/{a.X:F5}/{a.Y:F5}/{b.X:F5}/{b.Y:F5}");
                int occurrence = occurrences[key] = occurrences.GetValueOrDefault(key) + 1;
                string id = "wall-" + Locked.Hash(key + "/" + Number(occurrence))[..16];
                (double start, double startSkew) = Limit(a, length, 1);
                (double end, double endSkew) = Limit(b, length, -1);
                walls.Add(new ModelWall(id, run.Kind, a, b, run.Thickness, run.Kind == "balcony_guard" ? 1.1 : 2.7, new[] { id })
                {
                    StartExtension = start, EndExtension = end, StartSkew = startSkew, EndSkew = endSkew
                });
            }
        }
        if (walls.Count > 4096 || walls.Select(w => w.Id).Distinct().Count() != walls.Count)
            throw new PlanProblem("floor.walls", "Check wall identities and split floors over 4,096 wall runs.");
        return walls.OrderBy(w => w.Id, StringComparer.Ordinal).ToList();
    }

    private static void AddOpenings(BuildingModel model, List<PlanSpace> cells, List<OpeningPlan> pending)
    {
        Dictionary<string, Polygon> shapes = cells.ToDictionary(c => c.Id, c => Geo.Poly(c.Boundary));
        List<Polygon> sweeps = new();
        foreach (OpeningPlan cut in pending.OrderByDescending(c => c.Pin != null).ThenBy(c => c.Kind == "window"))
        {
            bool placed = false;
            foreach (double f in cut.Pin == null ? new[] { .5, .25, .75, .05, .95 } : new[] { .5 })
            {
                double half = cut.Width / 2;
                Point2 point = cut.Pin ?? cut.Edge.At(half + .145 + Math.Max(0, cut.Edge.Length - cut.Width - .29) * f);
                ModelWall host = model.Walls.Find(w => w.Frame().Contains(point, half, .00015) &&
                    w.Frame().Along(point) + w.StartExtension - Math.Abs(w.StartSkew) * w.Thickness / 2 >= half + .005 &&
                    w.Frame().Length + w.EndExtension - w.Frame().Along(point) - Math.Abs(w.EndSkew) * w.Thickness / 2 >= half + .005);
                if (host == null || !cut.Edge.Contains(point, half, .00015)) continue;
                Axis2 axis = host.Frame();
                double u = axis.Along(point);
                if (model.Openings.Any(o => o.HostWall == host.Id && o.Location.DistanceTo(point) < (o.Width + cut.Width) / 2 + .08)) continue;
                bool window = cut.Kind == "window";
                int swing = 0;
                if (cut.Kind == "door")
                {
                    int preferred = shapes[cut.To].Covers(Geo.Pt(axis.At(u, .02))) ? 1 : -1;
                    foreach (int side in new[] { preferred, -preferred })
                    {
                        if (side != preferred && (cut.From == "outside" || cells.Any(c => c.Id == cut.From && WalkNetwork.Common(c)))) continue;
                        Polygon sweep = axis.Strip(u - half + .001, u + half - .001, side < 0 ? -cut.Width : .001, side < 0 ? -.001 : cut.Width);
                        if (!shapes[side == preferred ? cut.To : cut.From].Covers(sweep) || sweeps.Any(p => p.Intersects(sweep))) continue;
                        sweeps.Add(sweep);
                        swing = side;
                        break;
                    }
                    if (swing == 0) continue;
                }
                model.Openings.Add(new ModelOpening(cut.Id, cut.Kind, host.Id, axis.At(u), cut.Width, window ? 1.3 : 2.08,
                    window ? .95 : 0, swing, new[] { cut.From, cut.To }));
                placed = true;
                break;
            }
            if (!placed) throw new PlanProblem("floor.opening", "Cannot place an unobstructed opening. Check its width, host and door approach.", cut.Id);
        }
    }
}
