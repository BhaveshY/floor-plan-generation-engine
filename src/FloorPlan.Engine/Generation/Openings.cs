using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>Door and window placement rules shared by generation and editing.</summary>
public static class Openings
{
    /// <summary>Distance kept between a door leaf and the wall corner (room for the frame and a light switch).</summary>
    public const long CornerClearance = 150;

    /// <summary>Smallest wall piece beside a window.</summary>
    public const long WindowMargin = 300;

    /// <summary>
    /// Places a door on the shared edge of two rectangles. Hinged doors sit near the end of the edge closest
    /// to <paramref name="prefer"/>, hinged on that corner so the open leaf lies against the wall; openings span
    /// the whole shared edge. Returns null when the edge cannot host the door.
    /// </summary>
    public static Door? Place(string id, string from, Rect fromRect, string to, Rect toRect, DoorKind kind, long width, (double X, double Y)? prefer)
    {
        if (fromRect.SharedEdge(toRect) is not Segment edge)
        {
            return null;
        }

        return PlaceOn(id, from, to, edge, kind, width, prefer);
    }

    public static Door? PlaceOn(string id, string from, string to, Segment edge, DoorKind kind, long width, (double X, double Y)? prefer)
    {
        if (kind == DoorKind.Opening)
        {
            return edge.Length >= 800 ? new Door(id, from, to, edge.Axis, edge.At, edge.Lo + (edge.Length / 2), edge.Length, kind) : null;
        }

        if (edge.Length < width + 50)
        {
            return null;
        }

        long center;
        bool hingeLow;
        if (edge.Length >= width + (2 * CornerClearance))
        {
            double target = prefer is (double px, double py) ? (edge.Axis == Axis.X ? px : py) : edge.Mid;
            bool nearLow = target <= edge.Mid;
            center = nearLow ? edge.Lo + CornerClearance + (width / 2) : edge.Hi - CornerClearance - (width / 2);
            hingeLow = nearLow;
        }
        else
        {
            center = edge.Lo + (edge.Length / 2);
            hingeLow = true;
        }

        return new Door(id, from, to, edge.Axis, edge.At, center, width, kind, hingeLow, SwingIntoTo: true);
    }

    /// <summary>Clamps a door centre so the leaf stays on the edge with the corner clearance where possible.</summary>
    public static long ClampCenter(Segment edge, long width, long center)
    {
        long clearance = edge.Length >= width + (2 * CornerClearance) ? CornerClearance : Math.Max(0, (edge.Length - width) / 2);
        long lo = edge.Lo + clearance + (width / 2);
        long hi = edge.Hi - clearance - (width - (width / 2));
        return lo > hi ? edge.Lo + (edge.Length / 2) : Math.Clamp(center, lo, hi);
    }

    /// <summary>Preferred window width for a room on a facade piece of the given length.</summary>
    public static long WindowWidth(RoomType type, long pieceLength)
    {
        long usable = pieceLength - (2 * WindowMargin);
        long want = type switch
        {
            RoomType.Living => Math.Max(1800, pieceLength * 6 / 10),
            RoomType.Bedroom or RoomType.Study => Math.Max(1200, pieceLength * 45 / 100),
            RoomType.Dining => Math.Max(1200, pieceLength / 2),
            RoomType.Kitchen => 1200,
            RoomType.Corridor or RoomType.Lobby => 1200,
            RoomType.Bathroom or RoomType.Wc or RoomType.Utility => 800,
            _ => 900,
        };
        want = Math.Min(want, type == RoomType.Living ? 3600 : 2400);
        long width = Math.Min(want, usable);
        return width < 600 ? 0 : width - (width % 50);
    }

    /// <summary>Rooms that get windows when they touch the facade.</summary>
    public static bool TakesWindows(RoomType type) => type is not (RoomType.Hall or RoomType.Storage or RoomType.Balcony or RoomType.Pooja or RoomType.Shaft);

    /// <summary>Derives windows for every room on its daylight-capable facade, avoiding exterior doors.</summary>
    public static List<Window> DeriveWindows(Site site, IReadOnlyList<Space> spaces, IReadOnlyList<Door> doors)
    {
        List<Window> windows = new();
        int seq = 1;
        foreach (Space space in spaces)
        {
            if (!TakesWindows(space.Type))
            {
                continue;
            }

            List<Segment> pieces = new();
            foreach ((Side _, Segment edge) in space.Rect.Edges())
            {
                foreach (Segment piece in site.DaylightPieces(edge))
                {
                    // Keep clear of doors on the same line (building entrances, balcony doors).
                    List<Interval> blocked = doors
                        .Where(d => d.Axis == piece.Axis && d.At == piece.At)
                        .Select(d => new Interval(d.Span.Lo - WindowMargin, d.Span.Hi + WindowMargin))
                        .ToList();
                    foreach (Interval free in Intervals.Subtract(new[] { new Interval(piece.Lo, piece.Hi) }, Intervals.Union(blocked)))
                    {
                        pieces.Add(piece with { Lo = free.Lo, Hi = free.Hi });
                    }
                }
            }

            pieces = pieces.OrderByDescending(p => p.Length).ThenBy(p => p.Axis).ThenBy(p => p.At).ThenBy(p => p.Lo).ToList();
            int max = space.Type is RoomType.Living or RoomType.Lobby ? 2 : 1;
            foreach (Segment piece in pieces.Take(max))
            {
                long width = WindowWidth(space.Type, piece.Length);
                if (width <= 0 || (windows.Any(w => w.SpaceId == space.Id) && piece.Length < 1800))
                {
                    continue;
                }

                windows.Add(new Window($"window-{seq++:000}", space.Id, piece.Axis, piece.At, piece.Lo + (piece.Length / 2), width));
            }
        }

        return windows;
    }
}
