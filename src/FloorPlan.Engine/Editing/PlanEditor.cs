using FloorPlan.Engine.Generation;
using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;
using FloorPlan.Engine.Validation;

namespace FloorPlan.Engine.Editing;

/// <summary>
/// One edit. <see cref="Op"/> selects the operation; coordinates are metres in plan space.
/// <list type="bullet">
/// <item>move_wall {wallId, to} · move_room_edge {roomId, side, to} · wall_range {wallId}</item>
/// <item>split_room {roomId, axis: "x" (vertical cut at x = at) | "y", at, type?} · merge_rooms {roomId, otherRoomId} · set_room_type {roomId, type}</item>
/// <item>add_door {x, y, fromSpace?, toSpace?, width?} · move_door {doorId, x, y} · resize_door {doorId, width} · flip_door {doorId, flip: "hinge" | "swing"} · set_door_kind {doorId, kind: "door" | "opening"} · remove_door {doorId}</item>
/// <item>add_window {roomId, x, y, width?} · move_window {windowId, x, y} · resize_window {windowId, width} · remove_window {windowId}</item>
/// <item>set_unit_type {unitId, type}</item>
/// </list>
/// </summary>
public sealed class EditCommand
{
    public string Op { get; set; } = string.Empty;

    public string? WallId { get; set; }

    public string? RoomId { get; set; }

    public string? OtherRoomId { get; set; }

    public string? DoorId { get; set; }

    public string? WindowId { get; set; }

    public string? UnitId { get; set; }

    public string? Side { get; set; }

    public string? Axis { get; set; }

    public string? Type { get; set; }

    public string? Kind { get; set; }

    public string? Flip { get; set; }

    public string? FromSpace { get; set; }

    public string? ToSpace { get; set; }

    public double? X { get; set; }

    public double? Y { get; set; }

    public double? To { get; set; }

    public double? At { get; set; }

    public double? Width { get; set; }

    /// <summary>Apply even when the edit introduces validation errors.</summary>
    public bool Force { get; set; }
}

/// <summary>The outcome of an edit. Rejected edits return the unchanged plan and say why.</summary>
public sealed record EditResult(bool Accepted, Plan Plan, string Message, IReadOnlyList<Diagnostic> NewErrors, (double Min, double Max)? Range = null);

/// <summary>
/// Applies edits so the plan stays a watertight tiling: moving a wall moves every room edge on that wall line
/// with it, doors and windows are re-hosted onto the changed walls (clamped, moved or, as a last resort,
/// removed with a note), and the result is validated. An edit that introduces a new validation error is
/// rejected unless forced.
/// </summary>
public static class PlanEditor
{
    /// <summary>Edits snap to this step.</summary>
    public const long Snap = 50;

    public static EditResult Apply(Plan plan, Brief brief, EditCommand command)
    {
        try
        {
            if (command.Op == "wall_range")
            {
                return WallRange(plan, brief, command);
            }

            (Plan edited, string message) = command.Op switch
            {
                "move_wall" => MoveWall(plan, command),
                "move_room_edge" => MoveRoomEdge(plan, command),
                "split_room" => SplitRoom(plan, brief, command),
                "merge_rooms" => MergeRooms(plan, command),
                "set_room_type" => SetRoomType(plan, command),
                "add_door" => AddDoor(plan, brief, command),
                "move_door" => MoveDoor(plan, command),
                "resize_door" => ResizeDoor(plan, command),
                "flip_door" => FlipDoor(plan, command),
                "set_door_kind" => SetDoorKind(plan, brief, command),
                "remove_door" => RemoveDoor(plan, command),
                "add_window" => AddWindow(plan, command),
                "move_window" => MoveWindow(plan, command),
                "resize_window" => ResizeWindow(plan, command),
                "remove_window" => RemoveWindow(plan, command),
                "set_unit_type" => SetUnitType(plan, command),
                "revalidate" => (plan, "Plan checked."),
                _ => throw new EditException($"Unknown edit '{command.Op}'."),
            };

            edited = Rehost(edited, out List<Diagnostic> notes);
            List<Diagnostic> before = PlanValidator.Validate(plan, brief).Where(f => f.Severity == Severity.Error).ToList();
            List<Diagnostic> after = PlanValidator.Validate(edited, brief).Where(f => f.Severity == Severity.Error).ToList();
            HashSet<(string, string?)> known = before.Select(f => (f.Code, f.ElementId)).ToHashSet();
            List<Diagnostic> introduced = after.Where(f => !known.Contains((f.Code, f.ElementId))).ToList();
            if (introduced.Count > 0 && !command.Force)
            {
                return new EditResult(false, plan, "Not applied: " + introduced[0].Message, introduced);
            }

            string note = notes.Count > 0 ? " " + string.Join(" ", notes.Select(n => n.Message)) : string.Empty;
            return new EditResult(true, edited with { Notes = notes }, message + note, introduced);
        }
        catch (EditException ex)
        {
            return new EditResult(false, plan, ex.Message, Array.Empty<Diagnostic>());
        }
    }

