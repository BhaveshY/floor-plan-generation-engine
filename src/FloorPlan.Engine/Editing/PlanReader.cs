using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;
using FloorPlan.Engine.Output;

namespace FloorPlan.Engine.Editing;

/// <summary>Reads a variant of the output contract back into a <see cref="Plan"/> on a site.</summary>
public static class PlanReader
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private static long Mm(double metres) => (long)Math.Round(metres * 1000, MidpointRounding.AwayFromZero);

    private static Rect RectOf(BoundsOut b) => new(Mm(b.MinX), Mm(b.MinY), Mm(b.MaxX), Mm(b.MaxY));

    /// <summary>Rebuilds the plan; throws <see cref="FormatException"/> with a readable message when the variant is malformed.</summary>
    public static Plan Read(VariantOut variant, Site site)
    {
        List<Space> spaces = new();
        foreach (RoomOut r in variant.Rooms ?? Array.Empty<RoomOut>())
        {
            if (!RoomTypes.TryParse(r.RoomType, out RoomType type))
            {
                throw new FormatException($"Room '{r.Id}' has unknown type '{r.RoomType}'.");
            }

            spaces.Add(new Space(r.Id, type, Checked(r.Id, r.Bounds), string.IsNullOrEmpty(r.UnitId) ? null : r.UnitId, r.Name ?? type.Label()));
        }

        foreach (CorridorOut c in variant.Corridors ?? Array.Empty<CorridorOut>())
        {
            RoomType type = c.Kind == "lobby" ? RoomType.Lobby : RoomType.Corridor;
            spaces.Add(new Space(c.Id, type, Checked(c.Id, c.Bounds), null, c.Name ?? type.Label()));
        }

        List<Unit> units = (variant.Units ?? Array.Empty<UnitOut>())
            .Select(u => new Unit(u.Id, u.Type, u.RoomIds ?? Array.Empty<string>(), u.Name ?? u.Type))
            .ToList();

        List<Door> doors = new();
        foreach (DoorOut d in variant.DoorsOpenings ?? Array.Empty<DoorOut>())
        {
            if (d.ConnectsSpaces is not { Count: 2 } connects || d.Span is null)
            {
                throw new FormatException($"Door '{d.Id}' needs connectsSpaces [from, to] and a span.");
            }

            Segment span = SegmentOf(d.Span, d.Id);
            DoorKind kind = Enum.TryParse(d.Kind, true, out DoorKind k) ? k : DoorKind.Door;
            doors.Add(new Door(d.Id, connects[0], connects[1], span.Axis, span.At, span.Lo + (span.Length / 2), span.Length, kind, d.Hinge != "end", d.SwingInto != connects[0]));
        }

        List<Window> windows = new();
        foreach (WindowOut w in variant.Windows ?? Array.Empty<WindowOut>())
        {
            Segment span = SegmentOf(w.Span, w.Id);
            windows.Add(new Window(w.Id, w.RoomId, span.Axis, span.At, span.Lo + (span.Length / 2), span.Length));
        }

        return new Plan(variant.VariantId ?? "variant", site, spaces, units, doors, windows, Array.Empty<Diagnostic>());
    }

    public static VariantOut Parse(JsonElement element) =>
        element.Deserialize<VariantOut>(Options) ?? throw new FormatException("The variant is empty.");

    private static Rect Checked(string id, BoundsOut? b)
    {
        if (b is null || !Rect.TryCreate(Mm(b.MinX), Mm(b.MinY), Mm(b.MaxX), Mm(b.MaxY), out Rect r))
        {
            throw new FormatException($"Space '{id}' has no valid bounds.");
        }

        return r;
    }

    private static Segment SegmentOf(LineOut? line, string id)
    {
        if (line?.Start is null || line.End is null)
        {
            throw new FormatException($"'{id}' has no span.");
        }

        long x0 = Mm(line.Start.X), y0 = Mm(line.Start.Y), x1 = Mm(line.End.X), y1 = Mm(line.End.Y);
        if (y0 == y1 && x0 != x1)
        {
            return new Segment(Axis.X, y0, Math.Min(x0, x1), Math.Max(x0, x1));
        }

        if (x0 == x1 && y0 != y1)
        {
            return new Segment(Axis.Y, x0, Math.Min(y0, y1), Math.Max(y0, y1));
        }

        throw new FormatException($"'{id}' must be a horizontal or vertical span of positive length.");
    }
}
