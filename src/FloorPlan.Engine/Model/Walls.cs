using FloorPlan.Engine.Geometry;

namespace FloorPlan.Engine.Model;

public enum WallKind
{
    Exterior,
    Core,
    Party,
    Corridor,
    Interior,
}

/// <summary>A wall centreline between the spaces on its two sides (<see cref="Door.Outside"/> or a core id allowed).</summary>
public sealed record Wall(string Id, WallKind Kind, Segment Line, long Thickness, string LowSide, string HighSide)
{
    public static long ThicknessOf(WallKind kind) => kind switch
    {
        WallKind.Exterior => 300,
        WallKind.Core => 250,
        WallKind.Party => 200,
        WallKind.Corridor => 200,
        _ => 100,
    };

    public static string LayerType(WallKind kind) => kind switch
    {
        WallKind.Exterior => "exterior",
        WallKind.Core => "core",
        WallKind.Party => "unit_demising",
        WallKind.Corridor => "corridor",
        _ => "interior",
    };
}

/// <summary>
/// Derives walls from the space tiling: every boundary between two different spaces (or a space and the
/// outside or a core) is a wall, except boundaries spanned by an opening and boundaries between circulation
/// spaces. Walls are never stored, so they can never disagree with the rooms.
/// </summary>
public static class Walls
{
    public static IReadOnlyList<Wall> Derive(Plan plan)
    {
        // Every rectangle that bounds space: plan spaces and core pieces.
        List<(string Id, Rect Rect)> cells = plan.Spaces.Select(s => (s.Id, s.Rect)).ToList();
        foreach (Core core in plan.Site.Cores)
        {
            cells.AddRange(core.Region.Rects.Select(r => (core.Id, r)));
        }

        Dictionary<string, Space> byId = plan.Spaces.ToDictionary(s => s.Id);
        HashSet<string> coreIds = plan.Site.Cores.Select(c => c.Id).ToHashSet();

        // Group edge pieces by line; remember which cell lies on the low and high side of each piece.
        Dictionary<(Axis, long), List<(long Lo, long Hi, string Id, bool CellIsLow)>> lines = new();
        foreach ((string id, Rect rect) in cells)
        {
            foreach ((Side side, Segment edge) in rect.Edges())
            {
                (Axis, long) key = (edge.Axis, edge.At);
                if (!lines.TryGetValue(key, out List<(long, long, string, bool)>? list))
                {
                    list = new();
                    lines[key] = list;
                }

                // A cell whose top/right edge is on the line lies on the low side of it.
                list.Add((edge.Lo, edge.Hi, id, side.IsHigh()));
            }
        }

        List<Interval> OpeningsOn(Axis axis, long at) => plan.Doors
            .Where(d => d.Kind == DoorKind.Opening && d.Axis == axis && d.At == at)
            .Select(d => new Interval(d.Span.Lo, d.Span.Hi))
            .ToList();

        List<Wall> walls = new();
        int seq = 1;
        foreach (((Axis axis, long at), List<(long Lo, long Hi, string Id, bool CellIsLow)> pieces) in lines.OrderBy(l => l.Key.Item1).ThenBy(l => l.Key.Item2))
        {
            long[] cuts = pieces.SelectMany(p => new[] { p.Lo, p.Hi }).Distinct().OrderBy(x => x).ToArray();
            List<Interval> openings = Intervals.Union(OpeningsOn(axis, at));
            (WallKind Kind, string Low, string High, long Lo, long Hi)? run = null;
            for (int i = 0; i + 1 < cuts.Length; i++)
            {
                long lo = cuts[i], hi = cuts[i + 1];
                string? low = pieces.FirstOrDefault(p => p.CellIsLow && p.Lo <= lo && p.Hi >= hi).Id;
                string? high = pieces.FirstOrDefault(p => !p.CellIsLow && p.Lo <= lo && p.Hi >= hi).Id;
                bool covered = low is not null || high is not null;
                bool opened = openings.Any(o => o.Lo <= lo && o.Hi >= hi);
                WallKind? kind = covered && !opened ? Classify(low, high, byId, coreIds) : null;
                if (kind is WallKind k)
                {
                    string lowId = low ?? Door.Outside, highId = high ?? Door.Outside;
                    if (run is { } r && r.Kind == k && r.Low == lowId && r.High == highId && r.Hi == lo)
                    {
                        run = r with { Hi = hi };
                        continue;
                    }

                    Flush();
                    run = (k, lowId, highId, lo, hi);
                }
                else
                {
                    Flush();
                }
            }

            Flush();

            void Flush()
            {
                if (run is { } r)
                {
                    walls.Add(new Wall($"wall-{seq++:000}", r.Kind, new Segment(axis, at, r.Lo, r.Hi), Wall.ThicknessOf(r.Kind), r.Low, r.High));
                    run = null;
                }
            }
        }

        return walls;
    }

    private static WallKind? Classify(string? low, string? high, Dictionary<string, Space> byId, HashSet<string> cores)
    {
        if (low is null || high is null)
        {
            // One side is outside the plate (or an unplanned void inside it, which validation reports).
            return WallKind.Exterior;
        }

        if (low == high)
        {
            return null;
        }

        if (cores.Contains(low) || cores.Contains(high))
        {
            return cores.Contains(low) && cores.Contains(high) ? null : WallKind.Core;
        }

        Space a = byId[low], b = byId[high];
        if (a.Type.IsCirculation() && b.Type.IsCirculation())
        {
            return null;
        }

        if (a.UnitId is not null && a.UnitId == b.UnitId)
        {
            return WallKind.Interior;
        }

        if (a.UnitId is not null && b.UnitId is not null)
        {
            return WallKind.Party;
        }

        return WallKind.Corridor;
    }

    /// <summary>The wall that contains a door's span, if any.</summary>
    public static Wall? Host(IReadOnlyList<Wall> walls, Door door) =>
        walls.FirstOrDefault(w => w.Line.Axis == door.Axis && w.Line.At == door.At && w.Line.Lo <= door.Span.Lo && w.Line.Hi >= door.Span.Hi)
        ?? walls.Where(w => w.Line.Axis == door.Axis && w.Line.At == door.At).OrderByDescending(w => w.Line.Overlap(door.Span)).FirstOrDefault();
}