    // ----------------------------------------------------------------------------------------------
    // Walls
    // ----------------------------------------------------------------------------------------------

    /// <summary>A movable wall line: the rooms whose edges lie on it, grouped so the move keeps every room rectangular.</summary>
    private sealed record LineGroup(Axis Axis, long At, long Lo, long Hi, List<Space> Below, List<Space> Above);

    private static LineGroup Group(Plan plan, Axis axis, long at, long lo, long hi)
    {
        // Spaces with an edge on the line: "below" have their high side on it, "above" their low side.
        bool OnLine(Space s, bool high) => axis == Axis.X ? (high ? s.Rect.MaxY : s.Rect.MinY) == at : (high ? s.Rect.MaxX : s.Rect.MinX) == at;
        long Lo(Space s) => s.Rect.Min(axis);
        long Hi(Space s) => s.Rect.Max(axis);

        List<Space> below = new(), above = new();
        bool grown = true;
        while (grown)
        {
            grown = false;
            foreach (Space s in plan.Spaces)
            {
                bool isBelow = OnLine(s, high: true), isAbove = OnLine(s, high: false);
                if ((!isBelow && !isAbove) || below.Contains(s) || above.Contains(s) || Hi(s) <= lo || Lo(s) >= hi)
                {
                    continue;
                }

                (isBelow ? below : above).Add(s);
                lo = Math.Min(lo, Lo(s));
                hi = Math.Max(hi, Hi(s));
                grown = true;
            }
        }

        // Both sides must be covered by spaces along the whole run: exterior and core walls are fixed.
        bool Covered(List<Space> side) => Intervals.Subtract(new[] { new Interval(lo, hi) }, Intervals.Union(side.Select(s => new Interval(Lo(s), Hi(s))))).Count == 0;
        if (!Covered(below) || !Covered(above))
        {
            throw new EditException("Exterior walls and core walls are fixed; only walls between rooms, corridors and units can move.");
        }

        return new LineGroup(axis, at, lo, hi, below, above);
    }

    private static LineGroup GroupForWall(Plan plan, string? wallId)
    {
        Wall wall = Walls.Derive(plan).FirstOrDefault(w => w.Id == wallId) ?? throw new EditException($"Wall '{wallId}' not found.");
        return Group(plan, wall.Line.Axis, wall.Line.At, wall.Line.Lo, wall.Line.Hi);
    }

    private static (long Min, long Max) Range(LineGroup g, Brief brief)
    {
        Axis across = g.Axis.Other();
        long min = long.MinValue, max = long.MaxValue;
        foreach (Space s in g.Below)
        {
            min = Math.Max(min, s.Rect.Min(across) + MinThickness(s, brief, s.Rect.Extent(g.Axis)));
        }

        foreach (Space s in g.Above)
        {
            max = Math.Min(max, s.Rect.Max(across) - MinThickness(s, brief, s.Rect.Extent(g.Axis)));
        }

        return (min, max);
    }

    /// <summary>The smallest dimension across the moving wall that keeps a space within its minimums.</summary>
    private static long MinThickness(Space s, Brief brief, long length)
    {
        if (s.Type == RoomType.Corridor)
        {
            return brief.CorridorWidth;
        }

        RoomSpec spec = brief.Spec(s.Type);
        long byArea = length > 0 ? (spec.MinArea + length - 1) / length : 0;
        return Math.Max(Math.Max(spec.MinWidth, byArea), Snap);
    }

    private static EditResult WallRange(Plan plan, Brief brief, EditCommand c)
    {
        LineGroup g = GroupForWall(plan, c.WallId);
        (long min, long max) = Range(g, brief);
        return new EditResult(true, plan, "Range of the wall.", Array.Empty<Diagnostic>(), (min / 1000.0, max / 1000.0));
    }

    private static (Plan, string) MoveWall(Plan plan, EditCommand c) => MoveGroup(plan, GroupForWall(plan, c.WallId), Required(c.To, "to"));

    private static (Plan, string) MoveRoomEdge(Plan plan, EditCommand c)
    {
        Space room = SpaceOf(plan, c.RoomId);
        Side side = (c.Side ?? string.Empty).ToLowerInvariant() switch
        {
            "left" or "west" => Side.Left,
            "right" or "east" => Side.Right,
            "bottom" or "south" => Side.Bottom,
            "top" or "north" => Side.Top,
            _ => throw new EditException("side must be left, right, bottom or top."),
        };
        Segment edge = room.Rect.Edge(side);
        return MoveGroup(plan, Group(plan, edge.Axis, edge.At, edge.Lo, edge.Hi), Required(c.To, "to"));
    }

