namespace FloorPlan.Engine.Geometry;

/// <summary>Validation and clean-up of rectilinear polygon rings in integer millimetres.</summary>
public static class Rings
{
    /// <summary>
    /// Cleans a ring (drops the closing point, duplicates and collinear vertices, snaps near-axis-aligned
    /// edges within <paramref name="tolerance"/>) and checks it is a simple rectilinear polygon.
    /// </summary>
    public static List<(long X, long Y)>? Clean(IReadOnlyList<(long X, long Y)> input, long tolerance, out string? error)
    {
        error = null;
        List<(long X, long Y)> ring = input.ToList();
        if (ring.Count > 1 && ring[0] == ring[^1])
        {
            ring.RemoveAt(ring.Count - 1);
        }

        // Snap almost-orthogonal edges: a coordinate that differs by no more than the tolerance is copied.
        for (int i = 0; i < ring.Count; i++)
        {
            (long X, long Y) a = ring[i];
            int j = (i + 1) % ring.Count;
            (long X, long Y) b = ring[j];
            if (a.X != b.X && Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) > tolerance)
            {
                ring[j] = (a.X, b.Y);
            }
            else if (a.Y != b.Y && Math.Abs(a.Y - b.Y) <= tolerance && Math.Abs(a.X - b.X) > tolerance)
            {
                ring[j] = (b.X, a.Y);
            }
        }

        RemoveDuplicates(ring);
        RemoveCollinear(ring);
        if (ring.Count < 4)
        {
            error = "needs at least 4 distinct corners";
            return null;
        }

        for (int i = 0; i < ring.Count; i++)
        {
            (long X, long Y) a = ring[i], b = ring[(i + 1) % ring.Count];
            if (a.X != b.X && a.Y != b.Y)
            {
                error = $"edge ({a.X / 1000.0},{a.Y / 1000.0}) to ({b.X / 1000.0},{b.Y / 1000.0}) is not axis-aligned; only rectilinear outlines are supported";
                return null;
            }
        }

        if (ring.Count % 2 != 0)
        {
            error = "corners do not alternate between horizontal and vertical edges";
            return null;
        }

        if (SelfIntersects(ring))
        {
            error = "the outline crosses or touches itself";
            return null;
        }

        if (TwiceArea(ring) == 0)
        {
            error = "the outline encloses no area";
            return null;
        }

        return ring;
    }

    private static void RemoveDuplicates(List<(long X, long Y)> ring)
    {
        for (int i = ring.Count - 1; i >= 0 && ring.Count > 1; i--)
        {
            if (ring[i] == ring[(i - 1 + ring.Count) % ring.Count])
            {
                ring.RemoveAt(i);
            }
        }
    }

    private static void RemoveCollinear(List<(long X, long Y)> ring)
    {
        bool changed = true;
        while (changed && ring.Count >= 3)
        {
            changed = false;
            for (int i = 0; i < ring.Count; i++)
            {
                (long X, long Y) p = ring[(i - 1 + ring.Count) % ring.Count], c = ring[i], n = ring[(i + 1) % ring.Count];
                if ((p.X == c.X && c.X == n.X) || (p.Y == c.Y && c.Y == n.Y))
                {
                    ring.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
    }

    private static bool SelfIntersects(List<(long X, long Y)> ring)
    {
        int n = ring.Count;
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                bool adjacent = j == i + 1 || (i == 0 && j == n - 1);
                (long X, long Y) a0 = ring[i], a1 = ring[(i + 1) % n], b0 = ring[j], b1 = ring[(j + 1) % n];
                if (adjacent)
                {
                    // Adjacent edges may only share their common corner (no fold-back).
                    bool aVertical = a0.X == a1.X, bVertical = b0.X == b1.X;
                    if (aVertical == bVertical)
                    {
                        return true;
                    }

                    continue;
                }

                if (Touch(a0, a1, b0, b1))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Touch((long X, long Y) a0, (long X, long Y) a1, (long X, long Y) b0, (long X, long Y) b1)
    {
        long ax0 = Math.Min(a0.X, a1.X), ax1 = Math.Max(a0.X, a1.X), ay0 = Math.Min(a0.Y, a1.Y), ay1 = Math.Max(a0.Y, a1.Y);
        long bx0 = Math.Min(b0.X, b1.X), bx1 = Math.Max(b0.X, b1.X), by0 = Math.Min(b0.Y, b1.Y), by1 = Math.Max(b0.Y, b1.Y);
        return ax0 <= bx1 && bx0 <= ax1 && ay0 <= by1 && by0 <= ay1;
    }

    private static long TwiceArea(List<(long X, long Y)> ring)
    {
        long sum = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            (long X, long Y) a = ring[i], b = ring[(i + 1) % ring.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return sum;
    }
}
