using FloorPlan.Engine.Geometry;

namespace FloorPlan.Engine.Model;

/// <summary>Room and circulation types. JSON names are the snake_case forms (see <see cref="RoomTypes"/>).</summary>
public enum RoomType
{
    Living,
    Bedroom,
    Kitchen,
    Dining,
    Bathroom,
    Wc,
    Hall,
    Storage,
    Study,
    Utility,
    Pooja,
    Balcony,
    Corridor,
    Lobby,

    /// <summary>Inaccessible floor (installation shaft or void); reported, never a room.</summary>
    Shaft,
}

public static class RoomTypes
{
    private static readonly Dictionary<RoomType, string> Names = new()
    {
        [RoomType.Living] = "living",
        [RoomType.Bedroom] = "bedroom",
        [RoomType.Kitchen] = "kitchen",
        [RoomType.Dining] = "dining",
        [RoomType.Bathroom] = "bathroom",
        [RoomType.Wc] = "wc",
        [RoomType.Hall] = "hall",
        [RoomType.Storage] = "storage",
        [RoomType.Study] = "study",
        [RoomType.Utility] = "utility",
        [RoomType.Pooja] = "pooja",
        [RoomType.Balcony] = "balcony",
        [RoomType.Corridor] = "corridor",
        [RoomType.Lobby] = "lobby",
        [RoomType.Shaft] = "shaft",
    };

    private static readonly Dictionary<string, RoomType> Parsed = Names.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);

    static RoomTypes()
    {
        // Accepted synonyms from older inputs.
        Parsed["foyer"] = RoomType.Hall;
        Parsed["entry"] = RoomType.Hall;
        Parsed["bath"] = RoomType.Bathroom;
        Parsed["store"] = RoomType.Storage;
        Parsed["additional_room"] = RoomType.Study;
    }

    public static string Name(this RoomType type) => Names[type];

    public static bool TryParse(string? text, out RoomType type) => Parsed.TryGetValue(text ?? string.Empty, out type);

    public static string Label(this RoomType type) => type switch
    {
        RoomType.Wc => "WC",
        _ => char.ToUpperInvariant(Names[type][0]) + Names[type][1..],
    };

    /// <summary>Circulation shared by the building (not part of any unit).</summary>
    public static bool IsCirculation(this RoomType type) => type is RoomType.Corridor or RoomType.Lobby;
}

/// <summary>A rectangular space: a unit room, a corridor, a lobby or a common storage room.</summary>
public sealed record Space(string Id, RoomType Type, Rect Rect, string? UnitId, string Name)
{
    public bool IsCommon => UnitId is null;
}

/// <summary>A dwelling: a set of rooms entered through its entrance door.</summary>
public sealed record Unit(string Id, string Type, IReadOnlyList<string> RoomIds, string Name);

public enum DoorKind
{
    /// <summary>A hinged door between two rooms of a unit, or into a common room.</summary>
    Door,

    /// <summary>A wall-less connection (open kitchen, entry to hall). Spans the shared edge it is placed on.</summary>
    Opening,

    /// <summary>A unit's front door from circulation.</summary>
    Entrance,

    /// <summary>A door between circulation spaces or into a core.</summary>
    Circulation,

    /// <summary>The building entrance from outside.</summary>
    Exterior,
}

/// <summary>
/// A door hosted on the boundary between spaces <see cref="From"/> and <see cref="To"/> ("outside" or a core id
/// are allowed). It lies on the line <c>Axis.Other() == At</c>, centred at <see cref="Center"/> along
/// <see cref="Axis"/>. The leaf is hinged at the low or high end and swings into <see cref="To"/>.
/// </summary>
public sealed record Door(string Id, string From, string To, Axis Axis, long At, long Center, long Width, DoorKind Kind, bool HingeAtLow = true, bool SwingIntoTo = true)
{
    public const string Outside = "outside";

    public Segment Span => new(Axis, At, Center - (Width / 2), Center - (Width / 2) + Width);

    public bool Connects(string a, string b) => (From == a && To == b) || (From == b && To == a);

    public string Other(string id) => From == id ? To : From;
}