    private static (Plan, string) MoveGroup(Plan plan, LineGroup g, double toMetres)
    {
        long to = SnapMm(toMetres);
        if (to == g.At)
        {
            throw new EditException("The wall is already there.");
        }

        Axis across = g.Axis.Other();
        Dictionary<string, Rect> resized = new();
        foreach (Space s in g.Below)
        {
            if (!Rect.TryCreate(s.Rect.MinX, s.Rect.MinY, across == Axis.X ? to : s.Rect.MaxX, across == Axis.Y ? to : s.Rect.MaxY, out Rect r))
            {
                throw new EditException($"{s.Name} would disappear.");
            }

            resized[s.Id] = r;
        }

        foreach (Space s in g.Above)
        {
            if (!Rect.TryCreate(across == Axis.X ? to : s.Rect.MinX, across == Axis.Y ? to : s.Rect.MinY, s.Rect.MaxX, s.Rect.MaxY, out Rect r))
            {
                throw new EditException($"{s.Name} would disappear.");
            }

            resized[s.Id] = r;
        }

        // Doors and windows in the moved wall move with it.
        List<Door> doors = plan.Doors.Select(d => d.Axis == g.Axis && d.At == g.At && d.Span.Lo >= g.Lo && d.Span.Hi <= g.Hi ? d with { At = to } : d).ToList();
        List<Window> windows = plan.Windows.Select(w => w.Axis == g.Axis && w.At == g.At && w.Span.Lo >= g.Lo && w.Span.Hi <= g.Hi ? w with { At = to } : w).ToList();
        List<Space> spaces = plan.Spaces.Select(s => resized.TryGetValue(s.Id, out Rect r) ? s with { Rect = r } : s).ToList();
        return (plan with { Spaces = spaces, Doors = doors, Windows = windows }, $"Wall moved by {(to - g.At) / 1000.0:+0.00;-0.00} m.");
    }

    // ----------------------------------------------------------------------------------------------
    // Rooms
    // ----------------------------------------------------------------------------------------------

    private static (Plan, string) SplitRoom(Plan plan, Brief brief, EditCommand c)
    {
        Space room = SpaceOf(plan, c.RoomId);
        if (room.Type.IsCirculation())
        {
            throw new EditException("Corridors and lobbies cannot be split.");
        }

        bool vertical = (c.Axis ?? "x").ToLowerInvariant() == "x";
        long at = SnapMm(Required(c.At, "at"));
        Rect r = room.Rect;
        if (!(vertical ? at > r.MinX && at < r.MaxX : at > r.MinY && at < r.MaxY))
        {
            throw new EditException("The split line must cross the room.");
        }

        Rect a = vertical ? new Rect(r.MinX, r.MinY, at, r.MaxY) : new Rect(r.MinX, r.MinY, r.MaxX, at);
        Rect b = vertical ? new Rect(at, r.MinY, r.MaxX, r.MaxY) : new Rect(r.MinX, at, r.MaxX, r.MaxY);
        RoomType newType = ParseType(c.Type) ?? room.Type;
        string newId = UniqueId(plan, room.Id + "-b");
        Space first = room with { Rect = a };
        Space second = new(newId, newType, b, room.UnitId, newType.Label());

        // Doors and windows on the second half's boundary now belong to it.
        List<Door> doors = plan.Doors.Select(d => OnBoundary(b, d.Span) && !OnBoundary(a, d.Span) ? Repoint(d, room.Id, newId) : d).ToList();
        List<Window> windows = plan.Windows.Select(w => w.SpaceId == room.Id && OnBoundary(b, w.Span) && !OnBoundary(a, w.Span) ? w with { SpaceId = newId } : w).ToList();
        Door? link = Openings.Place(UniqueDoorId(plan), room.Id, a, newId, b, DoorKind.Door, brief.DoorWidth, null);
        if (link is not null)
        {
            doors.Add(link);
        }

        List<Space> spaces = plan.Spaces.Select(s => s.Id == room.Id ? first : s).Append(second).ToList();
        List<Unit> units = plan.Units.Select(u => u.Id == room.UnitId ? u with { RoomIds = u.RoomIds.Append(newId).ToList() } : u).ToList();
        Plan split = Rehost(plan with { Spaces = spaces, Units = units, Doors = doors, Windows = windows }, out _);
        return (EnsureWindows(split, new[] { room.Id, newId }), $"{room.Name} split; the new {newType.Name()} is {newId}.");
    }

