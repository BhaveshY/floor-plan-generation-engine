namespace FloorPlan.Engine.Geometry;

/// <summary>Plan axis. X runs east, Y runs north.</summary>
public enum Axis
{
    X,
    Y,
}

/// <summary>A side of an axis-aligned rectangle.</summary>
public enum Side
{
    Bottom,
    Right,
    Top,
    Left,
}

public static class AxisExtensions
{
    public static Axis Other(this Axis axis) => axis == Axis.X ? Axis.Y : Axis.X;

    /// <summary>The axis a side's edge runs along (bottom/top edges run along X).</summary>
    public static Axis EdgeAxis(this Side side) => side is Side.Bottom or Side.Top ? Axis.X : Axis.Y;

    /// <summary>The axis perpendicular to a side's edge (the direction you walk through it).</summary>
    public static Axis NormalAxis(this Side side) => side.EdgeAxis().Other();

    public static Side Opposite(this Side side) => side switch
    {
        Side.Bottom => Side.Top,
        Side.Top => Side.Bottom,
        Side.Left => Side.Right,
        _ => Side.Left,
    };

    /// <summary>True for the side at the maximum coordinate of its normal axis (top, right).</summary>
    public static bool IsHigh(this Side side) => side is Side.Top or Side.Right;

    public static Side LowSide(this Axis normal) => normal == Axis.Y ? Side.Bottom : Side.Left;

    public static Side HighSide(this Axis normal) => normal == Axis.Y ? Side.Top : Side.Right;
}

/// <summary>
/// Axis-aligned rectangle with positive area in integer millimetres. Rectangles that only share an
/// edge do not overlap; this is the convention that makes tilings exact.
/// </summary>
public readonly record struct Rect
{
    public Rect(long minX, long minY, long maxX, long maxY)
    {
        if (maxX <= minX || maxY <= minY)
        {
            throw new ArgumentException($"Degenerate rectangle [{minX},{minY} .. {maxX},{maxY}].");
        }

        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
    }

    public long MinX { get; }

    public long MinY { get; }

    public long MaxX { get; }

    public long MaxY { get; }

    public long Width => MaxX - MinX;

    public long Height => MaxY - MinY;

    public long Area => Width * Height;

    public long ShortSide => Math.Min(Width, Height);

    public long LongSide => Math.Max(Width, Height);

    /// <summary>Long side over short side (1.0 for a square).</summary>
    public double Aspect => (double)LongSide / ShortSide;

    public double CenterX => (MinX + MaxX) / 2.0;

    public double CenterY => (MinY + MaxY) / 2.0;

    public static bool TryCreate(long minX, long minY, long maxX, long maxY, out Rect rect)
    {
        if (maxX <= minX || maxY <= minY)
        {
            rect = default;
            return false;
        }

        rect = new Rect(minX, minY, maxX, maxY);
        return true;
    }

    /// <summary>Builds a rectangle from coordinates along an axis and across it.</summary>
    public static Rect FromAxis(Axis along, long a0, long a1, long c0, long c1) =>
        along == Axis.X ? new Rect(a0, c0, a1, c1) : new Rect(c0, a0, c1, a1);

    public long Min(Axis axis) => axis == Axis.X ? MinX : MinY;

    public long Max(Axis axis) => axis == Axis.X ? MaxX : MaxY;

    public long Extent(Axis axis) => axis == Axis.X ? Width : Height;

    public long Coordinate(Side side) => side switch
    {
        Side.Left => MinX,
        Side.Right => MaxX,
        Side.Bottom => MinY,
        _ => MaxY,
    };

    public Segment Edge(Side side) => side switch
    {
        Side.Bottom => new Segment(Axis.X, MinY, MinX, MaxX),
        Side.Top => new Segment(Axis.X, MaxY, MinX, MaxX),
        Side.Left => new Segment(Axis.Y, MinX, MinY, MaxY),
        _ => new Segment(Axis.Y, MaxX, MinY, MaxY),
    };

    public IEnumerable<(Side Side, Segment Edge)> Edges()
    {
        yield return (Side.Bottom, Edge(Side.Bottom));
        yield return (Side.Right, Edge(Side.Right));
        yield return (Side.Top, Edge(Side.Top));
        yield return (Side.Left, Edge(Side.Left));
    }

    public bool Contains(Rect other) => other.MinX >= MinX && other.MaxX <= MaxX && other.MinY >= MinY && other.MaxY <= MaxY;

    public bool ContainsPoint(long x, long y) => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;

    public long IntersectionArea(Rect other)
    {
        long w = Math.Min(MaxX, other.MaxX) - Math.Max(MinX, other.MinX);
        long h = Math.Min(MaxY, other.MaxY) - Math.Max(MinY, other.MinY);
        return w > 0 && h > 0 ? w * h : 0;
    }

    public bool Overlaps(Rect other) => IntersectionArea(other) > 0;

    public Rect? Intersect(Rect other) =>
        TryCreate(Math.Max(MinX, other.MinX), Math.Max(MinY, other.MinY), Math.Min(MaxX, other.MaxX), Math.Min(MaxY, other.MaxY), out Rect r) ? r : null;

    /// <summary>The boundary shared with a touching (non-overlapping) rectangle, if it has positive length.</summary>
    public Segment? SharedEdge(Rect other)
    {
        if (Overlaps(other))
        {
            return null;
        }

        if (MaxX == other.MinX || other.MaxX == MinX)
        {
            long x = MaxX == other.MinX ? MaxX : MinX;
            long lo = Math.Max(MinY, other.MinY);
            long hi = Math.Min(MaxY, other.MaxY);
            if (hi > lo)
            {
                return new Segment(Axis.Y, x, lo, hi);
            }
        }

        if (MaxY == other.MinY || other.MaxY == MinY)
        {
            long y = MaxY == other.MinY ? MaxY : MinY;
            long lo = Math.Max(MinX, other.MinX);
            long hi = Math.Min(MaxX, other.MaxX);
            if (hi > lo)
            {
                return new Segment(Axis.X, y, lo, hi);
            }
        }

        return null;
    }

    /// <summary>Which side of this rectangle a collinear boundary segment lies on.</summary>
    public Side? SideOf(Segment segment)
    {
        if (segment.Axis == Axis.X)
        {
            if (segment.Lo < MinX || segment.Hi > MaxX)
            {
                return null;
            }

            return segment.At == MinY ? Side.Bottom : segment.At == MaxY ? Side.Top : null;
        }

        if (segment.Lo < MinY || segment.Hi > MaxY)
        {
            return null;
        }

        return segment.At == MinX ? Side.Left : segment.At == MaxX ? Side.Right : null;
    }

    public Rect WithSide(Side side, long coordinate) => side switch
    {
        Side.Left => new Rect(coordinate, MinY, MaxX, MaxY),
        Side.Right => new Rect(MinX, MinY, coordinate, MaxY),
        Side.Bottom => new Rect(MinX, coordinate, MaxX, MaxY),
        _ => new Rect(MinX, MinY, MaxX, coordinate),
    };

    public Rect Translate(long dx, long dy) => new(MinX + dx, MinY + dy, MaxX + dx, MaxY + dy);

    public static Rect Bounds(IEnumerable<Rect> rects)
    {
        long minX = long.MaxValue, minY = long.MaxValue, maxX = long.MinValue, maxY = long.MinValue;
        foreach (Rect r in rects)
        {
            minX = Math.Min(minX, r.MinX);
            minY = Math.Min(minY, r.MinY);
            maxX = Math.Max(maxX, r.MaxX);
            maxY = Math.Max(maxY, r.MaxY);
        }

        if (minX == long.MaxValue)
        {
            throw new ArgumentException("No rectangles.");
        }

        return new Rect(minX, minY, maxX, maxY);
    }

    public override string ToString() => $"[{MinX},{MinY} .. {MaxX},{MaxY}]";
}

