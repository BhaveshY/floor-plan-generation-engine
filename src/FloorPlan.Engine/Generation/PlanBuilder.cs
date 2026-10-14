using System.Globalization;
using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>Accumulates spaces, units and doors while a plan is generated, then freezes it.</summary>
internal sealed class PlanBuilder
{
    private readonly Brief _brief;
    private readonly List<Space> _spaces = new();
    private readonly List<Unit> _units = new();
    private readonly List<Door> _doors = new();
    private readonly List<Diagnostic> _notes = new();
    private readonly Dictionary<string, int> _counters = new();

    public PlanBuilder(Brief brief) => _brief = brief;

    public IReadOnlyList<Space> Spaces => _spaces;

    public IReadOnlyList<Door> Doors => _doors;

    public void Note(Diagnostic diagnostic) => _notes.Add(diagnostic);

    public string Next(string prefix)
    {
        int n = _counters.GetValueOrDefault(prefix) + 1;
        _counters[prefix] = n;
        return prefix + "-" + n.ToString("00", CultureInfo.InvariantCulture);
    }

    public Space AddCommon(RoomType type, Rect rect, string? name = null)
    {
        string prefix = type == RoomType.Storage ? "storage" : type.Name();
        Space space = new(Next(prefix), type, rect, null, name ?? type.Label());
        _spaces.Add(space);
        return space;
    }

    public IReadOnlyList<Unit> Units => _units;

    public void AddDoor(Door door) => _doors.Add(door);

    /// <summary>Adds an extra room (storage absorbed from leftover floor) to an existing unit.</summary>
    public Space AddRoomToUnit(string unitId, RoomType type, Rect rect)
    {
        int index = _units.FindIndex(u => u.Id == unitId);
        Unit unit = _units[index];
        string id = $"{unitId}-{type.Name()}x{_counters.GetValueOrDefault(unitId + type) + 1}";
        _counters[unitId + type] = _counters.GetValueOrDefault(unitId + type) + 1;
        Space space = new(id, type, rect, unitId, type.Label());
        _spaces.Add(space);
        _units[index] = unit with { RoomIds = unit.RoomIds.Append(id).ToList() };
        return space;
    }

    public void RemoveSpace(string id) => _spaces.RemoveAll(s => s.Id == id);

    /// <summary>Replaces a space's rectangle (used to absorb thin leftover strips).</summary>
    public void Resize(string id, Rect rect)
    {
        int i = _spaces.FindIndex(s => s.Id == id);
        _spaces[i] = _spaces[i] with { Rect = rect };
    }

    public string NextDoorId() => Next("door");

    /// <summary>Adds a unit from a layout placed in a frame and wires its internal doors.</summary>
    public Unit AddUnit(string unitType, Frame frame, UnitLayout layout)
    {
        string unitId = Next("unit");
        Dictionary<string, Space> byKey = new();
        foreach (LocalRoom room in layout.Rooms)
        {
            Space space = new($"{unitId}-{room.Key}", room.Type, frame.ToWorld(room), unitId, NameOf(room));
            byKey[room.Key] = space;
            _spaces.Add(space);
        }

        Unit unit = new(unitId, unitType, byKey.Values.Select(s => s.Id).ToList(), UnitName(unitType));
        _units.Add(unit);

        Space entry = byKey[layout.EntryKey];
        (double X, double Y) entryPoint = (entry.Rect.CenterX, entry.Rect.CenterY);
        foreach (LocalLink link in layout.Links)
        {
            if (link.B == UnitLayout.Access || link.A == UnitLayout.Access)
            {
                continue;
            }

            Space a = byKey[link.A], b = byKey[link.B];
            // Doors swing into the room further from the entry.
            bool aIsOuter = Distance(a.Rect, entryPoint) <= Distance(b.Rect, entryPoint) || a.Type == RoomType.Hall;
            (Space from, Space to) = aIsOuter && b.Type != RoomType.Hall ? (a, b) : (b, a);
            Door? door = Openings.Place(NextDoorId(), from.Id, from.Rect, to.Id, to.Rect, link.Kind, _brief.DoorWidth, entryPoint);
            if (door is null)
            {
                _notes.Add(Diagnostic.Warning("generation.door_unplaced", $"No room for a door between {from.Name} and {to.Name}.", unitId));
                continue;
            }

            _doors.Add(door);
        }

        return unit;
    }

    /// <summary>Connects a unit's entry room to the circulation space (or outside) it borders.</summary>
    public bool AddEntrance(Unit unit, string entryRoomId, (double X, double Y)? prefer)
    {
        Space entry = _spaces.First(s => s.Id == entryRoomId);
        (string Id, Segment Edge)? best = null;
        foreach (Space circulation in _spaces.Where(s => s.Type.IsCirculation()))
        {
            if (entry.Rect.SharedEdge(circulation.Rect) is Segment edge && (best is null || edge.Length > best.Value.Edge.Length))
            {
                best = (circulation.Id, edge);
            }
        }

        foreach (Core core in _brief.Site.Cores.Where(c => c.Accessible))
        {
            foreach (Rect piece in core.Region.Rects)
            {
                if (entry.Rect.SharedEdge(piece) is Segment edge && (best is null || edge.Length > best.Value.Edge.Length))
                {
                    best = (core.Id, edge);
                }
            }
        }

        if (best is null)
        {
            // Single dwellings (and units on the facade) open to the outside.
            foreach ((Side _, Segment edge) in entry.Rect.Edges())
            {
                if (_brief.Site.OnBoundary(edge) && (best is null || edge.Length > best.Value.Edge.Length))
                {
                    best = (Door.Outside, edge);
                }
            }
        }

        if (best is not { } target)
        {
            return false;
        }

        (double X, double Y) aim = prefer ?? (target.Edge.Axis == Axis.X ? (target.Edge.Mid, target.Edge.At) : (target.Edge.At, target.Edge.Mid));
        Door? door = Openings.PlaceOn(NextDoorId(), target.Id, entry.Id, target.Edge, DoorKind.Entrance, Math.Max(_brief.DoorWidth, 900), aim);
        if (door is null)
        {
            return false;
        }

        _doors.Add(door);
        return true;
    }

    public Plan Build(string id, IReadOnlyList<Window> windows) =>
        new(id, _brief.Site, _spaces.ToList(), _units.ToList(), _doors.ToList(), windows, _notes.ToList());

    private static double Distance(Rect r, (double X, double Y) p) => Math.Abs(r.CenterX - p.X) + Math.Abs(r.CenterY - p.Y);

    private static string NameOf(LocalRoom room)
    {
        string digits = new(room.Key.Where(char.IsDigit).ToArray());
        return room.Key switch
        {
            "entry" => "Entry",
            "hall" => "Hall",
            _ => room.Type.Label() + (digits.Length > 0 && digits != "1" ? " " + digits : string.Empty),
        };
    }

    public static string UnitName(string type) => type switch
    {
        "studio" => "Studio",
        "one_bed" => "1-Bed",
        "two_bed" => "2-Bed",
        "three_bed" => "3-Bed",
        "four_bed" => "4-Bed",
        _ => type,
    };
}