    private static (Plan, string) MergeRooms(Plan plan, EditCommand c)
    {
        Space a = SpaceOf(plan, c.RoomId), b = SpaceOf(plan, c.OtherRoomId);
        if (a.UnitId != b.UnitId || a.Type.IsCirculation() != b.Type.IsCirculation())
        {
            throw new EditException("Only rooms of the same unit can be merged.");
        }

        if (a.Rect.SharedEdge(b.Rect) is not Segment e || e.Length != a.Rect.Extent(e.Axis) || e.Length != b.Rect.Extent(e.Axis))
        {
            throw new EditException("The rooms must share a whole wall so the merged room is rectangular.");
        }

        Rect union = Rect.Bounds(new[] { a.Rect, b.Rect });
        List<Door> doors = plan.Doors.Where(d => !d.Connects(a.Id, b.Id)).Select(d => Repoint(d, b.Id, a.Id)).ToList();
        List<Window> windows = plan.Windows.Select(w => w.SpaceId == b.Id ? w with { SpaceId = a.Id } : w).ToList();
        List<Space> spaces = plan.Spaces.Where(s => s.Id != b.Id).Select(s => s.Id == a.Id ? s with { Rect = union } : s).ToList();
        List<Unit> units = plan.Units.Select(u => u with { RoomIds = u.RoomIds.Where(id => id != b.Id).ToList() }).ToList();
        return (plan with { Spaces = spaces, Units = units, Doors = doors, Windows = windows }, $"{b.Name} merged into {a.Name}.");
    }

    private static (Plan, string) SetRoomType(Plan plan, EditCommand c)
    {
        Space room = SpaceOf(plan, c.RoomId);
        RoomType type = ParseType(c.Type) ?? throw new EditException($"Unknown room type '{c.Type}'.");
        if (room.Type.IsCirculation() || type.IsCirculation() || type == RoomType.Shaft)
        {
            throw new EditException("Corridors, lobbies and shafts cannot be retyped.");
        }

        List<Space> spaces = plan.Spaces.Select(s => s.Id == room.Id ? s with { Type = type, Name = type.Label() } : s).ToList();
        return (EnsureWindows(plan with { Spaces = spaces }, new[] { room.Id }), $"{room.Name} is now a {type.Label()}.");
    }

    private static (Plan, string) SetUnitType(Plan plan, EditCommand c)
    {
        Unit unit = plan.Unit(c.UnitId ?? string.Empty) ?? throw new EditException($"Unit '{c.UnitId}' not found.");
        string type = (c.Type ?? string.Empty).Trim().ToLowerInvariant();
        if (Defaults.UnitType(type) is null)
        {
            throw new EditException($"Unknown unit type '{c.Type}'.");
        }

        return (plan with { Units = plan.Units.Select(u => u.Id == unit.Id ? u with { Type = type, Name = PlanBuilder.UnitName(type) } : u).ToList() }, $"{unit.Id} is now a {PlanBuilder.UnitName(type)}.");
    }

    // ----------------------------------------------------------------------------------------------
    // Doors
    // ----------------------------------------------------------------------------------------------

    /// <summary>A boundary between two spaces (a space id, a core id or "outside") that can host a door.</summary>
    private sealed record Host(string A, string B, Segment Edge);

    private static IEnumerable<Host> Hosts(Plan plan)
    {
        List<Space> spaces = plan.Spaces.Where(s => s.Type != RoomType.Shaft).ToList();
        for (int i = 0; i < spaces.Count; i++)
        {
            for (int j = i + 1; j < spaces.Count; j++)
            {
                if (spaces[i].Rect.SharedEdge(spaces[j].Rect) is Segment e)
                {
                    yield return new Host(spaces[i].Id, spaces[j].Id, e);
                }
            }

            foreach (Core core in plan.Site.Cores.Where(k => k.Accessible))
            {
                foreach (Rect piece in core.Region.Rects)
                {
                    if (spaces[i].Rect.SharedEdge(piece) is Segment e)
                    {
                        yield return new Host(core.Id, spaces[i].Id, e);
                    }
                }
            }

            foreach ((Side _, Segment edge) in spaces[i].Rect.Edges())
            {
                foreach (Segment b in plan.Site.Boundary)
                {
                    if (b.Intersect(edge) is Segment e)
                    {
                        yield return new Host(Door.Outside, spaces[i].Id, e);
                    }
                }
            }
        }
    }

    /// <summary>The host boundary nearest to a point (within 1.5 m), optionally restricted to a pair.</summary>
    private static Host? NearestHost(Plan plan, long x, long y, Func<Host, bool>? filter = null)
    {
        Host? best = null;
        long bestDistance = 1500;
        foreach (Host h in Hosts(plan))
        {
            if (filter is not null && !filter(h))
            {
                continue;
            }

            long along = h.Edge.Axis == Axis.X ? x : y, across = h.Edge.Axis == Axis.X ? y : x;
            long d = Math.Abs(across - h.Edge.At) + Math.Max(0, Math.Max(h.Edge.Lo - along, along - h.Edge.Hi));
            if (d < bestDistance || (d == bestDistance && best is not null && h.Edge.Length > best.Edge.Length))
            {
                bestDistance = d;
                best = h;
            }
        }

        return best;
    }

