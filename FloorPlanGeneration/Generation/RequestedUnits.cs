using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Generation
{
    internal sealed partial class CandidateGenerator
    {
        private bool AtCapacity(LayoutVariant variant)
        {
            if (variant.Units.Count < 512) return false;
            if (variant.Status != "failed")
                variant.Diagnostics.Add(Diagnostic.Error("generation.floor_capacity", "Split this floor into wings of up to 512 units."));
            variant.Status = "failed";
            return true;
        }

        // The unit generator only emits apartment walls. Complete the end
        // walls of the corridor and the enclosing walls of reserved cores.
        private void AddCommonWalls(LayoutVariant plan)
        {
            CorridorLayout hall = plan.Corridors.Single();
            List<PlanEdge> hallEdges = PlanEdge.Ring(hall.Polygon).ToList();
            List<FixedElementInput> cores = _input.Source.FixedElements.Where(c =>
                c.BlocksGeneration && c.Type is "core" or "stair" or "lift" or "shaft").ToList();
            List<PlanEdge> existing = PlanEdge.Union(plan.Walls.Select(w => new PlanEdge(w.Centerline.Start, w.Centerline.End))).ToList();
            int number = 0;
            foreach (PlanEdge edge in PlanEdge.Union(hallEdges.Concat(cores.SelectMany(c => PlanEdge.Ring(c.Polygon)))))
            {
                void AddSpan(double lo, double hi)
                {
                    if (hi - lo < 0.00001) return;
                    string id = "wall-common-" + (++number).ToString("00", CultureInfo.InvariantCulture);
                    plan.Walls.Add(new WallLayout
                    {
                        Id = id, LayerType = "common", Thickness = 0.18,
                        Centerline = new LineInput { Id = id, Start = edge.At(lo), End = edge.At(hi) }
                    });
                }
                double cursor = edge.Lo;
                foreach (PlanEdge wall in existing)
                {
                    if (edge.Shared(wall) is not PlanEdge covered) continue;
                    AddSpan(cursor, covered.Lo);
                    cursor = covered.Hi;
                }
                AddSpan(cursor, edge.Hi);
            }

            double width = _input.Source.Rules.DoorWidth;
            bool Fits(PlanEdge edge, Point2 point) => edge.Covers(point, width + 0.2, 0.00001);
            bool Connect(Point2 p, string other)
            {
                WallLayout host = plan.Walls.Find(w => w.LayerType == "common" && Fits(new PlanEdge(w.Centerline.Start, w.Centerline.End), p));
                if (host == null || !hallEdges.Any(e => Fits(e, p))) return false;
                string id = "door-common-" + (++number).ToString("00", CultureInfo.InvariantCulture);
                plan.DoorsOpenings.Add(new DoorOpening
                {
                    Id = id, HostWall = host.Id, Width = width, Location = p.Clone(), ConnectsSpaces = new List<string> { hall.Id, other }
                });
                return true;
            }
            void BadAccess(string field)
            {
                plan.Status = "failed";
                plan.Diagnostics.Add(Diagnostic.Error("generation.access_position",
                    "Place each entry on the shared corridor boundary with enough width for the door.", field));
            }
            foreach (Point2 p in _input.Source.Access.VerticalCoreAccess)
            {
                FixedElementInput core = cores.Find(c => c.Type != "shaft" && PlanEdge.Ring(c.Polygon).Any(e => Fits(e, p)));
                if (core == null || !Connect(p, core.Id)) BadAccess("access.verticalCoreAccess");
            }
            foreach (Point2 p in _input.Source.Access.EntryPoints)
            {
                if (!PlanEdge.Ring(_input.Source.Floorplate.Outer).Any(e => Fits(e, p)) || !Connect(p, "outside"))
                    BadAccess("access.entryPoints");
            }
        }

        // A core splits the façade into independent runs. Decide the counts
        // for every run before placing any walls. A greedy walk can consume
        // the only run wide enough for a later unit, or drop the last bays.
        private sealed class Run
        {
            public string Side;
            public double Start, End, Near, Far;
            public double[] Min, Max;
            public int[] Counts;
            public double Span => End - Start;
            public double Depth => Far - Near;
        }

        private void PlaceRequestedUnits(LayoutVariant plan, CorridorStrategy corridor, List<Polygon2> placed, SeededRandom random)
        {
            UnitTypeTarget[] types = _mixPlanner.Targets.Where(t => t.TargetCount > 0).ToArray();
            int[] remaining = types.Select(t => t.TargetCount).ToArray();
            bool horizontal = corridor.Orientation == CorridorOrientation.Horizontal;
            Bounds2 box = _input.Floorplate.Bounds();
            List<Run> runs = new List<Run>();
            void Collect(string side, double near, double far)
            {
                if (far - near < 0.001) return;
                IEnumerable<Interval1D> spans = horizontal ? HorizontalUsableIntervals(near, far) : VerticalUsableIntervals(near, far);
                foreach (Interval1D interval in spans)
                {
                    Run r = new Run
                    {
                        Side = side, Near = near, Far = far,
                        Start = Math.Max(interval.Start, horizontal ? corridor.MinX : corridor.MinY),
                        End = Math.Min(interval.End, horizontal ? corridor.MaxX : corridor.MaxY)
                    };
                    if (r.Span <= 0.001) continue;
                    r.Min = types.Select(t => Math.Max(Math.Max(t.MinFacadeWidth, _roomGenerator.MinimumBayWidth(t.Type, r.Depth)),
                        Math.Max(t.MinArea, _input.Source.Rules.MinUnitArea) / r.Depth)).ToArray();
                    r.Max = types.Select(t => t.MaxArea / r.Depth).ToArray();
                    runs.Add(r);
                }
            }
            if (horizontal)
            {
                Collect("south", box.MinY, corridor.MinY);
                Collect("north", corridor.MaxY, box.MaxY);
            }
            else
            {
                Collect("west", box.MinX, corridor.MinX);
                Collect("east", corridor.MaxX, box.MaxX);
            }
            runs = runs.OrderBy(r => r.Span).ToList();
            int budget = 200000;
            bool known = types.All(t => RoomTemplateGenerator.Bedrooms(t.Type) >= 0);
            double available = runs.Sum(r => r.Span * r.Depth);
            double minimum = types.Sum(t => t.TargetCount * Math.Max(t.MinArea, _input.Source.Rules.MinUnitArea));
            double maximum = types.Sum(t => t.TargetCount * t.MaxArea);
            if (known && runs.Count > 0 && (minimum > available + .00001 || maximum < available - .00001))
            {
                string message = FormattableString.Invariant(
                    $"Apartment bays have {available:0.##} m². The requested counts allow {minimum:0.##}–{maximum:0.##} m² in total.");
                plan.Diagnostics.Add(Diagnostic.Error("generation.unit_distribution", message, "program.targetUnitTypes"));
                return;
            }
            if (!known || types.Select(t => t.Type).Distinct().Count() != types.Length ||
                remaining.Sum(n => (long)n) > 512 || runs.Count == 0 ||
                runs.Count > remaining.Sum() || !Allocate(runs, 0, remaining, ref budget))
            {
                string message = !known ? "Use studio, one_bed, two_bed, three_bed or four_bed for building floors." :
                    budget <= 0 ? "Search limit reached. Try solving smaller wings or assigning the unit mix separately for each wing." :
                    "Cannot fill the available bays with the requested counts and area limits. Check core positions, floor depth and mix.";
                plan.Diagnostics.Add(Diagnostic.Error("generation.unit_distribution", message, "program.targetUnitTypes"));
                return;
            }

            foreach (Run run in runs)
            {
                int[] order = Enumerable.Range(0, types.Length).SelectMany(i => Enumerable.Repeat(i, run.Counts[i]))
                    .OrderBy(i => random.NextDouble()).ToArray();
                double lo = order.Sum(i => run.Min[i]), hi = order.Sum(i => run.Max[i]);
                double fraction = (run.Span - lo) / Math.Max(0.000001, hi - lo);
                double cursor = run.Start;
                for (int j = 0; j < order.Length; j++)
                {
                    int i = order[j];
                    double end = j == order.Length - 1 ? run.End : cursor + run.Min[i] + (run.Max[i] - run.Min[i]) * fraction;
                    string id = "unit-" + run.Side + "-" + (plan.Units.Count + 1).ToString("00", CultureInfo.InvariantCulture);
                    Polygon2 region = horizontal ? Polygon2.Rectangle(id, cursor, run.Near, end, run.Far) :
                        Polygon2.Rectangle(id, run.Near, cursor, run.Far, end);
                    if (!TryAddUnit(plan, region, types[i].Type, placed, corridor))
                    {
                        plan.Diagnostics.Add(Diagnostic.Error("generation.unit_bay_rejected", "A requested bay conflicts with the plate.", id));
                        return;
                    }
                    cursor = end;
                }
            }
        }

        // Bounded integer search over the requested apartment types. Test the
        // most proportionate distribution first. The last run is determined.
        private static bool Allocate(List<Run> runs, int index, int[] remaining, ref int budget)
        {
            Run run = runs[index];
            if (budget <= 0 || remaining.Sum() < runs.Count - index) return false;
            if (index == runs.Count - 1)
            {
                run.Counts = (int[])remaining.Clone();
                double lo = 0, hi = 0;
                for (int i = 0; i < remaining.Length; i++)
                {
                    if (remaining[i] > 0 && run.Min[i] > run.Max[i] + 1e-7) return false;
                    lo += remaining[i] * run.Min[i];
                    hi += remaining[i] * run.Max[i];
                }
                return lo <= run.Span + 1e-7 && hi >= run.Span - 1e-7;
            }
            int[] trial = new int[remaining.Length];
            double share = run.Span * run.Depth / runs.Skip(index).Sum(r => r.Span * r.Depth);
            // Try counts closest to the fraction of unfilled area first.
            int work = budget;
            bool TryType(int i, double lo, double hi)
            {
                if (--work < 0 || lo > run.Span + 1e-7) return false;
                if (i == trial.Length)
                {
                    if (hi < run.Span - 1e-7) return false;
                    for (int k = 0; k < trial.Length; k++) remaining[k] -= trial[k];
                    if (Allocate(runs, index + 1, remaining, ref work)) return true;
                    for (int k = 0; k < trial.Length; k++) remaining[k] += trial[k];
                    return false;
                }
                int max = run.Min[i] > run.Max[i] + 1e-7 ? 0 : remaining[i];
                foreach (int n in Enumerable.Range(0, max + 1).OrderBy(n => Math.Abs(n - remaining[i] * share)))
                {
                    trial[i] = n;
                    if (TryType(i + 1, lo + n * run.Min[i], hi + n * run.Max[i])) return true;
                    if (work <= 0) break;
                }
                return false;
            }
            bool fit = TryType(0, 0, 0);
            budget = work;
            if (fit) run.Counts = trial;
            return fit;
        }
    }
}
