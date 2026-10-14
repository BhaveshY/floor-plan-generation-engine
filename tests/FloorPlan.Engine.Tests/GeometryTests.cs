using FloorPlan.Engine.Geometry;

namespace FloorPlan.Engine.Tests;

/// <summary>The integer-millimetre geometry kernel: rectangles, segments and slab regions.</summary>
public sealed class GeometryTests
{
    private static Region R(long x0, long y0, long x1, long y1) => Region.From(new Rect(x0, y0, x1, y1));

    [Fact]
    public void DegenerateRectanglesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new Rect(0, 0, 0, 10));
        Assert.Throws<ArgumentException>(() => new Rect(0, 10, 10, 5));
        Assert.False(Rect.TryCreate(5, 0, 5, 10, out _));
        Assert.True(Rect.TryCreate(0, 0, 4000, 3000, out Rect r));
        Assert.Equal(12_000_000, r.Area);
        Assert.Equal(3000, r.ShortSide);
        Assert.Equal(4000.0 / 3000, r.Aspect, 9);
    }

    [Fact]
    public void TouchingRectanglesDoNotOverlap()
    {
        Rect a = new(0, 0, 4000, 3000), b = new(4000, 1000, 6000, 5000);
        Assert.Equal(0, a.IntersectionArea(b));
        Assert.False(a.Overlaps(b));
        Assert.Null(a.Intersect(b));
        Assert.Equal(2_000_000, a.IntersectionArea(new Rect(3000, 1000, 5000, 4000)));
        Assert.Equal(new Rect(3000, 1000, 4000, 3000), a.Intersect(new Rect(3000, 1000, 5000, 4000)));
    }

    [Fact]
    public void SharedEdgeIsTheCommonBoundary()
    {
        Rect a = new(0, 0, 4000, 3000);
        Assert.Equal(new Segment(Axis.Y, 4000, 1000, 3000), a.SharedEdge(new Rect(4000, 1000, 6000, 5000)));
        Assert.Equal(new Segment(Axis.X, 3000, 1000, 4000), a.SharedEdge(new Rect(1000, 3000, 5000, 4000)));
        Assert.Equal(new Segment(Axis.Y, 4000, 1000, 3000), new Rect(4000, 1000, 6000, 5000).SharedEdge(a));

        // Corner contact, overlap and distance share no edge.
        Assert.Null(a.SharedEdge(new Rect(4000, 3000, 5000, 4000)));
        Assert.Null(a.SharedEdge(new Rect(3000, 0, 5000, 3000)));
        Assert.Null(a.SharedEdge(new Rect(5000, 0, 6000, 3000)));
    }

    [Fact]
    public void RectContainment()
    {
        Rect a = new(0, 0, 4000, 3000);
        Assert.True(a.Contains(a));
        Assert.True(a.Contains(new Rect(1000, 1000, 4000, 2000)));
        Assert.False(a.Contains(new Rect(1000, 1000, 4001, 2000)));
        Assert.True(a.ContainsPoint(4000, 3000));
        Assert.False(a.ContainsPoint(4001, 0));
    }

    [Fact]
    public void UnionOfOverlappingRectanglesCountsTheOverlapOnce()
    {
        Region u = R(0, 0, 4000, 3000).Union(R(2000, 1000, 6000, 5000));
        Assert.Equal(12_000_000 + 16_000_000 - 4_000_000, u.Area);
        Assert.Equal(new Rect(0, 0, 6000, 5000), u.Bounds);
        Assert.Single(u.Components());
    }

    [Fact]
    public void SubtractAndIntersectPartitionTheRegion()
    {
        Region a = R(0, 0, 10000, 6000);
        Region b = R(4000, 2000, 6000, 4000).Union(R(8000, -1000, 12000, 1000));
        Region minus = a.Subtract(b), inter = a.Intersect(b);
        Assert.Equal(4_000_000 + 2_000_000, inter.Area);
        Assert.Equal(a.Area - inter.Area, minus.Area);
        Assert.True(minus.Union(inter).Area == a.Area);
        Assert.True(minus.Intersect(inter).IsEmpty);
        Assert.True(a.Subtract(a).IsEmpty);
        Assert.True(a.Intersect(R(20000, 0, 21000, 1000)).IsEmpty);
        Assert.Same(a, a.Subtract(Region.Empty));
    }

    [Fact]
    public void RegionsAreCanonical()
    {
        // The same area built in different orders has the same slabs.
        Region x = R(0, 0, 2000, 4000).Union(R(2000, 0, 5000, 4000));
        Region y = R(0, 2000, 5000, 4000).Union(R(0, 0, 5000, 2000));
        Assert.Equal(x.Rects, y.Rects);
        Assert.Single(x.Rects);
    }

    [Fact]
    public void ComponentsSplitAtCornersButJoinAlongEdges()
    {
        Region corner = R(0, 0, 2000, 2000).Union(R(2000, 2000, 4000, 4000));
        Assert.Equal(2, corner.Components().Count);
        Assert.Equal(new long[] { 4_000_000, 4_000_000 }, corner.Components().Select(c => c.Area));

        Region edge = R(0, 0, 2000, 2000).Union(R(2000, 1000, 4000, 3000));
        Assert.Single(edge.Components());

        Region three = corner.Union(R(10000, 0, 11000, 1000));
        IReadOnlyList<Region> parts = three.Components();
        Assert.Equal(3, parts.Count);
        Assert.Equal(three.Area, parts.Sum(p => p.Area));
    }

    [Fact]
    public void RegionContainment()
    {
        Region l = R(0, 0, 6000, 2000).Union(R(0, 2000, 2000, 6000));
        Assert.True(l.Contains(new Rect(0, 0, 6000, 2000)));
        Assert.True(l.Contains(new Rect(0, 1000, 2000, 5000)));
        Assert.False(l.Contains(new Rect(1000, 1000, 3000, 3000)));
        Assert.True(l.Contains(R(500, 500, 1500, 5500)));
        Assert.False(l.Contains(R(5000, 5000, 6000, 6000)));
        Assert.True(l.Contains(Region.Empty));
        Assert.True(l.ContainsPoint(6000, 2000));
        Assert.False(l.ContainsPointStrictly(6000, 1000));
        Assert.True(l.ContainsPointStrictly(1000, 2000));
    }

    [Fact]
    public void RingsBuildAnLShapedRegionWithItsBoundary()
    {
        List<(long X, long Y)> ring = new() { (0, 0), (6000, 0), (6000, 2000), (2000, 2000), (2000, 6000), (0, 6000) };
        Region l = Region.FromRings(new[] { ring });
        Assert.Equal(12_000_000 + 8_000_000, l.Area);
        IReadOnlyList<Segment> edges = l.BoundaryEdges();
        Assert.Equal(6, edges.Count);
        Assert.Equal(2 * (6000 + 6000), edges.Sum(e => e.Length));
        Assert.Contains(new Segment(Axis.X, 2000, 2000, 6000), edges);
    }

    [Fact]
    public void RingsCleanToRectilinearOutlines()
    {
        // Closing point, duplicate and collinear vertices go; a near-orthogonal edge is snapped.
        List<(long X, long Y)>? clean = Rings.Clean(new List<(long X, long Y)> { (0, 0), (3000, 0), (6000, 0), (6000, 0), (6005, 4000), (0, 4000), (0, 0) }, 10, out string? error);
        Assert.Null(error);
        Assert.Equal(4, clean!.Count);

        Assert.Null(Rings.Clean(new List<(long X, long Y)> { (0, 0), (6000, 0), (6000, 4000), (1000, 5000) }, 10, out error));
        Assert.Contains("axis-aligned", error);
        Assert.Null(Rings.Clean(new List<(long X, long Y)> { (0, 0), (6000, 0), (6000, 4000) }, 10, out error));
        Assert.Contains("4 distinct corners", error);
    }

    [Fact]
    public void IntervalsUnionSubtractAndIntersect()
    {
        List<Interval> u = Intervals.Union(new[] { new Interval(0, 10), new Interval(5, 20), new Interval(30, 40) });
        Assert.Equal(new[] { new Interval(0, 20), new Interval(30, 40) }, u);
        Assert.Equal(new[] { new Interval(0, 5), new Interval(15, 20), new Interval(30, 40) }, Intervals.Subtract(u, new[] { new Interval(5, 15) }));
        Assert.Equal(new[] { new Interval(10, 20), new Interval(30, 35) }, Intervals.Intersect(u, new[] { new Interval(10, 35) }));
        Assert.Equal(30, Intervals.TotalLength(u));
    }
}
