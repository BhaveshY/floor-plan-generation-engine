using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Generation
{
    // Openings are derived from actual exterior contact. A bounding box can
    // both miss a courtyard and mistake a partition for an exterior wall.
    internal static class FacadeGlazing
    {
        public static List<PlanEdge> DaylightEdges(CleanedInput input)
        {
            List<PlanEdge> shell = PlanEdge.Union(PlanEdge.Ring(GeometryCleaner.ToPolygonInput(input.Floorplate))
                .Concat(input.Holes.SelectMany(h => PlanEdge.Ring(GeometryCleaner.ToPolygonInput(h))))).ToList();
            FacadeInput facade = input.Source.Facade;
            List<FacadeSegmentInput> sources = facade.Segments;
            bool dwelling = FloorPlanEngine.IsSingleDwelling(input.Source) && ConnectedDwellingPlanner.Enabled(input.Source.Program.Dwelling);
            if (!dwelling && !FloorPlanEngine.IsExactFloor(input.Source))
            {
                if (sources.Count == 0) return shell;
                return PlanEdge.Union(sources.Where(s => s.DaylightCapable)
                    .SelectMany(s => Contact(new PlanEdge(s.Start, s.End), shell))).ToList();
            }

            Bounds2 bounds = input.Floorplate.Bounds();
            List<PlanEdge> allowed = new List<PlanEdge>(), excluded = new List<PlanEdge>();
            foreach (PlanEdge edge in shell)
            {
                bool Matches(List<string> names, string id) => names.Any(n => edge.OnSide(bounds, n) || id != null && id == n);
                bool Include(string id) => facade.DaylightCapableEdges.Count == 0 || Matches(facade.DaylightCapableEdges, id);
                if (Matches(facade.NonDaylightEdges, null)) continue;
                if (sources.Count == 0 && Include(null)) allowed.Add(edge);
                foreach (FacadeSegmentInput s in sources)
                {
                    if (!(edge.Shared(new PlanEdge(s.Start, s.End)) is PlanEdge contact)) continue;
                    if (!s.DaylightCapable || Matches(facade.NonDaylightEdges, s.Id)) excluded.Add(contact);
                    else if (Include(s.Id)) allowed.Add(contact);
                }
            }
            List<PlanEdge> result = new List<PlanEdge>();
            foreach (PlanEdge edge in PlanEdge.Union(allowed))
            {
                double cursor = edge.Lo;
                foreach (PlanEdge block in Contact(edge, PlanEdge.Union(excluded)).OrderBy(e => e.Lo))
                {
                    if (block.Lo > cursor) result.Add(new PlanEdge(edge.Vertical, edge.Axis, cursor, block.Lo));
                    cursor = block.Hi;
                }
                if (cursor < edge.Hi) result.Add(new PlanEdge(edge.Vertical, edge.Axis, cursor, edge.Hi));
            }
            return result;
        }

        public static List<WindowOpening> Build(LayoutVariant variant, CleanedInput input)
        {
            List<PlanEdge> shell = input.DaylightEdges;
            Bounds2 bounds = input.Floorplate.Bounds();
            string preferred = input.Source.Program.Dwelling?.LivingSide;
            List<WindowOpening> result = new List<WindowOpening>();
            foreach (RoomLayout room in variant.Rooms.Where(r => r.Daylight && r.RoomType != "balcony"))
            {
                IEnumerable<PlanEdge> spans = PlanEdge.Ring(room.Polygon).SelectMany(edge => Contact(edge, shell));
                int index = 0;
                bool living = room.RoomType == "living" || room.RoomType == "living_sleeping";
                foreach (PlanEdge span in PlanEdge.Union(spans).OrderByDescending(e => living && e.OnSide(bounds, preferred)).ThenByDescending(e => e.Length))
                {
                    if (span.Length < 0.85 || index >= 2) continue;
                    double inset = Math.Min(0.6, Math.Max(0.16, span.Length * 0.16));
                    double width = span.Length - 2 * inset;
                    Point2 center = span.At(span.Mid);
                    WallLayout host = variant.Walls.FirstOrDefault(wall =>
                    {
                        PlanEdge run = new PlanEdge(wall.Centerline.Start, wall.Centerline.End);
                        return span.Vertical == run.Vertical && run.Covers(center, width, 0.00001);
                    });
                    if (host == null || variant.DoorsOpenings.Any(d => span.Offset(d.Location) < 0.00001 &&
                        Math.Abs(span.Along(d.Location) - span.Mid) < (width + d.Width) * 0.5 + 0.1)) continue;
                    result.Add(new WindowOpening
                    {
                        Id = "window-" + room.Id + "-" + (++index).ToString("00", CultureInfo.InvariantCulture),
                        RoomId = room.Id, Location = center, HostWall = host.Id, Width = width
                    });
                }
            }
            return result;
        }

        private static IEnumerable<PlanEdge> Contact(PlanEdge source, IEnumerable<PlanEdge> shell)
        {
            foreach (PlanEdge edge in shell)
            {
                if (source.Shared(edge) is PlanEdge overlap) yield return overlap;
            }
        }
    }
}