    private static DoorKind KindFor(Plan plan, string a, string b)
    {
        Space? sa = plan.Space(a), sb = plan.Space(b);
        bool circulationA = sa is null || sa.Type.IsCirculation(), circulationB = sb is null || sb.Type.IsCirculation();
        if (a == Door.Outside || b == Door.Outside)
        {
            return circulationA && circulationB ? DoorKind.Exterior : (sa?.UnitId ?? sb?.UnitId) is not null ? DoorKind.Entrance : DoorKind.Exterior;
        }

        if (circulationA && circulationB)
        {
            return DoorKind.Circulation;
        }

        return (sa?.UnitId is null) != (sb?.UnitId is null) && (circulationA || circulationB) ? DoorKind.Entrance : DoorKind.Door;
    }

    private static (Plan, string) AddDoor(Plan plan, Brief brief, EditCommand c)
    {
        long x = SnapMm(Required(c.X, "x")), y = SnapMm(Required(c.Y, "y"));
        Host host = NearestHost(plan, x, y, h => (c.FromSpace is null || h.A == c.FromSpace || h.B == c.FromSpace) && (c.ToSpace is null || h.A == c.ToSpace || h.B == c.ToSpace))
            ?? throw new EditException("No wall between two spaces near that point.");
        long width = c.Width is double w ? SnapMm(w) : brief.DoorWidth;
        Door door = Fit(new Door(UniqueDoorId(plan), host.A, host.B, host.Edge.Axis, host.Edge.At, host.Edge.Axis == Axis.X ? x : y, width, KindFor(plan, host.A, host.B)), host.Edge, plan.Doors);

        return (plan with { Doors = plan.Doors.Append(door).ToList() }, $"Door added between {NameOf(plan, host.A)} and {NameOf(plan, host.B)}.");
    }

    private static (Plan, string) MoveDoor(Plan plan, EditCommand c)
    {
        Door door = DoorOf(plan, c.DoorId);
        long x = SnapMm(Required(c.X, "x")), y = SnapMm(Required(c.Y, "y"));
        Plan without = plan with { Doors = plan.Doors.Where(d => d.Id != door.Id).ToList() };
        Host host = NearestHost(without, x, y) ?? throw new EditException("No wall near that point can take the door.");
        bool samePair = (host.A == door.From && host.B == door.To) || (host.A == door.To && host.B == door.From);
        Door moved = samePair
            ? door with { Axis = host.Edge.Axis, At = host.Edge.At, Center = host.Edge.Axis == Axis.X ? x : y }
            : door with { From = host.A, To = host.B, Axis = host.Edge.Axis, At = host.Edge.At, Center = host.Edge.Axis == Axis.X ? x : y, Kind = door.Kind == DoorKind.Opening ? DoorKind.Opening : KindFor(plan, host.A, host.B) };
        moved = Fit(moved, host.Edge, without.Doors);
        string message = samePair ? "Door moved." : $"Door now connects {NameOf(plan, host.A)} and {NameOf(plan, host.B)}.";
        return (plan with { Doors = plan.Doors.Select(d => d.Id == door.Id ? moved : d).ToList() }, message);
    }

    private static (Plan, string) ResizeDoor(Plan plan, EditCommand c)
    {
        Door door = DoorOf(plan, c.DoorId);
        long width = SnapMm(Required(c.Width, "width"));
        Segment edge = SharedEdge(plan, door.From, door.To, door) ?? throw new EditException("The door's wall no longer exists.");
        Door resized = Fit(door with { Width = width }, edge, plan.Doors);
        return (plan with { Doors = plan.Doors.Select(d => d.Id == door.Id ? resized : d).ToList() }, $"Door is {resized.Width / 1000.0:0.00} m wide.");
    }

    private static (Plan, string) FlipDoor(Plan plan, EditCommand c)
    {
        Door door = DoorOf(plan, c.DoorId);
        Door flipped = (c.Flip ?? "swing").ToLowerInvariant() switch
        {
            "hinge" => door with { HingeAtLow = !door.HingeAtLow },
            "swing" => door with { SwingIntoTo = !door.SwingIntoTo },
            "both" => door with { HingeAtLow = !door.HingeAtLow, SwingIntoTo = !door.SwingIntoTo },
            _ => throw new EditException("flip must be hinge, swing or both."),
        };
        return (plan with { Doors = plan.Doors.Select(d => d.Id == door.Id ? flipped : d).ToList() }, "Door flipped.");
    }

