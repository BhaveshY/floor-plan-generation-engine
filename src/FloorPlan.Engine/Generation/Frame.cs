using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>
/// Maps a unit's local (u, v) coordinates to plan coordinates. u runs along the access edge from its low end
/// (or its high end when mirrored); v runs from the access edge into the unit.
/// </summary>
public readonly record struct Frame(Rect Bounds, Side Access, bool Mirror)
{
    public Axis Along => Access.EdgeAxis();

    public long W => Bounds.Extent(Along);

    public long D => Bounds.Extent(Along.Other());

    public Rect ToWorld(long u0, long v0, long u1, long v1)
    {
        if (Mirror)
        {
            (u0, u1) = (W - u1, W - u0);
        }

        long a0 = Bounds.Min(Along) + u0;
        long a1 = Bounds.Min(Along) + u1;
        Axis across = Along.Other();
        long c0, c1;
        if (Access.IsHigh())
        {
            c0 = Bounds.Max(across) - v1;
            c1 = Bounds.Max(across) - v0;
        }
        else
        {
            c0 = Bounds.Min(across) + v0;
            c1 = Bounds.Min(across) + v1;
        }

        return Rect.FromAxis(Along, a0, a1, c0, c1);
    }

    public Rect ToWorld(LocalRoom room) => ToWorld(room.U0, room.V0, room.U1, room.V1);

    /// <summary>The daylight context of this frame on a site.</summary>
    public UnitContext Context(Site site, bool dwelling)
    {
        Side lowEnd = Along == Axis.X ? Side.Left : Side.Bottom;
        List<Interval> back = AlongIntervals(site, Bounds.Edge(Access));
        List<Interval> front = AlongIntervals(site, Bounds.Edge(Access.Opposite()));
        List<Interval> lowSide = AcrossIntervals(site, Bounds.Edge(lowEnd));
        List<Interval> highSide = AcrossIntervals(site, Bounds.Edge(lowEnd.Opposite()));
        return new UnitContext(W, D, back, front, Mirror ? highSide : lowSide, Mirror ? lowSide : highSide, dwelling);
    }

    /// <summary>Daylight pieces of an edge running along the frame, as local u intervals.</summary>
    private List<Interval> AlongIntervals(Site site, Segment edge)
    {
        long origin = Bounds.Min(Along);
        long w = W;
        bool mirror = Mirror;
        return site.DaylightPieces(edge)
            .Select(p => mirror ? new Interval(w - (p.Hi - origin), w - (p.Lo - origin)) : new Interval(p.Lo - origin, p.Hi - origin))
            .OrderBy(i => i.Lo)
            .ToList();
    }

    /// <summary>Daylight pieces of an edge running across the frame, as local v intervals.</summary>
    private List<Interval> AcrossIntervals(Site site, Segment edge)
    {
        Axis across = Along.Other();
        long min = Bounds.Min(across), max = Bounds.Max(across);
        bool high = Access.IsHigh();
        return site.DaylightPieces(edge)
            .Select(p => high ? new Interval(max - p.Hi, max - p.Lo) : new Interval(p.Lo - min, p.Hi - min))
            .OrderBy(i => i.Lo)
            .ToList();
    }
}
