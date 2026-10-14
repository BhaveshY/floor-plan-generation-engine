using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>A candidate corridor network and how well the floor partitions around it.</summary>
internal sealed record Network(Region Corridors, string Description, Partition Partition);

/// <summary>
/// Proposes corridor networks: straight spines along either axis at positions derived from the facades
/// (one ideal unit depth in), the cores (touching their faces) and the plate's mid-lines, plus pairs of
/// perpendicular spines for L-, T- and U-shaped plates. Each network is scored by partitioning the floor
/// around it, so the choice is driven by the resulting unit depths, not by a rule of thumb.
/// </summary>
internal static class CirculationPlanner
{
    private static readonly long[] FacadeDepths = { 6000, 6500, 7000, 7500, 8000, 8500, 9000, 9500, 10000, 10500, 11000, 12000 };

    public static List<Network> Rank(Brief brief, int count)
    {
        Site site = brief.Site;
        if (brief.ForcedCorridors.Count > 0)
        {
            Region forced = Region.From(brief.ForcedCorridors).Intersect(site.Usable);
            return new List<Network> { Evaluate(site, forced, "user-drawn corridors") };
        }

        long w = brief.CorridorWidth;
        List<Spine> spines = new();
        foreach (Axis axis in new[] { Axis.X, Axis.Y })
        {
            foreach (long cross in CrossPositions(site, axis, w, brief.Grid))
            {
                Spine? spine = Build(site, axis, cross, w);
                if (spine is not null && !spines.Any(s => s.Region.Rects.SequenceEqual(spine.Region.Rects)))
                {
                    spines.Add(spine);
                }
            }
        }

        Proposals proposals = new(site, w);

        // 1. Single spines.
        foreach (Spine s in spines)
        {
            proposals.Add(s.Region, s.Description);
        }

        List<Network> singles = proposals.EvaluateAll();
        double SpineScore(Spine s) => singles.FirstOrDefault(n => n.Description == s.Description)?.Partition.Score ?? -1;

        // 2. A main spine with a perpendicular branch (trimmed at the junction or crossing): L, T, U plates.
        //    Every perpendicular spine is tried; a branch that scores badly alone often serves a wing well.
        foreach (Spine main in spines.OrderByDescending(SpineScore).Take(8))
        {
            foreach (Spine branch in spines.Where(s => s.Axis != main.Axis))
            {
                foreach (Region piece in Trims(branch, main.Region))
                {
                    proposals.Add(main.Region.Union(piece), main.Description + " + " + branch.Description);
                }
            }
        }

        // 3. Deep plates: two parallel spines, joined by a cross piece when they do not meet at a core.
        foreach (Axis axis in new[] { Axis.X, Axis.Y })
        {
            List<Spine> top = spines.Where(s => s.Axis == axis).OrderByDescending(SpineScore).Take(8).ToList();
            foreach (Spine a in top)
            {
                foreach (Spine b in top.Where(b => b.Cross - (a.Cross + w) >= 3000))
                {
                    Region both = a.Region.Union(b.Region);
                    proposals.Add(both, a.Description + " + " + b.Description);
                    foreach (Spine c in spines.Where(c => c.Axis != axis))
                    {
                        Rect cb = c.Region.Bounds!.Value;
                        Region link = c.Region.Intersect(Rect.FromAxis(axis.Other(), a.Cross, b.Cross + w, cb.Min(axis), cb.Max(axis)));
                        proposals.Add(both.Union(link), a.Description + " + " + b.Description + " + " + c.Description);
                    }
                }
            }
        }

        List<Network> ranked = proposals.EvaluateAll().OrderByDescending(n => n.Partition.Score).ToList();

        // 4. Extend the best networks by one more spine (pieces trimmed where they meet the network).
        foreach (Network n in ranked.Take(6).ToList())
        {
            foreach (Spine s in spines)
            {
                foreach (Region piece in Trims(s, n.Corridors))
                {
                    proposals.Add(n.Corridors.Union(piece), n.Description + " + " + s.Description);
                }
            }
        }

        ranked = proposals.EvaluateAll().OrderByDescending(n => n.Partition.Score).ThenBy(n => n.Corridors.Area).ToList();
        List<Network> distinct = new();
        foreach (Network n in ranked)
        {
            if (!distinct.Any(d => d.Corridors.Rects.SequenceEqual(n.Corridors.Rects)))
            {
                distinct.Add(n);
            }

            if (distinct.Count == count)
            {
                break;
            }
        }

        return distinct;
    }