    private static (Plan, string) SetDoorKind(Plan plan, Brief brief, EditCommand c)
    {
        Door door = DoorOf(plan, c.DoorId);
        Segment edge = SharedEdge(plan, door.From, door.To, door) ?? throw new EditException("The door's wall no longer exists.");
        Door changed = (c.Kind ?? string.Empty).ToLowerInvariant() switch
        {
            "opening" => door with { Kind = DoorKind.Opening, Center = edge.Lo + (edge.Length / 2), Width = edge.Length },
            "door" => Fit(door with { Kind = KindFor(plan, door.From, door.To), Width = brief.DoorWidth }, edge, plan.Doors),
            _ => throw new EditException("kind must be door or opening."),
        };
        return (plan with { Doors = plan.Doors.Select(d => d.Id == door.Id ? changed : d).ToList() }, changed.Kind == DoorKind.Opening ? "The wall is now open." : "The opening is now a door.");
    }

    private static (Plan, string) RemoveDoor(Plan plan, EditCommand c)
    {
        Door door = DoorOf(plan, c.DoorId);
        return (plan with { Doors = plan.Doors.Where(d => d.Id != door.Id).ToList() }, "Door removed.");
    }

    /// <summary>Clamps a door onto an edge (shrinking it if the edge is short).</summary>
    private static Door Fit(Door door, Segment edge, IEnumerable<Door>? others = null)
    {
        if (door.Kind == DoorKind.Opening)
        {
            long w = Math.Min(door.Width, edge.Length);
            return door with { Axis = edge.Axis, At = edge.At, Width = w, Center = Math.Clamp(door.Center, edge.Lo + (w / 2), edge.Hi - (w - (w / 2))) };
        }

        long width = Math.Clamp(door.Width, 600, Math.Max(600, edge.Length - 50));
        if (width > edge.Length)
        {
            throw new EditException($"The wall is only {edge.Length / 1000.0:0.00} m long; a door needs at least 0.65 m.");
        }

        Door fitted = door with { Axis = edge.Axis, At = edge.At, Width = width, Center = Openings.ClampCenter(edge, width, door.Center) };
        return others is null ? fitted : Dodge(fitted, edge, others);
    }

    /// <summary>Slides a door along its wall to the nearest place that does not overlap another door.</summary>
    private static Door Dodge(Door door, Segment edge, IEnumerable<Door> others)
    {
        const long Gap = 100;
        List<Interval> blocked = others
            .Where(o => o.Id != door.Id && o.Axis == door.Axis && o.At == door.At && o.Span.Hi + Gap > edge.Lo && o.Span.Lo - Gap < edge.Hi)
            .Select(o => new Interval(o.Span.Lo - Gap, o.Span.Hi + Gap))
            .ToList();
        if (blocked.Count == 0 || !blocked.Any(b => b.Hi > door.Span.Lo && b.Lo < door.Span.Hi))
        {
            return door;
        }

        long best = long.MaxValue;
        long? center = null;
        foreach (Interval free in Intervals.Subtract(new[] { new Interval(edge.Lo, edge.Hi) }, Intervals.Union(blocked)))
        {
            if (free.Length < door.Width)
            {
                continue;
            }

            long c = Math.Clamp(door.Center, free.Lo + (door.Width / 2), free.Hi - (door.Width - (door.Width / 2)));
            if (Math.Abs(c - door.Center) < best)
            {
                best = Math.Abs(c - door.Center);
                center = c;
            }
        }

        return center is long value
            ? door with { Center = value }
            : throw new EditException("There is no free space for another door on that wall.");
    }

    private static Segment? SharedEdge(Plan plan, string a, string b, Door? near = null)
    {
        List<Segment> edges = Hosts(plan).Where(h => (h.A == a && h.B == b) || (h.A == b && h.B == a)).Select(h => h.Edge).ToList();
        if (near is not null)
        {
            Segment? same = edges.Where(e => e.Axis == near.Axis && e.At == near.At).OrderByDescending(e => e.Overlap(near.Span)).Cast<Segment?>().FirstOrDefault();
            if (same is not null)
            {
                return same;
            }
        }

        return edges.OrderByDescending(e => e.Length).Cast<Segment?>().FirstOrDefault();
    }

    // ----------------------------------------------------------------------------------------------
    // Windows
    // ----------------------------------------------------------------------------------------------

    private static (Plan, string) AddWindow(Plan plan, EditCommand c)
    {
        Space room = SpaceOf(plan, c.RoomId);
        long x = SnapMm(Required(c.X, "x")), y = SnapMm(Required(c.Y, "y"));
        Segment piece = NearestFacade(plan, room, x, y) ?? throw new EditException($"{room.Name} has no daylight facade.");
        long width = c.Width is double w ? SnapMm(w) : Math.Max(600, Openings.WindowWidth(room.Type, piece.Length));
        Window window = FitWindow(new Window(UniqueWindowId(plan), room.Id, piece.Axis, piece.At, piece.Axis == Axis.X ? x : y, width), piece);
        return (plan with { Windows = plan.Windows.Append(window).ToList() }, $"Window added to {room.Name}.");
    }