/// <summary>A window in a room's facade edge.</summary>
public sealed record Window(string Id, string SpaceId, Axis Axis, long At, long Center, long Width)
{
    public Segment Span => new(Axis, At, Center - (Width / 2), Center - (Width / 2) + Width);
}

/// <summary>A fixed element supplied by the brief (stair/lift core, shaft).</summary>
public sealed record Core(string Id, string Type, Region Region, bool Accessible, IReadOnlyList<(long X, long Y)> AccessPoints);

/// <summary>A generated (or edited) floor plan. Immutable; edits return a new plan.</summary>
public sealed record Plan(
    string Id,
    Site Site,
    IReadOnlyList<Space> Spaces,
    IReadOnlyList<Unit> Units,
    IReadOnlyList<Door> Doors,
    IReadOnlyList<Window> Windows,
    IReadOnlyList<Diagnostic> Notes)
{
    public Space? Space(string id) => Spaces.FirstOrDefault(s => s.Id == id);

    public Unit? Unit(string id) => Units.FirstOrDefault(u => u.Id == id);

    public IEnumerable<Space> RoomsOf(Unit unit) => unit.RoomIds.Select(id => Space(id)!).Where(s => s is not null);

    public Rect UnitBounds(Unit unit) => Rect.Bounds(RoomsOf(unit).Select(r => r.Rect));
}

/// <summary>The fixed context of a plan: floor plate, cores, entrances and facade daylight.</summary>
public sealed class Site
{
    public Site(Region plate, IReadOnlyList<Core> cores, IReadOnlyList<(long X, long Y)> entries, IReadOnlyList<Segment> blindEdges)
    {
        Plate = plate;
        Cores = cores;
        Entries = entries;
        BlindEdges = blindEdges;
        Boundary = plate.BoundaryEdges();
        Blocked = cores.Aggregate(Region.Empty, (acc, c) => acc.Union(c.Region));
        Usable = plate.Subtract(Blocked);
    }

    public Region Plate { get; }

    /// <summary>Plate boundary segments (outer ring and courtyards).</summary>
    public IReadOnlyList<Segment> Boundary { get; }

    public IReadOnlyList<Core> Cores { get; }

    public Region Blocked { get; }

    public Region Usable { get; }

    public IReadOnlyList<(long X, long Y)> Entries { get; }

    /// <summary>Boundary segments without daylight (party walls, fire walls).</summary>
    public IReadOnlyList<Segment> BlindEdges { get; }

    /// <summary>Length of a segment that lies on the plate boundary and can take windows.</summary>
    public long DaylightLength(Segment segment)
    {
        long onBoundary = Boundary.Sum(b => b.Overlap(segment));
        long blind = BlindEdges.Sum(b => b.Overlap(segment));
        return Math.Max(0, onBoundary - blind);
    }

    /// <summary>The daylight-capable pieces of a segment.</summary>
    public IEnumerable<Segment> DaylightPieces(Segment segment)
    {
        List<Interval> on = Intervals.Union(Boundary.Select(b => b.Intersect(segment)).OfType<Segment>().Select(s => new Interval(s.Lo, s.Hi)));
        List<Interval> blind = Intervals.Union(BlindEdges.Select(b => b.Intersect(segment)).OfType<Segment>().Select(s => new Interval(s.Lo, s.Hi)));
        return Intervals.Subtract(on, blind).Select(i => segment with { Lo = i.Lo, Hi = i.Hi });
    }

    public bool OnBoundary(Segment segment) => Boundary.Sum(b => b.Overlap(segment)) == segment.Length;
}

public enum Severity
{
    Info,
    Warning,
    Error,
}

/// <summary>A finding or note with a stable code and the element it concerns.</summary>
public sealed record Diagnostic(Severity Severity, string Code, string Message, string? ElementId = null)
{
    public static Diagnostic Error(string code, string message, string? id = null) => new(Severity.Error, code, message, id);

    public static Diagnostic Warning(string code, string message, string? id = null) => new(Severity.Warning, code, message, id);

    public static Diagnostic Info(string code, string message, string? id = null) => new(Severity.Info, code, message, id);
}