    /// <summary>Collects corridor proposals once each (connected to a core) and evaluates them in parallel.</summary>
    private sealed class Proposals
    {
        private readonly Site _site;
        private readonly Dictionary<string, (Region Region, string Description)> _pending = new();
        private readonly Dictionary<string, Network?> _done = new();

        private readonly long _width;

        public Proposals(Site site, long width)
        {
            _site = site;
            _width = width;
        }

        public void Add(Region corridors, string description)
        {
            // Overlapping or nearly touching parallel spines leave corridor slabs thinner than a corridor.
            Region connected = Connected(_site, corridors);
            if (connected.IsEmpty || connected.Rects.Any(r => r.ShortSide < _width))
            {
                return;
            }

            string key = string.Join(";", connected.Rects);
            if (!_done.ContainsKey(key))
            {
                _pending.TryAdd(key, (connected, description));
            }
        }

        /// <summary>Evaluates pending proposals; returns every useful network evaluated so far.</summary>
        public List<Network> EvaluateAll()
        {
            KeyValuePair<string, (Region Region, string Description)>[] work = _pending.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
            Network?[] results = new Network?[work.Length];
            Parallel.For(0, work.Length, i =>
            {
                Network n = Evaluate(_site, work[i].Value.Region, work[i].Value.Description);
                results[i] = n.Partition.Bays.Count > 0 ? n : null;
            });
            for (int i = 0; i < work.Length; i++)
            {
                _done[work[i].Key] = results[i];
            }

            _pending.Clear();
            return _done.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).OfType<Network>().ToList();
        }
    }

    private static Network Evaluate(Site site, Region corridors, string description)
    {
        List<(string, Rect)> ids = corridors.Rects.Select((r, i) => ($"corridor-{i + 1:00}", r)).ToList();
        Partition partition = Bays.Partition(site, corridors, ids);

        // Corridors that touch a core door where the brief marks one are preferred.
        int hits = site.Cores.Sum(c => c.AccessPoints.Count(p => corridors.Rects.Any(r => r.ContainsPoint(p.X, p.Y))));
        return new Network(corridors, description, partition with { Score = partition.Score + (0.03 * hits) });
    }

    private sealed record Spine(Axis Axis, long Cross, Region Region, string Description);

    /// <summary>Corridor bottom (or left) coordinates worth trying for spines along <paramref name="axis"/>.</summary>
    private static IEnumerable<long> CrossPositions(Site site, Axis axis, long w, long grid)
    {
        SortedSet<long> result = new();
        Axis across = axis.Other();
        foreach (Segment edge in site.Plate.BoundaryEdges().Where(e => e.Axis == axis))
        {
            // Which side of this facade edge is inside the plate?
            double mid = edge.Mid;
            bool insideHigh = axis == Axis.X ? site.Plate.ContainsPointStrictly(mid, edge.At + 0.5) : site.Plate.ContainsPointStrictly(edge.At + 0.5, mid);
            foreach (long d in FacadeDepths)
            {
                result.Add(insideHigh ? edge.At + d : edge.At - d - w);
            }
        }

        foreach (Core core in site.Cores.Where(c => c.Accessible))
        {
            Rect b = core.Region.Bounds!.Value;
            result.Add(b.Min(across) - w);
            result.Add(b.Max(across));
            result.Add(b.Min(across));
            result.Add(b.Max(across) - w);
            result.Add(Snap((b.Min(across) + b.Max(across) - w) / 2, grid));
        }

        // Mid-lines between opposite facades.
        List<Segment> edges = site.Plate.BoundaryEdges().Where(e => e.Axis == axis).ToList();
        foreach (Segment a in edges)
        {
            foreach (Segment b in edges.Where(b => b.At > a.At && b.Overlap(a with { At = b.At }) > 0))
            {
                result.Add(Snap((a.At + b.At - w) / 2, grid));
            }
        }

        // A corridor edge that lands just short of a core face or facade line would leave a sliver between
        // them; slide it onto the line instead.
        List<long> lines = site.Plate.BoundaryEdges().Where(e => e.Axis == axis).Select(e => e.At)
            .Concat(site.Cores.SelectMany(c => c.Region.Rects.SelectMany(r => new[] { r.Min(across), r.Max(across) })))
            .Distinct().ToList();
        SortedSet<long> snapped = new();
        foreach (long c in result)
        {
            long v = c;
            foreach (long k in lines)
            {
                if (k - (v + w) > 0 && k - (v + w) < 1500)
                {
                    v = k - w;
                }
                else if (v - k > 0 && v - k < 1500)
                {
                    v = k;
                }
            }

            snapped.Add(v);
        }

        return snapped;
    }

    private static long Snap(long v, long grid) => (long)Math.Round(v / (double)grid) * grid;

    /// <summary>A straight corridor band at <paramref name="cross"/>, cut where cores interrupt it.</summary>
    private static Spine? Build(Site site, Axis axis, long cross, long w)
    {
        List<Interval> spans = site.Plate.SpansCovering(axis, cross, cross + w);
        if (spans.Count == 0)
        {
            return null;
        }

        // Cores interrupt the corridor; the pieces each end at a core face.
        List<Interval> blocked = new();
        foreach (Core core in site.Cores)
        {
            foreach (Rect r in core.Region.Rects)
            {
                if (r.Min(axis.Other()) < cross + w && r.Max(axis.Other()) > cross)
                {
                    blocked.Add(new Interval(r.Min(axis), r.Max(axis)));
                }
            }
        }

        List<Interval> pieces = Intervals.Subtract(spans, Intervals.Union(blocked)).Where(i => i.Length >= 2 * w).ToList();
        if (pieces.Count == 0)
        {
            return null;
        }

        // Not filtered by connectivity here: a spine that reaches no core can still be a branch of one that does.
        Region region = Region.From(pieces.Select(p => Rect.FromAxis(axis, p.Lo, p.Hi, cross, cross + w)));

        string description = (axis == Axis.X ? "east-west corridor at y=" : "north-south corridor at x=") + (cross / 1000.0).ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + " m";
        return new Spine(axis, cross, region, description);
    }

    /// <summary>
    /// A spine in full and trimmed at each place it meets <paramref name="network"/>: the part on either side of
    /// the junction (including the junction so the pieces stay connected).
    /// </summary>
    private static IEnumerable<Region> Trims(Spine spine, Region network)
    {
        yield return spine.Region;
        Rect sb = spine.Region.Bounds!.Value;
        Axis along = spine.Axis;
        foreach (Rect r in network.Rects.Where(r => r.Min(along.Other()) < sb.Max(along.Other()) && r.Max(along.Other()) > sb.Min(along.Other())))
        {
            long lo = r.Min(along), hi = r.Max(along);
            if (lo > sb.Min(along) && lo < sb.Max(along))
            {
                yield return spine.Region.Intersect(Rect.FromAxis(along, lo, sb.Max(along), sb.Min(along.Other()), sb.Max(along.Other())));
            }

            if (hi < sb.Max(along) && hi > sb.Min(along))
            {
                yield return spine.Region.Intersect(Rect.FromAxis(along, sb.Min(along), hi, sb.Min(along.Other()), sb.Max(along.Other())));
            }
        }
    }

    /// <summary>
    /// Keeps only corridor pieces connected to an accessible core (directly or through other pieces); without
    /// cores, keeps the largest connected piece.
    /// </summary>
    internal static Region Connected(Site site, Region corridors)
    {
        // Corridor pieces count as connected only through a doorway-wide shared edge (as the validator sees it).
        const long Link = 1000;
        IReadOnlyList<Rect> rects = corridors.Rects;
        List<Core> cores = site.Cores.Where(c => c.Accessible).ToList();
        bool[] seen = new bool[rects.Count];
        Queue<int> queue = new();
        for (int i = 0; i < rects.Count; i++)
        {
            if (cores.Any(c => c.Region.Rects.Any(r => rects[i].SharedEdge(r) is { Length: >= Link })))
            {
                seen[i] = true;
                queue.Enqueue(i);
            }
        }

        if (cores.Count == 0 && rects.Count > 0)
        {
            // Without cores keep the largest connected group; the entrance is placed on it later.
            int start = Enumerable.Range(0, rects.Count).OrderByDescending(i => rects[i].Area).First();
            seen[start] = true;
            queue.Enqueue(start);
        }

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            for (int o = 0; o < rects.Count; o++)
            {
                if (!seen[o] && rects[cur].SharedEdge(rects[o]) is { Length: >= Link })
                {
                    seen[o] = true;
                    queue.Enqueue(o);
                }
            }
        }

        return Region.From(rects.Where((_, i) => seen[i]));
    }
}