    private static (Plan, string) MoveWindow(Plan plan, EditCommand c)
    {
        Window window = WindowOf(plan, c.WindowId);
        Space room = SpaceOf(plan, window.SpaceId);
        long x = SnapMm(Required(c.X, "x")), y = SnapMm(Required(c.Y, "y"));
        Segment piece = NearestFacade(plan, room, x, y) ?? throw new EditException($"{room.Name} has no daylight facade.");
        Window moved = FitWindow(window with { Axis = piece.Axis, At = piece.At, Center = piece.Axis == Axis.X ? x : y }, piece);
        return (plan with { Windows = plan.Windows.Select(w => w.Id == window.Id ? moved : w).ToList() }, "Window moved.");
    }

    private static (Plan, string) ResizeWindow(Plan plan, EditCommand c)
    {
        Window window = WindowOf(plan, c.WindowId);
        Space room = SpaceOf(plan, window.SpaceId);
        Segment piece = plan.Site.DaylightPieces(room.Rect.Edges().First(e => e.Edge.Axis == window.Axis && e.Edge.At == window.At).Edge)
            .OrderByDescending(p => p.Overlap(window.Span)).FirstOrDefault();
        Window resized = FitWindow(window with { Width = SnapMm(Required(c.Width, "width")) }, piece);
        return (plan with { Windows = plan.Windows.Select(w => w.Id == window.Id ? resized : w).ToList() }, $"Window is {resized.Width / 1000.0:0.00} m wide.");
    }

    private static (Plan, string) RemoveWindow(Plan plan, EditCommand c)
    {
        Window window = WindowOf(plan, c.WindowId);
        return (plan with { Windows = plan.Windows.Where(w => w.Id != window.Id).ToList() }, "Window removed.");
    }

    private static Segment? NearestFacade(Plan plan, Space room, long x, long y) =>
        room.Rect.Edges()
            .SelectMany(e => plan.Site.DaylightPieces(e.Edge))
            .OrderBy(p => Math.Abs((p.Axis == Axis.X ? y : x) - p.At) + Math.Max(0, Math.Max(p.Lo - (p.Axis == Axis.X ? x : y), (p.Axis == Axis.X ? x : y) - p.Hi)))
            .Cast<Segment?>()
            .FirstOrDefault();

    private static Window FitWindow(Window window, Segment piece)
    {
        long width = Math.Clamp(window.Width, 400, Math.Max(400, piece.Length - 100));
        if (width > piece.Length)
        {
            throw new EditException("That facade piece is too short for a window.");
        }

        long lo = piece.Lo + 50 + (width / 2), hi = piece.Hi - 50 - (width - (width / 2));
        long center = lo > hi ? piece.Lo + (piece.Length / 2) : Math.Clamp(window.Center, lo, hi);
        return window with { Axis = piece.Axis, At = piece.At, Width = width, Center = center };
    }

    /// <summary>Gives each listed room that takes windows and reaches the facade a window if it has none.</summary>
    private static Plan EnsureWindows(Plan plan, IEnumerable<string> roomIds)
    {
        List<Window> windows = plan.Windows.ToList();
        foreach (string id in roomIds)
        {
            Space? room = plan.Space(id);
            if (room is null || !Openings.TakesWindows(room.Type) || windows.Any(w => w.SpaceId == id))
            {
                continue;
            }

            Segment? piece = room.Rect.Edges().SelectMany(e => plan.Site.DaylightPieces(e.Edge)).OrderByDescending(p => p.Length).Cast<Segment?>().FirstOrDefault();
            long width = piece is Segment p ? Openings.WindowWidth(room.Type, p.Length) : 0;
            if (piece is Segment q && width > 0)
            {
                Window window = new(UniqueWindowId(plan with { Windows = windows }), id, q.Axis, q.At, q.Lo + (q.Length / 2), width);
                if (!plan.Doors.Any(d => d.Axis == window.Axis && d.At == window.At && d.Span.Overlap(window.Span) > 0))
                {
                    windows.Add(window);
                }
            }
        }

        return plan with { Windows = windows };
    }

