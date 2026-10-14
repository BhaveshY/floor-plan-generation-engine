using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>
/// A band of floor between circulation and the facade, filled with units side by side. Access is the side
/// that touches circulation; the unit depth runs from there to the facade.
/// </summary>
internal sealed record Bay(Rect Rect, Side Access, string AccessId)
{
    public long Depth => Rect.Extent(Access.NormalAxis());

    public long Frontage => Rect.Extent(Access.EdgeAxis());
}

/// <summary>The result of partitioning the free floor around a corridor network.</summary>
internal sealed record Partition(IReadOnlyList<Bay> Bays, Region Leftover, double Score);

/// <summary>
/// Partitions the floor left after corridors and cores into bays. Works on the compressed grid of every
/// coordinate in play, so it is exact: each free cell is assigned to at most one bay, and a bay is a
/// rectangle whose cells all see circulation behind them and daylight facade in front of them.
/// </summary>
internal static class Bays
{
    public const long MinDepth = 5000;
    public const long IdealLow = 7000;
    public const long IdealHigh = 10000;
    public const long MaxDepth = 12500;

    /// <summary>Deeper bands cannot hold daylit units at all; they are left to other corridors or storage.</summary>
    public const long HardMaxDepth = 14000;
    public const long MinFrontage = 3600;

    private enum Cell : byte
    {
        Outside,
        Free,
        Corridor,
        CoreDoor,
        Blocked,
    }

    /// <summary>Quality of a unit depth in 0..1: 1 inside the ideal range, falling off outside it.</summary>
    public static double DepthQuality(long depth)
    {
        if (depth < MinDepth)
        {
            return 0.05;
        }

        if (depth < IdealLow)
        {
            return 0.55 + (0.45 * (depth - MinDepth) / (IdealLow - MinDepth));
        }

        if (depth <= IdealHigh)
        {
            return 1.0;
        }

        if (depth <= MaxDepth)
        {
            return 1.0 - (0.45 * (depth - IdealHigh) / (MaxDepth - IdealHigh));
        }

        return Math.Max(0.05, 0.55 - ((depth - MaxDepth) / 10000.0));
    }

    public static Partition Partition(Site site, Region corridors, IReadOnlyList<(string Id, Rect Rect)> circulationIds)
    {
        Grid grid = new(site, corridors);
        List<Candidate> candidates = new();
        foreach (Side access in new[] { Side.Bottom, Side.Top, Side.Left, Side.Right })
        {
            candidates.AddRange(grid.Candidates(access, site));
        }

        bool[,] taken = new bool[grid.Nx, grid.Ny];
        List<Bay> bays = new();
        while (true)
        {
            Candidate? best = null;
            double bestScore = 0;
            foreach (Candidate c in candidates)
            {
                foreach (Candidate piece in grid.Clip(c, taken))
                {
                    double pieceScore = piece.Score(grid);
                    long depth = piece.Depth(grid);
                    if (piece.Frontage(grid) >= MinFrontage && depth >= MinDepth && depth <= HardMaxDepth && pieceScore > bestScore + 1e-6)
                    {
                        best = piece;
                        bestScore = pieceScore;
                    }
                }
            }

            if (best is null)
            {
                break;
            }

            grid.Take(best, taken);
            Rect rect = grid.RectOf(best);
            bays.Add(new Bay(rect, best.Access, AccessId(rect, best.Access, circulationIds, site)));
        }

        Region free = site.Usable.Subtract(corridors);
        Region assigned = Region.From(bays.Select(b => b.Rect));
        Region leftover = free.Subtract(assigned);

        long usable = Math.Max(1, site.Usable.Area);
        double served = bays.Sum(b => b.Rect.Area * DepthQuality(b.Depth)) / usable;

        // Floor left over next to circulation still makes useful storage; floor nobody reaches is waste.
        double waste = 0;
        foreach (Region piece in leftover.Components())
        {
            bool reachable = piece.Rects.Any(r => corridors.Rects.Any(c => r.SharedEdge(c) is { Length: >= 1000 })
                || site.Cores.Any(k => k.Accessible && k.Region.Rects.Any(c => r.SharedEdge(c) is { Length: >= 1000 })));
            bool sliver = piece.Rects.Any(r => r.ShortSide < 1200);
            waste += piece.Area * (reachable ? 0.5 : 1.0) * (sliver ? 3.0 : 1.0);
        }

        double score = served - (0.6 * corridors.Area / usable) - (waste / usable);
        return new Partition(bays, leftover, score);
    }

