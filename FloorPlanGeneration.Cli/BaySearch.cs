using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal sealed record HomePlan(PlanSpace Bay, List<PlanSpace> Rooms, List<OpeningPlan> Openings);
internal sealed record OpeningPlan(string Id, string Kind, string From, string To, Axis2 Edge, double Width, Point2 Pin = null)
{
    internal const double ReturnM = .07;
}

internal sealed partial class PolygonSolver
{
    private sealed record Choice(Polygon Region, List<Polygon> Remaining, string Kind, double Penalty);
    private sealed record Cut(Axis2 Basis, double Offset, bool Grid);

    private int _budget;
    private int _index;
    private PlanProblem _reason;
    private readonly HashSet<string> _failed = new();
    private readonly Dictionary<string, HomePlan> _tested = new();
    private readonly HashSet<string> _tried = new();

    internal BuildingModel Solve(int index)
    {
        _index = index;
        _reason = null;
        _budget = 4000;
        _failed.Clear();
        _tested.Clear();
        _tried.Clear();
        List<HomePlan> homes = new();
        foreach (PlanSpace bay in _bays)
        {
            BaySpec spec = _brief.Bays.First(b => b.Id == bay.Id);
            homes.Add(PlanHome(bay, spec));
        }
        List<Polygon> regions = Geo.Regions(_remaining).Where(p => p.Area > .0005).ToList();
        if (!Place(regions, new(_counts), homes))
        {
            if (_budget <= 0) throw new PlanProblem("floor.search", "Search limit reached. Assign one or more tricky bays before trying the rest.", "bays");
            throw _reason ?? new PlanProblem("floor.frontage", "Check the mix, hall frontage, external wall lengths and area bands.", "mix");
        }
        return Assemble(homes);
    }

    private static int Beds(string kind) => kind switch { "one_bed" => 1, "two_bed" => 2, "three_bed" => 3, "four_bed" => 4, _ => 0 };
    private static string Key(Polygon p) => Locked.Boundary(Clean(p));

    private static List<Axis2> Contact(IReadOnlyList<Point2> ring, IEnumerable<Axis2> edges)
    {
        List<Axis2> result = new();
        foreach (Axis2 side in Geo.Sides(ring))
        foreach (Axis2 edge in edges)
            if (side.Shared(edge) is Axis2 span) result.Add(span);
        return result;
    }

    private List<Axis2> Light(List<Point2> ring)
    {
        List<Axis2> light = Contact(ring, _faces);
        foreach (BlindEdge edge in _brief.BlindEdges)
        {
            List<Axis2> remain = new();
            foreach (Axis2 span in light)
            {
                if (span.Shared(new(edge.Start, edge.End)) is not Axis2 covered) remain.Add(span);
                else
                {
                    if (span.A.DistanceTo(covered.A) > Geo.Eps) remain.Add(new(span.A, covered.A));
                    if (span.B.DistanceTo(covered.B) > Geo.Eps) remain.Add(new(covered.B, span.B));
                }
            }
            light = remain;
        }
        return light;
    }

    private bool Accessible(Polygon p)
    {
        List<Point2> ring = Clean(p);
        return Contact(ring, _fronts).Any(e => e.Length >= _brief.DoorM + .24) && Light(ring).Any(e => e.Length > 1.1);
    }