    // ----------------------------------------------------------------------------------------------
    // Re-hosting after geometry changes
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Keeps every door on the boundary of the two spaces it connects and every window on its room's facade:
    /// clamped along the same wall when possible, moved to another shared wall otherwise, removed (with a
    /// note) only when the spaces no longer touch.
    /// </summary>
    internal static Plan Rehost(Plan plan, out List<Diagnostic> notes)
    {
        notes = new List<Diagnostic>();
        List<Door> doors = new();
        foreach (Door d in plan.Doors)
        {
            Segment? edge = SharedEdge(plan, d.From, d.To, d);
            if (edge is not Segment e)
            {
                notes.Add(Diagnostic.Warning("edit.door_removed", $"Door {d.Id} was removed: {NameOf(plan, d.From)} and {NameOf(plan, d.To)} no longer touch.", d.Id));
                continue;
            }

            bool onSameLine = e.Axis == d.Axis && e.At == d.At;
            Door candidate = onSameLine ? d : d with { Axis = e.Axis, At = e.At, Center = e.Lo + (e.Length / 2) };
            if (candidate.Kind == DoorKind.Opening && onSameLine && e.Contains(d.Span))
            {
                doors.Add(d);
                continue;
            }

            try
            {
                Door fitted = candidate.Kind == DoorKind.Opening ? candidate with { Center = e.Lo + (e.Length / 2), Width = e.Length } : Fit(candidate, e, doors);
                doors.Add(fitted);
                if (!onSameLine)
                {
                    notes.Add(Diagnostic.Info("edit.door_moved", $"Door {d.Id} moved to the remaining wall between {NameOf(plan, d.From)} and {NameOf(plan, d.To)}.", d.Id));
                }
            }
            catch (EditException)
            {
                notes.Add(Diagnostic.Warning("edit.door_removed", $"Door {d.Id} was removed: the wall it was in became too short.", d.Id));
            }
        }

        List<Window> windows = new();
        foreach (Window w in plan.Windows)
        {
            Space? room = plan.Space(w.SpaceId);
            Segment? piece = room is null ? null : room.Rect.Edges()
                .SelectMany(e => plan.Site.DaylightPieces(e.Edge))
                .OrderByDescending(p => p.Axis == w.Axis && p.At == w.At ? p.Overlap(w.Span) + 1 : 0)
                .ThenByDescending(p => p.Length)
                .Cast<Segment?>()
                .FirstOrDefault();
            if (piece is not Segment p || p.Length < 500)
            {
                notes.Add(Diagnostic.Warning("edit.window_removed", $"Window {w.Id} was removed: its room no longer reaches the facade there.", w.Id));
                continue;
            }

            Window fitted = p.Axis == w.Axis && p.At == w.At ? w : w with { Axis = p.Axis, At = p.At, Center = p.Lo + (p.Length / 2) };
            try
            {
                windows.Add(FitWindow(fitted, p));
            }
            catch (EditException)
            {
                notes.Add(Diagnostic.Warning("edit.window_removed", $"Window {w.Id} was removed: the facade became too short.", w.Id));
            }
        }

        return plan with { Doors = doors, Windows = windows };
    }

    // ----------------------------------------------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------------------------------------------

    private static long SnapMm(double metres) => (long)Math.Round(metres * 1000 / Snap, MidpointRounding.AwayFromZero) * Snap;

    private static double Required(double? value, string name) =>
        value is double v && !double.IsNaN(v) && !double.IsInfinity(v) ? v : throw new EditException($"'{name}' is required.");

    private static Space SpaceOf(Plan plan, string? id) => plan.Space(id ?? string.Empty) ?? throw new EditException($"Room '{id}' not found.");

    private static Door DoorOf(Plan plan, string? id) => plan.Doors.FirstOrDefault(d => d.Id == id) ?? throw new EditException($"Door '{id}' not found.");

    private static Window WindowOf(Plan plan, string? id) => plan.Windows.FirstOrDefault(w => w.Id == id) ?? throw new EditException($"Window '{id}' not found.");

    private static RoomType? ParseType(string? text) => RoomTypes.TryParse(text, out RoomType t) ? t : null;

    private static string NameOf(Plan plan, string id) => id == Door.Outside ? "outside" : plan.Space(id)?.Name ?? id;

    private static bool OnBoundary(Rect r, Segment s) => r.Edges().Any(e => e.Edge.Contains(s));

    private static Door Repoint(Door d, string from, string to) => d with { From = d.From == from ? to : d.From, To = d.To == from ? to : d.To };

    private static string UniqueId(Plan plan, string stem)
    {
        string id = stem;
        int n = 2;
        while (plan.Space(id) is not null)
        {
            id = stem + n++;
        }

        return id;
    }

    private static string UniqueDoorId(Plan plan)
    {
        int n = plan.Doors.Count + 1;
        while (plan.Doors.Any(d => d.Id == $"door-{n:00}"))
        {
            n++;
        }

        return $"door-{n:00}";
    }

    private static string UniqueWindowId(Plan plan)
    {
        int n = plan.Windows.Count + 1;
        while (plan.Windows.Any(w => w.Id == $"window-{n:000}"))
        {
            n++;
        }

        return $"window-{n:000}";
    }
}

/// <summary>An edit that cannot be applied; the message is shown to the user.</summary>
public sealed class EditException : Exception
{
    public EditException(string message)
        : base(message)
    {
    }
}