    /// <summary>The circulation element (corridor or core) behind a bay's access side.</summary>
    private static string AccessId(Rect bay, Side access, IReadOnlyList<(string Id, Rect Rect)> circulation, Site site)
    {
        Segment edge = bay.Edge(access);
        string best = string.Empty;
        long bestLength = 0;
        foreach ((string id, Rect rect) in circulation)
        {
            long l = rect.Edges().Sum(e => e.Edge.Overlap(edge));
            if (l > bestLength)
            {
                bestLength = l;
                best = id;
            }
        }

        foreach (Core core in site.Cores.Where(c => c.Accessible))
        {
            long l = core.Region.BoundaryEdges().Sum(e => e.Overlap(edge));
            if (l > bestLength)
            {
                bestLength = l;
                best = core.Id;
            }
        }

        return best;
    }

    /// <summary>A rectangle of cells [I0, I1) x [J0, J1) served from <see cref="Access"/>.</summary>
    private sealed record Candidate(int I0, int I1, int J0, int J1, Side Access)
    {
        public long Frontage(Grid g) => Access.EdgeAxis() == Axis.X ? g.Xs[I1] - g.Xs[I0] : g.Ys[J1] - g.Ys[J0];

        public long Depth(Grid g) => Access.EdgeAxis() == Axis.X ? g.Ys[J1] - g.Ys[J0] : g.Xs[I1] - g.Xs[I0];

        public double Score(Grid g) => (double)Frontage(g) * Depth(g) * DepthQuality(Depth(g));
    }

    private sealed class Grid
    {
        private readonly Cell[,] _cells;

        public Grid(Site site, Region corridors)
        {
            SortedSet<long> xs = new(), ys = new();
            foreach (Rect r in site.Plate.Rects.Concat(corridors.Rects).Concat(site.Cores.SelectMany(c => c.Region.Rects)))
            {
                xs.Add(r.MinX);
                xs.Add(r.MaxX);
                ys.Add(r.MinY);
                ys.Add(r.MaxY);
            }

            Xs = xs.ToArray();
            Ys = ys.ToArray();
            Nx = Xs.Length - 1;
            Ny = Ys.Length - 1;
            _cells = new Cell[Nx, Ny];
            for (int i = 0; i < Nx; i++)
            {
                for (int j = 0; j < Ny; j++)
                {
                    double cx = (Xs[i] + Xs[i + 1]) / 2.0, cy = (Ys[j] + Ys[j + 1]) / 2.0;
                    Core? core = site.Cores.FirstOrDefault(c => c.Region.ContainsPointStrictly(cx, cy));
                    _cells[i, j] = !site.Plate.ContainsPointStrictly(cx, cy) ? Cell.Outside
                        : core is not null ? (core.Accessible ? Cell.CoreDoor : Cell.Blocked)
                        : corridors.ContainsPointStrictly(cx, cy) ? Cell.Corridor
                        : Cell.Free;
                }
            }
        }

        public long[] Xs { get; }

        public long[] Ys { get; }

        public int Nx { get; }

        public int Ny { get; }

        private Cell At(int i, int j) => i < 0 || j < 0 || i >= Nx || j >= Ny ? Cell.Outside : _cells[i, j];

        public Rect RectOf(Candidate c) => new(Xs[c.I0], Ys[c.J0], Xs[c.I1], Ys[c.J1]);

