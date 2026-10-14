namespace FloorPlan.Engine.Geometry;

/// <summary>
/// An immutable rectilinear region stored canonically as disjoint horizontal slabs: every slab is a
/// rectangle, slabs never overlap, and vertically adjacent slabs with identical x-intervals are merged.
/// Two regions covering the same area therefore have identical slab lists.
/// </summary>
public sealed class Region
{
    public static readonly Region Empty = new(Array.Empty<Rect>());

    private readonly Rect[] _rects;

    private Region(Rect[] rects)
    {
        _rects = rects;
        Area = rects.Sum(r => r.Area);
        Bounds = rects.Length == 0 ? null : Rect.Bounds(rects);
    }

    public IReadOnlyList<Rect> Rects => _rects;

    public long Area { get; }

    public Rect? Bounds { get; }

    public bool IsEmpty => _rects.Length == 0;

    public static Region From(Rect rect) => new(new[] { rect });

    public static Region From(IEnumerable<Rect> rects) => Normalize(rects.ToArray(), Array.Empty<Rect>());

    /// <summary>Builds the region enclosed by simple rectilinear rings (even-odd rule).</summary>
    public static Region FromRings(IEnumerable<IReadOnlyList<(long X, long Y)>> rings)
    {
        List<long> ys = new();
        List<(long X, long Lo, long Hi)> verticals = new();
        foreach (IReadOnlyList<(long X, long Y)> ring in rings)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                (long X, long Y) a = ring[i];
                (long X, long Y) b = ring[(i + 1) % ring.Count];
                ys.Add(a.Y);
                if (a.X == b.X && a.Y != b.Y)
                {
                    verticals.Add((a.X, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y)));
                }
            }
        }

        long[] levels = ys.Distinct().OrderBy(y => y).ToArray();
        List<Rect> strips = new();
        for (int i = 0; i + 1 < levels.Length; i++)
        {
            long y0 = levels[i], y1 = levels[i + 1];
            List<long> crossings = verticals.Where(v => v.Lo <= y0 && v.Hi >= y1).Select(v => v.X).OrderBy(x => x).ToList();
            for (int k = 0; k + 1 < crossings.Count; k += 2)
            {
                if (crossings[k + 1] > crossings[k])
                {
                    strips.Add(new Rect(crossings[k], y0, crossings[k + 1], y1));
                }
            }
        }

        return Normalize(strips.ToArray(), Array.Empty<Rect>());
    }

    public Region Union(Region other) => IsEmpty ? other : other.IsEmpty ? this : Normalize(_rects.Concat(other._rects).ToArray(), Array.Empty<Rect>());

    public Region Union(Rect rect) => Normalize(_rects.Append(rect).ToArray(), Array.Empty<Rect>());

    public Region Subtract(Region other) => IsEmpty || other.IsEmpty ? this : Normalize(_rects, other._rects);

    public Region Subtract(Rect rect) => IsEmpty ? this : Normalize(_rects, new[] { rect });

    public Region Intersect(Region other)
    {
        if (IsEmpty || other.IsEmpty)
        {
            return Empty;
        }

        // A ∩ B = A − (box − B) with box covering both.
        Rect box = Rect.Bounds(new[] { Bounds!.Value, other.Bounds!.Value });
        return Subtract(Normalize(new[] { box }, other._rects));
    }

    public Region Intersect(Rect rect) => Intersect(From(rect));

    public long IntersectionArea(Rect rect) => _rects.Sum(r => r.IntersectionArea(rect));

    public bool Contains(Rect rect) => IntersectionArea(rect) == rect.Area;

    public bool Contains(Region other) => other.Subtract(this).IsEmpty;

    public bool Overlaps(Rect rect) => IntersectionArea(rect) > 0;

    public bool ContainsPoint(long x, long y) => _rects.Any(r => r.ContainsPoint(x, y));

    /// <summary>True when the point is strictly inside the region (not on its boundary).</summary>
    public bool ContainsPointStrictly(double x, double y)
    {
        // A point is interior when a tiny square around it is covered.
        foreach (Rect r in _rects)
        {
            if (x > r.MinX && x < r.MaxX && y > r.MinY && y < r.MaxY)
            {
                return true;
            }
        }

        // Points on slab seams are interior if both neighbours cover them.
        double e = 0.25;
        return CoversPoint(x - e, y - e) && CoversPoint(x + e, y - e) && CoversPoint(x - e, y + e) && CoversPoint(x + e, y + e);
    }

    private bool CoversPoint(double x, double y) => _rects.Any(r => x > r.MinX && x < r.MaxX && y > r.MinY && y < r.MaxY);

    /// <summary>Edge-connected components (rectangles touching only at a corner are separate).</summary>
    public IReadOnlyList<Region> Components()
    {
        int n = _rects.Length;
        int[] comp = Enumerable.Repeat(-1, n).ToArray();
        int next = 0;
        Stack<int> stack = new();
        for (int seed = 0; seed < n; seed++)
        {
            if (comp[seed] >= 0)
            {
                continue;
            }

            comp[seed] = next;
            stack.Push(seed);
            while (stack.Count > 0)
            {
                int cur = stack.Pop();
                for (int o = 0; o < n; o++)
                {
                    if (comp[o] < 0 && _rects[cur].SharedEdge(_rects[o]) is not null)
                    {
                        comp[o] = next;
                        stack.Push(o);
                    }
                }
            }

            next++;
        }

        return Enumerable.Range(0, next)
            .Select(c => new Region(_rects.Where((_, i) => comp[i] == c).ToArray()))
            .OrderBy(r => r.Bounds!.Value.MinY).ThenBy(r => r.Bounds!.Value.MinX)
            .ToList();
    }

    /// <summary>The boundary of the region as maximal axis-aligned segments.</summary>
    public IReadOnlyList<Segment> BoundaryEdges()
    {
        List<Segment> pieces = new();
        foreach (Rect r in _rects)
        {
            foreach ((Side side, Segment edge) in r.Edges())
            {
                List<Interval> covered = new();
                foreach (Rect o in _rects)
                {
                    if (o != r && r.SharedEdge(o) is Segment s && s.Axis == edge.Axis && s.At == edge.At)
                    {
                        covered.Add(new Interval(s.Lo, s.Hi));
                    }
                }

                foreach (Interval free in Intervals.Subtract(new[] { new Interval(edge.Lo, edge.Hi) }, Intervals.Union(covered)))
                {
                    pieces.Add(edge with { Lo = free.Lo, Hi = free.Hi });
                }
            }
        }

        return pieces
            .GroupBy(p => (p.Axis, p.At))
            .SelectMany(g => Intervals.Union(g.Select(p => new Interval(p.Lo, p.Hi))).Select(i => new Segment(g.Key.Axis, g.Key.At, i.Lo, i.Hi)))
            .OrderBy(s => s.Axis).ThenBy(s => s.At).ThenBy(s => s.Lo)
            .ToList();
    }

    /// <summary>Length of a segment that lies on the boundary of this region.</summary>
    public long BoundaryOverlap(Segment segment) => BoundaryEdges().Sum(e => e.Overlap(segment));

    /// <summary>
    /// The intervals along <paramref name="along"/> where the band [c0, c1] across it is entirely covered.
    /// </summary>
    public List<Interval> SpansCovering(Axis along, long c0, long c1)
    {
        List<Interval>? result = null;
        IEnumerable<Rect> source = along == Axis.X ? _rects : _rects.Select(Transpose);
        Rect[] rects = source.ToArray();
        SortedSet<long> cuts = new() { c0, c1 };
        foreach (Rect r in rects)
        {
            if (r.MinY > c0 && r.MinY < c1)
            {
                cuts.Add(r.MinY);
            }

            if (r.MaxY > c0 && r.MaxY < c1)
            {
                cuts.Add(r.MaxY);
            }
        }

        long[] levels = cuts.ToArray();
        for (int i = 0; i + 1 < levels.Length; i++)
        {
            long y0 = levels[i], y1 = levels[i + 1];
            List<Interval> spans = Intervals.Union(rects.Where(r => r.MinY <= y0 && r.MaxY >= y1).Select(r => new Interval(r.MinX, r.MaxX)));
            result = result is null ? spans : Intervals.Intersect(result, spans);
            if (result.Count == 0)
            {
                break;
            }
        }

        return result ?? new List<Interval>();
    }

    private static Rect Transpose(Rect r) => new(r.MinY, r.MinX, r.MaxY, r.MaxX);

    private static Region Normalize(IReadOnlyList<Rect> positives, IReadOnlyList<Rect> negatives)
    {
        if (positives.Count == 0)
        {
            return Empty;
        }

        SortedSet<long> ys = new();
        foreach (Rect r in positives)
        {
            ys.Add(r.MinY);
            ys.Add(r.MaxY);
        }

        foreach (Rect r in negatives)
        {
            ys.Add(r.MinY);
            ys.Add(r.MaxY);
        }

        List<Rect> slabs = new();
        List<Interval>? run = null;
        long runStart = 0, runEnd = 0;
        long? prev = null;
        foreach (long y in ys)
        {
            if (prev is long y0)
            {
                List<Interval> covered = Intervals.Union(positives.Where(r => r.MinY <= y0 && r.MaxY >= y).Select(r => new Interval(r.MinX, r.MaxX)));
                if (covered.Count > 0 && negatives.Count > 0)
                {
                    covered = Intervals.Subtract(covered, Intervals.Union(negatives.Where(r => r.MinY <= y0 && r.MaxY >= y).Select(r => new Interval(r.MinX, r.MaxX))));
                }

                if (run is not null && runEnd == y0 && run.SequenceEqual(covered))
                {
                    runEnd = y;
                }
                else
                {
                    Flush(slabs, run, runStart, runEnd);
                    run = covered;
                    runStart = y0;
                    runEnd = y;
                }
            }

            prev = y;
        }

        Flush(slabs, run, runStart, runEnd);
        return new Region(slabs.ToArray());
    }

    private static void Flush(List<Rect> slabs, List<Interval>? run, long y0, long y1)
    {
        if (run is null || y1 <= y0)
        {
            return;
        }

        foreach (Interval i in run)
        {
            slabs.Add(new Rect(i.Lo, y0, i.Hi, y1));
        }
    }

    public override string ToString() => $"Region({_rects.Length} slabs, {Area / 1e6:0.##} m2)";
}