/// <summary>An axis-aligned segment: the line <c>Axis.Other() == At</c>, spanning [Lo, Hi] along <see cref="Axis"/>.</summary>
public readonly record struct Segment(Axis Axis, long At, long Lo, long Hi)
{
    public long Length => Hi - Lo;

    public double Mid => (Lo + Hi) / 2.0;

    public bool Contains(Segment other) => other.Axis == Axis && other.At == At && other.Lo >= Lo && other.Hi <= Hi;

    public long Overlap(Segment other) =>
        other.Axis == Axis && other.At == At ? Math.Max(0, Math.Min(Hi, other.Hi) - Math.Max(Lo, other.Lo)) : 0;

    public Segment? Intersect(Segment other)
    {
        if (other.Axis != Axis || other.At != At)
        {
            return null;
        }

        long lo = Math.Max(Lo, other.Lo);
        long hi = Math.Min(Hi, other.Hi);
        return hi > lo ? this with { Lo = lo, Hi = hi } : null;
    }

    /// <summary>Plan coordinates of a point at <paramref name="along"/> on this segment.</summary>
    public (long X, long Y) PointAt(long along) => Axis == Axis.X ? (along, At) : (At, along);

    public override string ToString() => Axis == Axis.X ? $"y={At} x[{Lo},{Hi}]" : $"x={At} y[{Lo},{Hi}]";
}

/// <summary>A closed interval [Lo, Hi] with Hi &gt; Lo.</summary>
public readonly record struct Interval(long Lo, long Hi)
{
    public long Length => Hi - Lo;
}

public static class Intervals
{
    /// <summary>Union of intervals as a sorted list of disjoint, non-touching intervals.</summary>
    public static List<Interval> Union(IEnumerable<Interval> items)
    {
        List<Interval> sorted = items.Where(i => i.Hi > i.Lo).OrderBy(i => i.Lo).ToList();
        List<Interval> result = new();
        foreach (Interval i in sorted)
        {
            if (result.Count > 0 && i.Lo <= result[^1].Hi)
            {
                result[^1] = new Interval(result[^1].Lo, Math.Max(result[^1].Hi, i.Hi));
            }
            else
            {
                result.Add(i);
            }
        }

        return result;
    }

    public static List<Interval> Subtract(IReadOnlyList<Interval> from, IReadOnlyList<Interval> remove)
    {
        List<Interval> result = new();
        foreach (Interval a in from)
        {
            long cursor = a.Lo;
            foreach (Interval r in remove)
            {
                if (r.Hi <= cursor || r.Lo >= a.Hi)
                {
                    continue;
                }

                if (r.Lo > cursor)
                {
                    result.Add(new Interval(cursor, r.Lo));
                }

                cursor = Math.Max(cursor, r.Hi);
            }

            if (cursor < a.Hi)
            {
                result.Add(new Interval(cursor, a.Hi));
            }
        }

        return result;
    }

    public static List<Interval> Intersect(IReadOnlyList<Interval> a, IReadOnlyList<Interval> b)
    {
        List<Interval> result = new();
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            long lo = Math.Max(a[i].Lo, b[j].Lo);
            long hi = Math.Min(a[i].Hi, b[j].Hi);
            if (hi > lo)
            {
                result.Add(new Interval(lo, hi));
            }

            if (a[i].Hi < b[j].Hi)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return result;
    }

    public static long TotalLength(IEnumerable<Interval> items) => items.Sum(i => i.Length);
}