        /// <summary>
        /// All maximal candidates served from one side: runs of free cells along the depth direction that start
        /// at circulation and end at a daylight facade, merged across neighbouring columns with equal extent.
        /// </summary>
        public IEnumerable<Candidate> Candidates(Side access, Site site)
        {
            bool depthAlongY = access is Side.Bottom or Side.Top;
            int lanes = depthAlongY ? Nx : Ny;
            int length = depthAlongY ? Ny : Nx;
            Cell Get(int lane, int k) => depthAlongY ? At(lane, k) : At(k, lane);

            // For each lane, the served runs as (start, end) in cell indices along the depth axis.
            List<(int Lo, int Hi)>[] runs = new List<(int, int)>[lanes];
            for (int lane = 0; lane < lanes; lane++)
            {
                runs[lane] = new();
                int k = 0;
                while (k < length)
                {
                    if (Get(lane, k) != Cell.Free)
                    {
                        k++;
                        continue;
                    }

                    int lo = k;
                    while (k < length && Get(lane, k) == Cell.Free)
                    {
                        k++;
                    }

                    int hi = k;
                    bool forward = access is Side.Bottom or Side.Left;
                    Cell back = forward ? Get(lane, lo - 1) : Get(lane, hi);
                    Cell front = forward ? Get(lane, hi) : Get(lane, lo - 1);
                    if ((back == Cell.Corridor || back == Cell.CoreDoor) && front == Cell.Outside && Daylit(site, depthAlongY, lane, forward ? hi : lo))
                    {
                        runs[lane].Add((lo, hi));
                    }
                }
            }

            // Merge equal runs of adjacent lanes into rectangles.
            HashSet<(int Lane, int Lo, int Hi)> used = new();
            for (int lane = 0; lane < lanes; lane++)
            {
                foreach ((int lo, int hi) in runs[lane])
                {
                    if (used.Contains((lane, lo, hi)))
                    {
                        continue;
                    }

                    int end = lane;
                    while (end + 1 < lanes && runs[end + 1].Contains((lo, hi)))
                    {
                        end++;
                        used.Add((end, lo, hi));
                    }

                    yield return depthAlongY ? new Candidate(lane, end + 1, lo, hi, access) : new Candidate(lo, hi, lane, end + 1, access);
                }
            }
        }

        private bool Daylit(Site site, bool depthAlongY, int lane, int boundaryIndex)
        {
            Segment s = depthAlongY
                ? new Segment(Axis.X, Ys[boundaryIndex], Xs[lane], Xs[lane + 1])
                : new Segment(Axis.Y, Xs[boundaryIndex], Ys[lane], Ys[lane + 1]);
            return site.DaylightLength(s) == s.Length;
        }

        /// <summary>The parts of a candidate whose lanes are entirely untaken.</summary>
        public IEnumerable<Candidate> Clip(Candidate c, bool[,] taken)
        {
            bool alongX = c.Access.EdgeAxis() == Axis.X;
            int a0 = alongX ? c.I0 : c.J0, a1 = alongX ? c.I1 : c.J1;
            int start = -1;
            for (int a = a0; a <= a1; a++)
            {
                bool free = a < a1 && LaneFree(c, a, taken, alongX);
                if (free && start < 0)
                {
                    start = a;
                }
                else if (!free && start >= 0)
                {
                    yield return alongX ? c with { I0 = start, I1 = a } : c with { J0 = start, J1 = a };
                    start = -1;
                }
            }
        }

        private static bool LaneFree(Candidate c, int a, bool[,] taken, bool alongX)
        {
            int b0 = alongX ? c.J0 : c.I0, b1 = alongX ? c.J1 : c.I1;
            for (int b = b0; b < b1; b++)
            {
                if (alongX ? taken[a, b] : taken[b, a])
                {
                    return false;
                }
            }

            return true;
        }

        public void Take(Candidate c, bool[,] taken)
        {
            for (int i = c.I0; i < c.I1; i++)
            {
                for (int j = c.J0; j < c.J1; j++)
                {
                    taken[i, j] = true;
                }
            }
        }
    }
}