    private bool Place(List<Polygon> regions, Dictionary<string, int> counts, List<HomePlan> result)
    {
        if (--_budget <= 0) return false;
        int n = counts.Values.Sum();
        if (n == 0) return regions.Count == 0;
        if (regions.Count == 0 || regions.Count > n) return false;
        List<string> types = counts.Where(k => k.Value > 0).Select(k => k.Key).Order(StringComparer.Ordinal).ToList();
        double min = types.Min(t => _brief.Band(t).Min), max = types.Max(t => _brief.Band(t).Max);
        double total = regions.Sum(p => p.Area);
        if (regions.Any(p => p.Area < min - .001) || total < types.Sum(t => counts[t] * _brief.Band(t).Min) - .001 ||
            total > types.Sum(t => counts[t] * _brief.Band(t).Max) + .001) return false;
        Polygon part = regions.OrderBy(p => p.Area).ThenBy(p => p.EnvelopeInternal.MinX).ThenBy(p => p.EnvelopeInternal.MinY).First();
        if (!Accessible(part)) return false;
        string state = string.Join(";", counts.Values) + ":" + string.Join(";", regions.Select(Key).Order(StringComparer.Ordinal));
        if (!_failed.Add(state)) return false;
        List<Polygon> rest = regions.Where(p => !ReferenceEquals(p, part)).ToList();
        List<Choice> choices = new();
        double Mean(string t) => (_brief.Band(t).Min + _brief.Band(t).Max) / 2;
        double scale = total / types.Sum(t => counts[t] * Mean(t));
        HashSet<string> seen = new();
        void Offer(Polygon bay, List<Polygon> others, double penalty)
        {
            if (bay.NumInteriorRings > 0 || bay.Area < min - .001 || bay.Area > max + .001 || others.Count > n - 1 ||
                others.Any(p => p.Area < min - .001) || !seen.Add(Key(bay)) || !Accessible(bay)) return;
            foreach (string t in types)
            {
                AreaBand band = _brief.Band(t);
                if (bay.Area < band.Min - .001 || bay.Area > band.Max + .001) continue;
                double target = Mean(t) * scale;
                double score = Math.Abs(bay.Area / target - 1) + penalty;
                choices.Add(new Choice(bay, others, t, score));
            }
        }
        Offer(part, rest, 0);
        if (n > regions.Count && part.Area >= 2 * min - .001)
        {
            foreach (Cut cut in Cuts(part, types.Select(t => Mean(t) * scale)))
            {
                if (--_budget <= 0) break;
                Axis2 basis = cut.Basis;
                Envelope box = part.EnvelopeInternal;
                double reach = (box.Width + box.Height) * 2 + 5;
                Polygon plane = basis.Strip(-reach, cut.Offset, -reach, reach);
                List<Polygon> a = Geo.Regions(Geo.Clip(part, plane)).Where(p => p.Area > .0001).ToList();
                List<Polygon> b = Geo.Regions(Geo.Cut(part, plane)).Where(p => p.Area > .0001).ToList();
                if (a.Count == 0 || b.Count == 0) continue;
                List<Polygon> pieces = a.Concat(b).ToList();
                if (pieces.Count + rest.Count > n || pieces.Any(p => p.Area < min - .001 || !Accessible(p))) continue;
                foreach (Polygon candidate in pieces)
                {
                    List<Polygon> remaining = rest.Concat(pieces.Where(p => !ReferenceEquals(p, candidate))).ToList();
                    Offer(candidate, remaining, cut.Grid ? -.05 : 0);
                }
            }
        }
        choices = choices.OrderBy(c => c.Penalty).ToList();
        if (choices.Count > 1)
        {
            int k = Math.Abs((int)(((long)_brief.Seed + _index * 17L + result.Count * 5L) % Math.Min(4, choices.Count)));
            if (_index != 0) (choices[k], choices[0]) = (choices[0], choices[k]);
        }
        foreach (Choice candidate in choices)
        {
            if (_budget <= 0) return false;
            int number = result.Count + 1;
            while (result.Any(h => h.Bay.Id == "unit-" + Number(number))) number++;
            string id = "unit-" + Number(number);
            string key = id + "/" + candidate.Kind + "/" + Key(candidate.Region);
            if (!_tested.TryGetValue(key, out HomePlan home))
            {
                if (!_tried.Add(key)) continue;
                try
                {
                    home = PlanHome(Space(id, candidate.Kind, candidate.Region), null);
                    _tested.Add(key, home);
                }
                catch (PlanProblem problem)
                {
                    _reason ??= problem;
                    continue;
                }
            }
            result.Add(home);
            counts[candidate.Kind]--;
            if (Place(candidate.Remaining, counts, result)) return true;
            counts[candidate.Kind]++;
            result.RemoveAt(result.Count - 1);
        }
        return false;
    }

    private IEnumerable<Cut> Cuts(Polygon part, IEnumerable<double> targets)
    {
        List<Point2> ring = Clean(part);
        List<Axis2> fronts = Contact(ring, _fronts);
        Point2 origin = new(part.EnvelopeInternal.MinX, part.EnvelopeInternal.MinY);
        IEnumerable<Axis2> basis = fronts.OrderByDescending(e => e.Length).Concat(Geo.Sides(ring).OrderByDescending(e => e.Length))
            .Concat(new[] { new Axis2(origin, new(origin.X + 1, origin.Y)), new Axis2(origin, new(origin.X, origin.Y + 1)) });
        HashSet<double> angles = new();
        foreach (Axis2 source in basis)
        {
            if (angles.Count >= 6) break;
            double angle = Math.Round((source.Angle + 360) % 180, 4) % 180;
            if (!angles.Add(angle)) continue;
            Axis2 axis = new(source.A, source.At(1));
            double lo = ring.Min(axis.Along), hi = ring.Max(axis.Along), span = hi - lo;
            if (span < 3) continue;
            List<double> at = ring.Select(axis.Along).Concat(fronts.SelectMany(e => new[] { axis.Along(e.A), axis.Along(e.B) })).ToList();
            foreach (double area in targets)
            {
                double offset = span * area / part.Area;
                at.Add(lo + offset);
                at.Add(hi - offset);
            }
            int approximate = Math.Clamp((int)Math.Round(part.Area / targets.Average()), 2, 256);
            at.Add(lo + span / approximate);
            at.Add(hi - span / approximate);
            at.Add((lo + hi) / 2);
            GridSpec grid = _brief.Grid;
            List<double> marks = new();
            if (grid != null && (angle == 0 || angle == 90))
            {
                double start = angle == 0 ? axis.A.X : axis.A.Y, sign = angle == 0 ? axis.X : axis.Y;
                foreach (double line in (angle == 0 ? grid.X : grid.Y) ?? new List<double>())
                    marks.Add((line - start) * sign);
                if (grid.Module > 0)
                    foreach (double t in at)
                        marks.Add((Math.Round((start + sign * t) / grid.Module) * grid.Module - start) * sign);
            }
            foreach (double g in marks.DistinctBy(v => Math.Round(v, 5)).Where(t => t > lo + .8 && t < hi - .8).Take(20))
                yield return new(axis, g, true);
            if (grid?.Required == true) continue;
            foreach (double t in at.DistinctBy(v => Math.Round(v, 5)).Where(t => t > lo + .8 && t < hi - .8).Take(24))
                if (marks.All(g => Math.Abs(g - t) > Geo.Eps)) yield return new(axis, t, false);
        }
    }
}
